using System.Buffers.Binary;
using System.ComponentModel;
using System.Threading.Channels;

namespace WPods.Service;

internal sealed partial class HciProxy
{
    // A one-shot read on the existing Windows link. The caller cannot select an opcode, handle or PSM.
    public async Task<byte[]> ReadTransparencyAsync(ulong address, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        HearingChannel channel;
        lock (_gate)
        {
            var link = FindLinkLocked(address);
            if (link is not { Encrypted: true } || !(link.AapDevice || link.Aap is { IsOpen: true }))
            {
                throw new Win32Exception(Protocol.ErrorNotConnected, "The selected AirPods need an encrypted Bluetooth Classic connection.");
            }
            if (link.Hearing is not null || !link.CanStartChannel)
            {
                throw new Win32Exception(Protocol.ErrorBusy, "The Classic ATT channel is busy.");
            }
            channel = new HearingChannel(link, NextCidLocked(link));
            link.Hearing = channel;
            ConnectLocked(channel);
        }
        try
        {
            int error = await channel.Opened.Task.WaitAsync(OpenTimeout, cancel).ConfigureAwait(false);
            if (error != 0)
            {
                throw new Win32Exception(error, channel.OpenError ?? "The Classic ATT channel could not be opened.");
            }
            byte[] profile = await ClassicAttRead.ReadVerifiedTransparencyAsync(channel.Mtu,
                SendRead, channel.Replies.Reader.ReadAsync, cancel).ConfigureAwait(false);
            lock (_gate)
            {
                CheckConnected();
                return profile;
            }
        }
        finally
        {
            Close(channel);
        }

        void CheckConnected()
        {
            if (channel.Link.Hearing != channel || !channel.IsOpen || !channel.Link.Encrypted)
            {
                throw new IOException("The encrypted hearing profile channel closed during the read.");
            }
        }

        ValueTask SendRead(ReadOnlyMemory<byte> request, CancellationToken token)
        {
            lock (_gate)
            {
                token.ThrowIfCancellationRequested();
                CheckConnected();
                SendL2capLocked(channel.Link, channel.RemoteCid, request.Span);
            }
            return ValueTask.CompletedTask;
        }
    }

    private void ConfigureHearingLocked(HearingChannel ch, byte id, ReadOnlySpan<byte> config)
    {
        // Only Basic Mode is implemented. Refuse other required options instead of accepting an
        // enhanced bearer and misinterpreting its sequence fields as ATT opcodes.
        if (ch.RemoteCid == 0) return;
        int peerMtu = ch.RemoteConfigured ? ch.PeerMtu : 672; // An omitted option retains its current value.
        string? reason = config.Length < 4 ? "incomplete L2CAP configuration" :
            ReadBasicOptions(BinaryPrimitives.ReadUInt16LittleEndian(config[2..]), config[4..], ref peerMtu);
        if (reason is null && ch.IsOpen && Math.Min(peerMtu, ch.LocalMtu) != ch.Mtu)
        {
            reason = "a changed MTU during the profile read";
        }
        byte[] response = [(byte)ch.RemoteCid, (byte)(ch.RemoteCid >> 8), 0, 0, (byte)(reason is null ? 0 : 2), 0];
        SendCommandLocked(ch.Link, 0x05, id, response);
        if (reason is not null)
        {
            FailHearingLocked(ch, reason);
            return;
        }
        ch.PeerMtu = peerMtu;
        ch.RemoteConfigured = true;
        CheckOpenLocked(ch);
    }

    private bool AcceptHearingResponseLocked(HearingChannel ch, ReadOnlySpan<byte> config)
    {
        int localMtu = HearingChannel.ReceiveMtu;
        string? reason = ReadBasicOptions(BinaryPrimitives.ReadUInt16LittleEndian(config[2..]), config[6..], ref localMtu);
        if (reason is null && localMtu <= HearingChannel.ReceiveMtu)
        {
            ch.LocalMtu = localMtu;
            return true;
        }
        FailHearingLocked(ch, reason ?? "a receive MTU above the advertised limit");
        return false;
    }

    private static string? ReadBasicOptions(ushort flags, ReadOnlySpan<byte> options, ref int mtu)
    {
        if (flags != 0) return "unsupported L2CAP configuration flags";
        while (!options.IsEmpty)
        {
            if (options.Length < 2 || options[1] > options.Length - 2)
            {
                return "truncated L2CAP option";
            }
            byte type = (byte)(options[0] & 0x7f);
            var value = options.Slice(2, options[1]);
            switch (type)
            {
                case 1: // Maximum transmission unit
                    if (value.Length != 2) return "invalid MTU option";
                    mtu = BinaryPrimitives.ReadUInt16LittleEndian(value);
                    if (mtu < 48) return "a Classic MTU below 48";
                    break;
                case 2: // Flush timeout has no effect on the ATT format
                    if (value.Length != 2) return "invalid flush timeout option";
                    break;
                case 4: // Retransmission and flow control
                    if (value.Length != 9) return "invalid flow control option";
                    if (value[0] != 0) return $"unsupported L2CAP mode {value[0]}";
                    break;
                default:
                    if ((options[0] & 0x80) == 0) return $"unsupported L2CAP option 0x{type:X2}";
                    break;
            }
            options = options[(2 + value.Length)..];
        }
        return null;
    }

    private void FailHearingLocked(HearingChannel ch, string reason)
    {
        ch.OpenError = $"Classic ATT configuration refused: {reason}.";
        ch.Opened.TrySetResult(Protocol.ErrorRefused);
        Close(ch); // Also wakes an existing read if a reconfiguration is refused.
    }
}

internal sealed class HearingChannel(HciProxy.Link link, ushort localCid) : ServiceChannel(link, localCid)
{
    public const ushort Psm = 0x001f;
    public const ushort ReceiveMtu = 128;
    public int LocalMtu { get; set; } = ReceiveMtu;
    public int PeerMtu { get; set; } = 672;
    public int Mtu => Math.Min(LocalMtu, PeerMtu);
    public string? OpenError { get; set; }
    public Channel<byte[]> Replies { get; } = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(12)
    {
        SingleReader = true,
        SingleWriter = true
    });

    public void Receive(ReadOnlySpan<byte> pdu)
    {
        if (pdu.Length > Mtu || !Replies.Writer.TryWrite(pdu.ToArray()))
        {
            Replies.Writer.TryComplete(new IOException("The hearing profile response exceeded its negotiated limits."));
        }
    }

    public override void End(int error)
    {
        Opened.TrySetResult(error == 0 ? Protocol.ErrorNotConnected : error);
        Replies.Writer.TryComplete(new IOException("The AirPods closed the Classic ATT channel."));
    }
}
