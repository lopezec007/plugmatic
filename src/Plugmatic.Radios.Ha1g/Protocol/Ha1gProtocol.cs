using System.Buffers.Binary;
using System.Text;
using Plugmatic.Radios.Ha1g.Format;

namespace Plugmatic.Radios.Ha1g.Protocol;

public sealed class Ha1gProtocolException(string message) : Exception(message);

/// <summary>
/// Retevis Ailunce HA1G serial protocol, implemented from docs/formats/ha1g-protocol.md —
/// which was written from a capture of the wire between CHIRP and this radio, not from
/// CHIRP's source. Contains no bootloader or firmware path (D14).
///
/// Both directions come from captures of the wire: a download established the framing and
/// the section map, and a no-op upload — CHIRP writing back the bytes it had just read —
/// established the write opcode, the acknowledgement and the pacing. [protocol §5]
/// </summary>
public sealed class Ha1gProtocol : IRadioProtocol
{
    private static readonly byte[] Magic = "RDTP"u8.ToArray();

    /// <summary>Constant in all 118 captured frames. [protocol §2]</summary>
    private static readonly byte[] FrameHeader = [0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00];

    private const byte Terminator = 0xFF;
    private const int HeaderSize = 14;                   // magic(4) + header(8) + length(2)
    private const int FrameOverhead = HeaderSize + 3;    // + crc(2) + terminator(1)

    // The op field is one bit of direction and one bit of kind: bit 0 set means "from the
    // radio", bit 1 set means "read". The hello is therefore just a write to section 0.
    // [protocol §3]
    private const byte OpWrite = 0x00;
    private const byte OpWriteAck = 0x01;
    private const byte OpRead = 0x02;
    private const byte OpReadReply = 0x03;

    private const byte OpHello = OpWrite;
    private const byte OpHelloReply = OpWriteAck;

    private const byte CmdHello = 0x00;
    private const byte CmdEndSession = 0x6F;

    /// <summary>The radio took 1.07 s to answer the hello on this unit; everything else, under 90 ms.</summary>
    private static readonly TimeSpan HelloTimeout = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(2);
    /// <summary>A flash write acknowledgement took up to 276 ms in the capture.</summary>
    private static readonly TimeSpan WriteTimeout = TimeSpan.FromSeconds(5);

    /// <summary>Gap between block reads; CHIRP left ~180 ms and the radio never needed it. [protocol §4.5]</summary>
    public int BlockGapMs { get; init; } = 30;

    /// <summary>
    /// The radio will not open a new session immediately after the previous one closed: a
    /// command run straight after another fails the handshake, and the same command run again
    /// succeeds. Retrying with a pause is what makes back-to-back reads work. [protocol §4.6]
    /// </summary>
    public int HandshakeRetries { get; init; } = 4;
    public int HandshakeRetryDelayMs { get; init; } = 1200;

    /// <summary>Settle time between opening the port and sending the hello.</summary>
    public int OpenSettleMs { get; init; } = 300;

    /// <summary>
    /// Gap between a write acknowledgement and the next write block. The vendor tool leaves
    /// 795 ms with a spread of nine, which is far too consistent to be incidental — this is a
    /// flash write, and the radio is being given time to finish one. Reads get 30 ms.
    ///
    /// Reproduced rather than tuned. Two of this project's worst days came from a write path
    /// that did something the captured one did not. [protocol §5.3, known-traps §3]
    /// </summary>
    public int WriteGapMs { get; init; } = 795;

    private bool _open;
    private string? _identity;

    // ------------------------------------------------------------ session

    public async Task<RadioIdentity> IdentifyAsync(ISerialLink link, CancellationToken ct)
    {
        await HandshakeAsync(link, ct);
        return new RadioIdentity(
            Model: _identity!.Split('-')[0].Trim(),          // "HA1G -00000…-PCB-01" -> "HA1G"
            FirmwareVersion: null,                           // not in the hello reply
            BuildDate: null,
            CodeplugMemoryStart: 0,
            CodeplugMemoryEnd: (uint)Layout.ImageSize - 1,
            RawIdentifyHex: Convert.ToHexString(Encoding.ASCII.GetBytes(_identity)));
    }

    private async Task HandshakeAsync(ISerialLink link, CancellationToken ct)
    {
        if (_open) return;
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                await TryHandshakeAsync(link, ct);
                return;
            }
            catch (Ha1gProtocolException) when (attempt + 1 < HandshakeRetries)
            {
                // Almost always the radio still finishing the previous session. [protocol §4.6]
                await Task.Delay(HandshakeRetryDelayMs, ct);
            }
            catch (Ha1gProtocolException e)
            {
                throw new Ha1gProtocolException(
                    $"{e.Message} Handshake failed {HandshakeRetries} times. Check that the " +
                    "programming plug is screwed down — it is a threaded waterproof connector " +
                    "and resting it in the socket looks identical to a seated one — and that " +
                    "the radio is on. [ha1g-protocol.md §0]");
            }
        }
    }

    private async Task TryHandshakeAsync(ISerialLink link, CancellationToken ct)
    {
        if (OpenSettleMs > 0) await Task.Delay(OpenSettleMs, ct);
        link.DiscardInput();

        // "HA1G " padded with NULs to 41 bytes, and the frame goes out **twice** in one
        // write — that is what the capture shows the host doing. [protocol §4.1]
        var payload = new byte[6 + 41];
        payload[0] = CmdHello;
        payload[1] = OpHello;
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(2), 0);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(4), 1);
        "HA1G "u8.CopyTo(payload.AsSpan(6));

        var frame = BuildFrame(payload);
        var twice = new byte[frame.Length * 2];
        frame.CopyTo(twice, 0);
        frame.CopyTo(twice, frame.Length);
        await link.WriteAsync(twice, ct);

        var reply = await ReadFrameAsync(link, HelloTimeout, ct);
        if (reply[0] != CmdHello || reply[1] != OpHelloReply)
            throw new Ha1gProtocolException(
                $"Handshake: expected a hello reply, got cmd 0x{reply[0]:X2} op 0x{reply[1]:X2}.");

        _identity = Encoding.ASCII.GetString(reply[6..]).TrimEnd('\0', ' ');
        _open = true;

        // The hello goes out twice (§4.1) and a retry sends it twice more, so the radio can
        // have several replies queued behind the one we just consumed. Let them arrive and
        // drop them, or the first section read reads a hello instead of its section.
        await Task.Delay(250, ct);
        link.DiscardInput();
    }

    public async Task EndSessionAsync(ISerialLink link, CancellationToken ct)
    {
        if (_open)
        {
            // cmd 0x6F op 0x00, one zero byte of data. The radio does not reply. [protocol §4.4]
            var payload = new byte[7];
            payload[0] = CmdEndSession;
            payload[1] = OpHello;
            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(2), 0);
            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(4), 1);
            try { await link.WriteAsync(BuildFrame(payload), ct); }
            catch (Exception) { /* teardown is best-effort; a failed session must still close */ }
        }
        _open = false;
    }

    // ------------------------------------------------------------ read

    public async Task<byte[]> ReadImageAsync(ISerialLink link, IProgress<TransferProgress>? progress,
                                             CancellationToken ct)
    {
        await HandshakeAsync(link, ct);
        var image = new byte[Layout.ImageSize];
        int total = Layout.ImageSize, done = 0;

        foreach (var section in Layout.Sections)
        {
            var bytes = await ReadSectionAsync(link, section, p =>
            {
                progress?.Report(new TransferProgress($"read {section.Name}", done + p, total));
            }, ct);

            // The radio reports its own block count, so a firmware whose sections are a
            // different size is caught here rather than silently producing a differently
            // shaped image. [protocol §4.3]
            if (bytes.Length != section.Length)
                throw new Ha1gProtocolException(
                    $"Section 0x{section.Command:X2} ({section.Name}) returned {bytes.Length} bytes, " +
                    $"but ha1g-protocol.md §4.3 says {section.Length}. This is a firmware this " +
                    "codec has not seen; refusing rather than guessing at the layout.");

            bytes.CopyTo(image.AsSpan(Layout.OffsetOf(section.Command)));
            done += bytes.Length;
            progress?.Report(new TransferProgress($"read {section.Name}", done, total));
        }
        return image;
    }

    private async Task<byte[]> ReadSectionAsync(ISerialLink link, Section section,
                                                Action<int> progress, CancellationToken ct)
    {
        var blocks = new List<byte[]>();
        int blockCount = 1;
        for (int index = 0; index < blockCount; index++)
        {
            if (index > 0 && BlockGapMs > 0) await Task.Delay(BlockGapMs, ct);

            var payload = new byte[8];
            payload[0] = section.Command;
            payload[1] = OpRead;
            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(2), 0);
            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(4), 1);
            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(6), (ushort)index);
            await link.WriteAsync(BuildFrame(payload), ct);

            var reply = await ReadFrameAsync(link, CommandTimeout, ct);
            // A duplicate hello reply can still be in flight when the first section request
            // goes out. Skipping it is safe and specific: it is the one frame the radio sends
            // unprompted, and anything else unexpected still fails below.
            for (int skips = 0; skips < 3 && reply.Length >= 2
                                && reply[0] == CmdHello && reply[1] == OpHelloReply; skips++)
                reply = await ReadFrameAsync(link, CommandTimeout, ct);

            if (reply.Length < 6)
                throw new Ha1gProtocolException($"Section 0x{section.Command:X2}: short reply.");
            if (reply[0] != section.Command || reply[1] != OpReadReply)
                throw new Ha1gProtocolException(
                    $"Section 0x{section.Command:X2} block {index}: got cmd 0x{reply[0]:X2} " +
                    $"op 0x{reply[1]:X2}.");

            int gotIndex = BinaryPrimitives.ReadUInt16LittleEndian(reply.AsSpan(2));
            blockCount = BinaryPrimitives.ReadUInt16LittleEndian(reply.AsSpan(4));
            if (gotIndex != index)
                throw new Ha1gProtocolException(
                    $"Section 0x{section.Command:X2}: asked for block {index}, got {gotIndex}.");
            if (blockCount is < 1 or > 4096)
                throw new Ha1gProtocolException(
                    $"Section 0x{section.Command:X2}: implausible block count {blockCount}.");

            blocks.Add(reply[6..]);
            progress(blocks.Sum(b => b.Length));
        }
        return [.. blocks.SelectMany(b => b)];
    }

    // ------------------------------------------------------------ write

    /// <summary>
    /// Write the five sections the vendor tool writes, in its order, at its pacing.
    ///
    /// The other five are **never sent**. Two of them (`0x02`, `0x03`) are the radio's own
    /// identity and one (`0x04`) is its version; the vendor tool reads them and leaves them
    /// alone, and so does this. Sending a section the vendor tool never sends is exactly the
    /// move that destroyed the operator's codeplug twice on the AnyTone. [protocol §5]
    /// </summary>
    public async Task WriteImageAsync(ISerialLink link, ReadOnlyMemory<byte> image,
                                      ReadOnlyMemory<byte>? baseline, IProgress<TransferProgress>? progress,
                                      CancellationToken ct)
    {
        if (image.Length != Layout.ImageSize)
            throw new Ha1gProtocolException($"Image must be {Layout.ImageSize} bytes, got {image.Length}.");

        await HandshakeAsync(link, ct);

        // The vendor tool reads the version section before writing anything. Whether the radio
        // requires it is unknown; one frame is a cheap way not to find out the hard way.
        // [protocol §5.1]
        await ReadSectionAsync(link, Layout.SectionOf(Layout.VersionCommand), _ => { }, ct);

        var plan = Layout.Sections.Where(s => s.IsWritable).ToList();
        int total = plan.Sum(s => s.WriteLength), done = 0;

        foreach (var section in plan)
        {
            // I8: only sections the capture shows being written may be written, and only at
            // the length it shows.
            var payload = new byte[section.WriteLength];
            int copy = Math.Min(section.Length, section.WriteLength);
            image.Span.Slice(Layout.OffsetOf(section.Command), copy).CopyTo(payload);
            // `0x07` and `0x0F` go out longer than they come back, zero-filled. [protocol §5.2]

            int blocks = (payload.Length + Layout.BlockSize - 1) / Layout.BlockSize;
            for (int index = 0; index < blocks; index++)
            {
                if (index > 0 && WriteGapMs > 0) await Task.Delay(WriteGapMs, ct);

                int at = index * Layout.BlockSize;
                int len = Math.Min(Layout.BlockSize, payload.Length - at);

                var frame = new byte[6 + len];
                frame[0] = section.Command;
                frame[1] = OpWrite;
                BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(2), (ushort)index);
                BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(4), (ushort)blocks);
                payload.AsSpan(at, len).CopyTo(frame.AsSpan(6));
                await link.WriteAsync(BuildFrame(frame), ct);

                var ack = await ReadFrameAsync(link, WriteTimeout, ct);
                if (ack.Length < 8 || ack[0] != section.Command || ack[1] != OpWriteAck)
                    throw new Ha1gProtocolException(
                        $"Write 0x{section.Command:X2} block {index}: expected an acknowledgement, " +
                        $"got cmd 0x{ack[0]:X2} op 0x{ack[1]:X2}.");

                // The acknowledgement echoes the block it accepted, in its *data* field.
                int acked = BinaryPrimitives.ReadUInt16LittleEndian(ack.AsSpan(6));
                if (acked != index)
                    throw new Ha1gProtocolException(
                        $"Write 0x{section.Command:X2}: sent block {index}, radio acknowledged {acked}.");

                done += len;
                progress?.Report(new TransferProgress($"write {section.Name}", done, total));
            }
            await Task.Delay(WriteGapMs, ct);
        }
    }

    // ------------------------------------------------------------ framing

    /// <summary>
    /// `"RDTP" | 01 00 00 00 00 00 00 00 | len:u16le | payload | crc:u16le | 0xFF`, where the
    /// CRC is CRC-16/ARC over everything from the magic through the payload. [protocol §2]
    /// </summary>
    internal static byte[] BuildFrame(ReadOnlySpan<byte> payload)
    {
        var frame = new byte[FrameOverhead + payload.Length];
        Magic.CopyTo(frame, 0);
        FrameHeader.CopyTo(frame, 4);
        BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(12), (ushort)payload.Length);
        payload.CopyTo(frame.AsSpan(HeaderSize));
        int end = HeaderSize + payload.Length;
        BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(end), Crc16Arc(frame.AsSpan(0, end)));
        frame[end + 2] = Terminator;
        return frame;
    }

    /// <summary>
    /// CRC-16/ARC: poly 0x8005 reflected, init 0x0000, no final xor. Identified by fitting the
    /// standard catalogue against all 118 captured frames at once. [protocol §2]
    /// </summary>
    internal static ushort Crc16Arc(ReadOnlySpan<byte> data)
    {
        ushort crc = 0x0000;
        foreach (byte b in data)
        {
            crc ^= b;
            for (int i = 0; i < 8; i++)
                crc = (ushort)((crc & 1) != 0 ? (crc >> 1) ^ 0xA001 : crc >> 1);
        }
        return crc;
    }

    /// <summary>Read one frame and return its payload.</summary>
    private static async Task<byte[]> ReadFrameAsync(ISerialLink link, TimeSpan timeout, CancellationToken ct)
    {
        var head = new byte[HeaderSize];
        if (!await ReadExactAsync(link, head, timeout, ct))
            throw new Ha1gProtocolException("Timed out waiting for a frame header.");
        if (!head.AsSpan(0, 4).SequenceEqual(Magic))
            throw new Ha1gProtocolException(
                $"Frame does not start with 'RDTP': {Convert.ToHexString(head.AsSpan(0, 4))}.");

        int length = BinaryPrimitives.ReadUInt16LittleEndian(head.AsSpan(12));
        if (length is < 2 or > 4096)
            throw new Ha1gProtocolException($"Implausible frame length {length}.");

        // Parse by length, never by scanning for 0xFF: payload bytes are frequently 0xFF —
        // an erased record is nothing else. [protocol §2]
        var rest = new byte[length + 3];
        if (!await ReadExactAsync(link, rest, timeout, ct))
            throw new Ha1gProtocolException($"Timed out reading a {length}-byte payload.");

        var frame = new byte[HeaderSize + rest.Length];
        head.CopyTo(frame, 0);
        rest.CopyTo(frame, HeaderSize);

        int end = HeaderSize + length;
        ushort want = BinaryPrimitives.ReadUInt16LittleEndian(frame.AsSpan(end));
        ushort got = Crc16Arc(frame.AsSpan(0, end));
        if (want != got)
            throw new Ha1gProtocolException($"Frame CRC 0x{want:X4}, computed 0x{got:X4}.");
        if (frame[end + 2] != Terminator)
            throw new Ha1gProtocolException($"Frame terminator was 0x{frame[end + 2]:X2}, not 0xFF.");

        return frame[HeaderSize..end];
    }

    private static async Task<bool> ReadExactAsync(ISerialLink link, Memory<byte> buffer,
                                                   TimeSpan timeout, CancellationToken ct)
    {
        int got = 0;
        var deadline = DateTime.UtcNow + timeout;
        while (got < buffer.Length)
        {
            var remaining = deadline - DateTime.UtcNow;
            if (remaining <= TimeSpan.Zero) return false;
            int n = await link.ReadAsync(buffer[got..], remaining, ct);
            if (n == 0) return false;
            got += n;
        }
        return true;
    }
}
