using System.Buffers.Binary;

namespace WPods.Service;

internal sealed partial class HciProxy
{
    private const ushort AvdtpPsm = 0x0019;
    private const byte AvdtpStart = 0x07, AvdtpSuspend = 0x09;
    private const int RecoveryTimeoutMs = 1000;

    internal enum Playback { Unknown, Streaming, SuspendedHere }

    internal sealed class AvdtpStream(ushort local, ushort remote)
    {
        public ushort SignalLocal { get; } = local;
        public ushort SignalRemote { get; } = remote;
        public ushort MediaLocal, MediaRemote;
        public byte Seid;
        public Playback State;
        public long ResumeUntil;
        public readonly Dictionary<int, byte> WindowsRequests = [];
        // Never recycle an unanswered private label on this signaling channel. At most 16 entries.
        public readonly Dictionary<int, byte> LateReplies = [];
        public int StartLabel = -1;
        public int LastLabel;
        public int LastPrivateLabel = -1;
        public Recovery? Own;
        public Recovery? AwaitingMedia;
        private long _micEndedAt;
        private long _changedAt;
        private StereoStage _stage;

        public void Mark(StereoStage stage, bool micEnded = false)
        {
            _changedAt = Environment.TickCount64;
            if (micEnded) _micEndedAt = _changedAt;
            _stage = stage;
        }

        public StereoRecovery Snapshot(long now)
        {
            long age = now - _micEndedAt;
            if (_stage == StereoStage.None || age is < 0 or > StereoRecovery.LifetimeMs) return default;
            return new(_stage, (int)age, (int)(_changedAt - _micEndedAt));
        }
    }

    // Query only a live Classic link with an open controls session. Forget on
    // disconnect, so a reconnect cannot inherit the previous session's result.
    internal StereoRecovery ReadStereoRecovery(ulong address)
    {
        lock (_gate)
        {
            foreach (Link link in _links.Values)
                if (link.Address == address && !link.Le && link.Aap?.IsOpen == true && link.Avdtp is { } stream)
                    return stream.Snapshot(Environment.TickCount64);
            return default;
        }
    }

    internal sealed class Recovery(byte signal, int label, AapChannel channel)
    {
        public byte Signal { get; } = signal;
        public int Label { get; } = label;
        public AapChannel Channel { get; } = channel;
        public long Since = Environment.TickCount64;
        public bool Dispatched;
        public string Name => Signal == AvdtpSuspend ? "SUSPEND" : "START";
    }

    private void ForwardOriginal(List<byte[]> frames)
    {
        foreach (byte[] frame in frames)
        {
            _aclOut.Add(frame);
            _aclOut.End();
        }
    }

    // Only signaling may need to be reassembled. Media and unrelated Windows traffic pass untouched.
    private void NoteWindowsFragmentLocked(Link link, int pb, ReadOnlySpan<byte> payload)
    {
        if (pb != 1)
        {
            link.WindowsSignalPdu = null;
            if (payload.Length < 4) return;
            ushort cid = BinaryPrimitives.ReadUInt16LittleEndian(payload[2..]);
            if (link.Avdtp is { AwaitingMedia: { } start } stream && cid == stream.MediaRemote
                && payload.Length > 4 && BinaryPrimitives.ReadUInt16LittleEndian(payload) > 0)
            {
                // No media bytes are logged, buffered or altered. A packet from Windows is
                // evidence of transport activity only, not of output at either earbud.
                stream.AwaitingMedia = null;
                stream.Mark(Environment.TickCount64 - start.Since < RecoveryTimeoutMs ? StereoStage.Media : StereoStage.NoMedia);
                Log.Info("a2dp", $"{link.Address:X12}: Windows media seen {Environment.TickCount64 - start.Since} ms after accepted START label={start.Label}");
            }
            if (cid != 1 && cid != link.Avdtp?.SignalRemote) return;
            int total = 4 + BinaryPrimitives.ReadUInt16LittleEndian(payload);
            if (total == payload.Length)
            {
                NoteWindowsPduLocked(link, cid, payload[4..]);
                return;
            }
            if (total < payload.Length) return;
            link.WindowsSignalPdu = new byte[total];
            link.WindowsSignalHave = 0;
        }
        if (link.WindowsSignalPdu is not { } pdu) return;
        if (payload.Length > pdu.Length - link.WindowsSignalHave)
        {
            link.WindowsSignalPdu = null;
            return;
        }
        payload.CopyTo(pdu.AsSpan(link.WindowsSignalHave));
        link.WindowsSignalHave += payload.Length;
        if (link.WindowsSignalHave == pdu.Length)
        {
            link.WindowsSignalPdu = null;
            NoteWindowsPduLocked(link, BinaryPrimitives.ReadUInt16LittleEndian(pdu.AsSpan(2)), pdu.AsSpan(4));
        }
    }

    private void NoteWindowsPduLocked(Link link, ushort cid, ReadOnlySpan<byte> data)
    {
        if (cid != 1)
        {
            ObserveAvdtpLocked(link, cid, data, inbound: false);
            return;
        }
        while (data.Length >= 4)
        {
            int length = 4 + BinaryPrimitives.ReadUInt16LittleEndian(data[2..]);
            if (length > data.Length) return;
            NoteChannelSignal(link, data[..length], inbound: false);
            data = data[length..];
        }
    }

    private static void NoteChannelSignal(Link link, ReadOnlySpan<byte> cmd, bool inbound)
    {
        if (link.Le || cmd.Length < 4 || cmd.Length != 4 + BinaryPrimitives.ReadUInt16LittleEndian(cmd[2..])) return;
        var requests = inbound ? link.IncomingAvdtp : link.OutgoingAvdtp;
        var replies = inbound ? link.OutgoingAvdtp : link.IncomingAvdtp;
        byte id = cmd[1];
        if (cmd[0] == 1)
        {
            replies.Remove(id);
            return;
        }
        if (cmd.Length < 8) return;
        ushort first = BinaryPrimitives.ReadUInt16LittleEndian(cmd[4..]);
        ushort second = BinaryPrimitives.ReadUInt16LittleEndian(cmd[6..]);
        if (cmd[0] == 2)
        {
            requests.Remove(id);
            if (first == AvdtpPsm && second >= 0x40) requests[id] = second;
            return;
        }
        if (cmd[0] == 3 && cmd.Length == 12 && replies.TryGetValue(id, out ushort source) && source == second)
        {
            ushort result = BinaryPrimitives.ReadUInt16LittleEndian(cmd[8..]);
            if (result == 1) return; // Pending. The final response reuses the identifier.
            replies.Remove(id);
            if (result != 0 || first < 0x40) return;
            ushort local = inbound ? second : first;
            ushort remote = inbound ? first : second;
            if (link.ChannelAt(local) is not null || link.Decline?.LocalCid == local || !link.CanUseRemoteCid(remote)) return;
            if (link.Avdtp is not { } stream)
                link.Avdtp = new AvdtpStream(local, remote);
            else if (stream.MediaRemote == 0 && local != stream.SignalLocal && remote != stream.SignalRemote)
                (stream.MediaLocal, stream.MediaRemote) = (local, remote);
        }
        // A Disconnection Request names its recipient's CID first. Stop as soon as either side closes the channel.
        else if (cmd[0] == 6 && link.Avdtp is { } stream)
        {
            ushort local = inbound ? first : second;
            ushort remote = inbound ? second : first;
            if (stream.SignalLocal == local && stream.SignalRemote == remote)
            {
                ForgetPlayback(stream, "signaling disconnected");
                link.Avdtp = null;
            }
            else if (stream.MediaLocal == local && stream.MediaRemote == remote)
            {
                stream.MediaLocal = stream.MediaRemote = 0;
                ForgetPlayback(stream, "media disconnected");
            }
        }
    }

    private static void ForgetPlayback(AvdtpStream stream, string reason)
    {
        stream.State = Playback.Unknown;
        if (stream.AwaitingMedia != null) stream.Mark(StereoStage.Interrupted);
        stream.AwaitingMedia = null;
        stream.StartLabel = -1;
        if (stream.Own is { } own) RetireRecovery(stream, own, reason);
    }

    private static void RetireRecovery(AvdtpStream stream, Recovery command, string reason)
    {
        stream.Own = null;
        stream.Mark(reason == "timeout" ? StereoStage.TimedOut : StereoStage.Interrupted);
        if (command.Dispatched) stream.LateReplies[command.Label] = command.Signal;
        Log.Info("a2dp", $"{command.Channel.Link.Address:X12}: post-mic AVDTP {command.Name} label={command.Label} " +
            $"{(command.Dispatched ? "reply" : "queue")} cancelled after {Environment.TickCount64 - command.Since} ms ({reason})");
    }

    // A quick mic reopen can overtake either command in the ACL queue. Keep the last confirmed
    // state until the next mic-off report. If already sent, its answer still tells us that state.
    private static void MicRestarted(Link link)
    {
        if (link.Avdtp is not { } stream) return;
        if (stream.AwaitingMedia != null) stream.Mark(StereoStage.Interrupted);
        stream.AwaitingMedia = null;
        if (stream.Own is { Dispatched: false } queued)
            RetireRecovery(stream, queued, "mic restarted");
    }

    // Windows owns the stream. Its control packets always go through, including a pause during recovery.
    // A matching ACCEPT is required both for Windows' START and for our subsequent SUSPEND.
    private bool ObserveAvdtpLocked(Link link, ushort cid, ReadOnlySpan<byte> data, bool inbound)
    {
        if (link.Avdtp is not { } stream || cid != (inbound ? stream.SignalLocal : stream.SignalRemote) || data.Length < 2)
            return false;
        int label = data[0] >> 4;
        int message = data[0] & 3;
        if ((data[0] & 0x0c) != 0)
        {
            // A fragmented AVDTP operation is outside the single-stream recovery path.
            ForgetPlayback(stream, "fragmented AVDTP");
            return false;
        }
        byte signal = (byte)(data[1] & 0x3f);
        if (message == 0)
        {
            bool changesPlayback = signal is 3 or 5 or 6 or AvdtpStart or 8 or AvdtpSuspend or 10;
            if (!inbound)
            {
                stream.LastLabel = label;
                stream.WindowsRequests[label] = signal;
                // A different signal with the same label is still distinguishable on
                // receipt. If ours has not gone out, give Windows the label exclusively.
                if (!changesPlayback
                    && stream.Own is { Dispatched: false } queued && queued.Label == label)
                {
                    RetireRecovery(stream, queued, "Windows claimed queued label");
                    RestartA2dpAfterMicLocked(link);
                }
            }
            if (changesPlayback)
            {
                ForgetPlayback(stream, $"{(inbound ? "peer" : "Windows")} command 0x{signal:X2}");
                // If Windows reused a private START label, one answer is still forwarded to Windows,
                // but we cannot tell which START was accepted and must not infer playback from it.
                if (!inbound && signal == AvdtpStart && stream.LateReplies.GetValueOrDefault(label) != signal
                    && data.Length == 3 && (data[2] & 3) == 0 && data[2] >> 2 is > 0 and < 63)
                {
                    stream.StartLabel = label;
                    stream.Seid = (byte)(data[2] >> 2);
                }
            }
            return false;
        }
        if (!inbound) return false;
        if (stream.WindowsRequests.TryGetValue(label, out byte windows) && windows == signal)
        {
            stream.WindowsRequests.Remove(label);
            if (signal == AvdtpStart && stream.StartLabel == label)
            {
                stream.StartLabel = -1;
                stream.State = message == 2 && data.Length == 2 ? Playback.Streaming : Playback.Unknown;
            }
            return false;
        }
        if (stream.Own is { } active) ExpireRecovery(stream, active);
        if (stream.LateReplies.TryGetValue(label, out byte retired) && retired == signal)
        {
            stream.LateReplies.Remove(label);
            Log.Info("a2dp", $"{link.Address:X12}: ignored late private AVDTP reply label={label} signal=0x{signal:X2}");
            return true;
        }
        if (stream.Own is not { Dispatched: true } pending || pending.Label != label || pending.Signal != signal) return false;
        // A single-stream rejection identifies the failed endpoint before the error byte.
        // A response about another endpoint must not resolve our pending operation.
        if (message == 3 && data.Length == 4 && data[2] != stream.Seid << 2) return false;
        stream.Own = null;
        bool accepted = message == 2 && data.Length == 2;
        bool rejected = message == 3 && data.Length == 4;
        if (!accepted) stream.Mark(rejected || message == 1 ? StereoStage.Refused : StereoStage.InvalidReply);
        string outcome = accepted ? "accepted" : rejected ? $"rejected error=0x{data[3]:X2}"
            : message == 1 ? "general reject" : "malformed reply";
        Log.Info("a2dp", $"{link.Address:X12}: post-mic AVDTP {pending.Name} label={label} {outcome} after {Environment.TickCount64 - pending.Since} ms");
        if (signal == AvdtpSuspend && accepted)
        {
            stream.State = Playback.SuspendedHere;
            // A second recording may have started before this reply came back. Give a quick
            // reopen one bounded opportunity to finish this START on the next confirmed mic-off.
            stream.ResumeUntil = Environment.TickCount64 + RecoveryTimeoutMs;
            RestartA2dpAfterMicLocked(link);
        }
        else if (signal == AvdtpStart && accepted)
        {
            stream.State = Playback.Streaming;
            // The reply confirms playback even if a new capture overtook it.
            // In that case MicRestarted ran before there was a media watch to clear.
            if (link.MicStreaming || link.MicReported)
            {
                stream.Mark(StereoStage.Interrupted);
                return true;
            }
            pending.Since = Environment.TickCount64;
            stream.Mark(StereoStage.Accepted);
            stream.AwaitingMedia = pending;
        }
        else if (signal == AvdtpSuspend && rejected)
        {
            // A refused SUSPEND leaves the previously confirmed stream playing.
            stream.State = Playback.Streaming;
        }
        return true;
    }

    // Run even on idle links. Recheck synchronously at dispatch and receipt too, since timer
    // scheduling is approximate. A missing answer never authorizes a speculative START.
    private static bool ExpireRecovery(AvdtpStream stream, Recovery command)
    {
        if (stream.Own != command) return true;
        if (Environment.TickCount64 - command.Since < RecoveryTimeoutMs) return false;
        RetireRecovery(stream, command, "timeout");
        return true;
    }

    private async Task WatchRecoveryAsync(AvdtpStream stream, Recovery command)
    {
        long remaining = RecoveryTimeoutMs;
        while (true)
        {
            await Task.Delay((int)Math.Max(1, remaining)).ConfigureAwait(false);
            lock (_gate)
            {
                if (stream.AwaitingMedia == command)
                {
                    if (Environment.TickCount64 - command.Since >= RecoveryTimeoutMs)
                    {
                        stream.AwaitingMedia = null;
                        stream.Mark(StereoStage.NoMedia);
                        Log.Info("a2dp", $"{command.Channel.Link.Address:X12}: no Windows media seen within {RecoveryTimeoutMs} ms after accepted START label={command.Label}");
                        return;
                    }
                }
                else if (ExpireRecovery(stream, command)) return;
                remaining = command.Since + RecoveryTimeoutMs - Environment.TickCount64;
            }
        }
    }

    private static string? RecoveryBlocked(Link link, AvdtpStream stream)
    {
        if (link.CallAudio) return "call audio";
        if (link.MicReported || link.MicStreaming) return "mic active or starting";
        if (!link.Encrypted || link.Aap is not { IsOpen: true }) return "AAP unavailable";
        if (stream.MediaRemote == 0 || stream.Seid == 0) return "no media stream";
        if (stream.State == Playback.Unknown) return "playback unconfirmed";
        if (stream.State == Playback.SuspendedHere && Environment.TickCount64 >= stream.ResumeUntil)
            return "resume window expired";
        return null;
    }

    private void RestartA2dpAfterMicLocked(Link link, bool micEnded = false)
    {
        if (link.Avdtp is not { } stream) return;
        if (micEnded) stream.Mark(StereoStage.Pending, micEnded: true);
        string? reason = stream.Own is { } pending && !ExpireRecovery(stream, pending)
            ? $"{pending.Name} pending" : RecoveryBlocked(link, stream);
        if (reason != null)
        {
            if (stream.Own == null) stream.Mark(StereoStage.Skipped);
            Log.Info("a2dp", $"{link.Address:X12}: post-mic AVDTP skipped ({reason})");
            return;
        }
        SendRecoveryLocked(link, stream, stream.State == Playback.SuspendedHere ? AvdtpStart : AvdtpSuspend, link.Aap!);
    }

    private void SendRecoveryLocked(Link link, AvdtpStream stream, byte signal, AapChannel ch)
    {
        // Give a START its own transaction even if Windows hasn't sent a new command.
        // Never intentionally suspend with no second label available for the matching START.
        // Prefer the far half of the label space, away from Windows' next commands.
        int first = stream.LastPrivateLabel == -1 ? 8 : (stream.LastPrivateLabel - stream.LastLabel + 1) & 15;
        if (first is < 8 or > 13) first = 8;
        int label = -1, free = 0;
        for (int offset = 0; offset < 16; offset++)
        {
            int candidate = (stream.LastLabel + first + offset) & 15;
            if (stream.WindowsRequests.ContainsKey(candidate) || stream.LateReplies.ContainsKey(candidate)) continue;
            free++;
            if (label == -1 && candidate != stream.LastPrivateLabel) label = candidate;
            if (label != -1 && (signal == AvdtpStart || free >= 2)) break;
        }
        if (label != -1 && (signal == AvdtpStart || free >= 2))
        {
            var command = new Recovery(signal, label, ch);
            stream.Mark(StereoStage.Pending);
            stream.Own = command;
            _ = WatchRecoveryAsync(stream, command);
            SendL2capLocked(link, stream.SignalRemote, [(byte)(label << 4), signal, (byte)(stream.Seid << 2)],
                () =>
                {
                    if (ExpireRecovery(stream, command)) return false;
                    if (link.Avdtp != stream || link.Aap != ch || !_links.TryGetValue(link.Handle, out var current) || current != link)
                    {
                        RetireRecovery(stream, command, "connection changed");
                        return false;
                    }
                    if (RecoveryBlocked(link, stream) is { } reason)
                    {
                        RetireRecovery(stream, command, reason);
                        return false;
                    }
                    // A Windows request may have consumed the spare label while
                    // waiting for an ACL buffer. Leave music alone in that case.
                    if (signal == AvdtpSuspend && !HasSpareLabel(stream, label))
                    {
                        RetireRecovery(stream, command, "no label left for START");
                        return false;
                    }
                    long now = Environment.TickCount64;
                    Log.Info("a2dp", $"{link.Address:X12}: post-mic AVDTP {command.Name} for SEID {stream.Seid} label={label} queued={now - command.Since} ms");
                    command.Dispatched = true;
                    stream.LastPrivateLabel = label;
                    command.Since = now;
                    stream.State = Playback.Unknown;
                    return true;
                });
            return;
        }
        stream.Mark(StereoStage.Skipped);
        Log.Info("a2dp", $"{link.Address:X12}: post-mic AVDTP skipped (no free transaction label)");
    }

    private static bool HasSpareLabel(AvdtpStream stream, int used)
    {
        for (int label = 0; label < 16; label++)
            if (label != used && !stream.WindowsRequests.ContainsKey(label) && !stream.LateReplies.ContainsKey(label))
                return true;
        return false;
    }
}
