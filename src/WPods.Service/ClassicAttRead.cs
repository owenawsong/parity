using System.Buffers.Binary;

namespace WPods.Service;

/// <summary>Reads the known Custom Transparency record on an open Classic ATT bearer.</summary>
internal static class ClassicAttRead
{
    private const ushort ProfileHandle = 0x0018;
    private const int MinimumMtu = 48;
    private const int MaximumProfileLength = 104;
    private const int MaximumNotifications = 8;
    private const byte ErrorResponse = 0x01;
    private const byte FindInformation = 0x04;
    private const byte ReadRequest = 0x0A;
    private const byte ReadBlobRequest = 0x0C;
    private const byte Notification = 0x1B;
    private const byte InvalidOffset = 0x07;
    private const byte AttributeNotLong = 0x0B;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(4);
    // ATT UUIDs are sent least significant octet first, including 128-bit UUIDs.
    private static readonly byte[] ProfileType = new Guid("d5621cc1-f7ab-45db-9403-9eaf744d5390")
        .ToByteArray(bigEndian: true).AsEnumerable().Reverse().ToArray();

    /// <summary>
    /// Exchanges complete ATT PDUs on an exclusive bearer. The caller supplies its L2CAP MTU and owns channel cleanup.
    /// </summary>
    public static Task<byte[]> ReadTransparencyAsync(int mtu,
        Func<ReadOnlyMemory<byte>, CancellationToken, ValueTask> send,
        Func<CancellationToken, ValueTask<byte[]>> receive,
        CancellationToken cancellationToken) =>
        ReadAsync(mtu, send, receive, cancellationToken, verifyIdentity: false);

    /// <summary>Verifies the characteristic at the single known handle before reading it for the app.</summary>
    public static Task<byte[]> ReadVerifiedTransparencyAsync(int mtu,
        Func<ReadOnlyMemory<byte>, CancellationToken, ValueTask> send,
        Func<CancellationToken, ValueTask<byte[]>> receive,
        CancellationToken cancellationToken) =>
        ReadAsync(mtu, send, receive, cancellationToken, verifyIdentity: true);

    private static async Task<byte[]> ReadAsync(int mtu,
        Func<ReadOnlyMemory<byte>, CancellationToken, ValueTask> send,
        Func<CancellationToken, ValueTask<byte[]>> receive,
        CancellationToken cancellationToken, bool verifyIdentity)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(mtu, MinimumMtu);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(mtu, (int)ushort.MaxValue);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(Timeout);
        CancellationToken token = deadline.Token;
        byte[] value = new byte[MaximumProfileLength];
        int length = 0;
        try
        {
            token.ThrowIfCancellationRequested();
            if (verifyIdentity)
            {
                byte[] find = [FindInformation, (byte)ProfileHandle, (byte)(ProfileHandle >> 8), (byte)ProfileHandle, (byte)(ProfileHandle >> 8)];
                await send(find, token).ConfigureAwait(false);
                byte[] info = await ReadResponseAsync(mtu, receive, token).ConfigureAwait(false);
                if (info[0] == ErrorResponse) CheckError(info, FindInformation, 0, mtu);
                // One requested handle, one 128-bit attribute type in the Find Information Response.
                if (info.Length != 20 || info[0] != FindInformation + 1 || info[1] != 2 ||
                    BinaryPrimitives.ReadUInt16LittleEndian(info.AsSpan(2)) != ProfileHandle ||
                    !info.AsSpan(4).SequenceEqual(ProfileType))
                {
                    throw new IOException("Classic ATT did not identify the Custom Transparency characteristic at handle 0x0018.");
                }
            }
            while (true)
            {
                token.ThrowIfCancellationRequested();
                byte[] request = CreateRequest(length);
                await send(request, token).ConfigureAwait(false);
                byte[] response = await ReadResponseAsync(mtu, receive, token).ConfigureAwait(false);
                if (response[0] == ErrorResponse)
                {
                    CheckError(response, request[0], length, mtu);
                    break;
                }
                if (response[0] != request[0] + 1)
                {
                    throw new IOException($"Unexpected Classic ATT response 0x{response[0]:X2} for request 0x{request[0]:X2}.");
                }
                int partLength = response.Length - 1;
                if (partLength > value.Length - length)
                {
                    throw new IOException("The Classic ATT Transparency value exceeds 104 bytes.");
                }
                response.AsSpan(1).CopyTo(value.AsSpan(length));
                length += partLength;
                if (response.Length < mtu)
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException e) when (!cancellationToken.IsCancellationRequested && token.IsCancellationRequested)
        {
            throw new TimeoutException("The Classic ATT Transparency read timed out.", e);
        }

        ReadOnlySpan<byte> profile = value.AsSpan(0, length);
        if (!IsKnownProfile(profile))
        {
            throw new IOException($"Unrecognized Classic ATT Transparency profile ({length} bytes).");
        }
        return profile.ToArray();
    }

    private static byte[] CreateRequest(int offset)
    {
        // Classic ATT uses a dynamic L2CAP CID. Its MTU comes from that channel's configuration.
        byte[] request = new byte[offset == 0 ? 3 : 5];
        request[0] = offset == 0 ? ReadRequest : ReadBlobRequest;
        BinaryPrimitives.WriteUInt16LittleEndian(request.AsSpan(1), ProfileHandle);
        if (offset != 0)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(request.AsSpan(3), (ushort)offset);
        }
        return request;
    }

    private static async ValueTask<byte[]> ReadResponseAsync(int mtu,
        Func<CancellationToken, ValueTask<byte[]>> receive, CancellationToken token)
    {
        for (int notifications = 0; notifications <= MaximumNotifications; notifications++)
        {
            token.ThrowIfCancellationRequested();
            byte[] pdu = await receive(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (pdu.Length < 1 || pdu.Length > mtu)
            {
                throw new IOException("Invalid Classic ATT PDU length.");
            }
            if (pdu[0] != Notification)
            {
                return pdu;
            }
            if (pdu.Length < 3 || BinaryPrimitives.ReadUInt16LittleEndian(pdu.AsSpan(1)) == 0)
            {
                throw new IOException("Invalid Classic ATT notification.");
            }
        }
        throw new IOException("Too many Classic ATT notifications while waiting for the Transparency read.");
    }

    private static void CheckError(ReadOnlySpan<byte> response, byte request, int length, int mtu)
    {
        if (response.Length != 5 || response[1] != request)
        {
            throw new IOException("Invalid Classic ATT error response.");
        }
        ushort handle = BinaryPrimitives.ReadUInt16LittleEndian(response[2..]);
        if (handle != 0 && handle != ProfileHandle)
        {
            throw new IOException("Classic ATT error response named an unexpected attribute handle.");
        }
        byte error = response[4];
        // Some servers end a full-sized last chunk with an error instead of an empty Blob response.
        if (handle == ProfileHandle && request == ReadBlobRequest && length is 100 or MaximumProfileLength &&
            (error == InvalidOffset || (error == AttributeNotLong && length == mtu - 1)))
        {
            return;
        }
        string reason = error switch
        {
            0x01 => "invalid handle",
            0x02 => "read not permitted",
            0x05 => "insufficient authentication",
            0x06 => "request not supported",
            0x07 => "invalid offset",
            0x08 => "insufficient authorization",
            0x0A => "attribute not found",
            0x0B => "attribute not long",
            0x0C => "insufficient encryption key size",
            0x0E => "unlikely error (the device did not give a more specific reason)",
            0x0F => "insufficient encryption",
            _ => "remote ATT error"
        };
        throw new IOException($"Classic ATT Transparency request 0x{request:X2} was rejected (0x{error:X2}) at handle 0x{handle:X4}: {reason}.");
    }

    internal static bool IsKnownProfile(ReadOnlySpan<byte> profile)
    {
        if (profile.Length is not (100 or MaximumProfileLength))
        {
            return false;
        }
        for (int index = 0; index < profile.Length / sizeof(float); index++)
        {
            float value = BinaryPrimitives.ReadSingleLittleEndian(profile[(index * sizeof(float))..]);
            if (!float.IsFinite(value) || (index is 0 or 11 or 23 && value is not (0 or 1)))
            {
                return false;
            }
        }
        return true;
    }
}
