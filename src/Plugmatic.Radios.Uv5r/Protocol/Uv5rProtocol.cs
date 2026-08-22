using Plugmatic.Radios.Uv5r.Format;

namespace Plugmatic.Radios.Uv5r.Protocol;

public sealed class Uv5rProtocolException(string message) : Exception(message);

/// <summary>
/// Baofeng UV-5RA serial protocol, implemented from docs/formats/uv5r-protocol.md — which
/// was written from USB captures of CHIRP talking to this radio, not from CHIRP's source.
/// Contains no bootloader or firmware path (D14); writes are bounds-checked against the
/// region table (I8).
/// </summary>
public sealed class Uv5rProtocol : IRadioProtocol
{
    private const byte Ack = 0x06;
    private const byte CmdRead = (byte)'S';
    private const byte CmdData = (byte)'X';

    /// <summary>The handshake opener. [protocol §2]</summary>
    private static readonly byte[] Magic = [0x50, 0xBB, 0xFF, 0x20, 0x12, 0x07, 0x25];

    private static readonly TimeSpan CommandTimeout = TimeSpan.FromMilliseconds(1500);

    /// <summary>
    /// Gap between the magic's bytes. CHIRP sends them individually ~11-16 ms apart, far
    /// longer than the ~1 ms a byte takes at 9600, so the pacing is deliberate. A single
    /// 7-byte write never got an answer from this radio. [protocol §2]
    /// </summary>
    public int MagicByteGapMs { get; init; } = 15;

    public int HandshakeRetries { get; init; } = 5;

    private bool _open;
    private byte[]? _identity;

    // ------------------------------------------------------------ session

    public async Task<RadioIdentity> IdentifyAsync(ISerialLink link, CancellationToken ct)
    {
        await HandshakeAsync(link, ct);
        return new RadioIdentity(
            Model: "UV-5R",
            FirmwareVersion: null,
            BuildDate: null,
            CodeplugMemoryStart: Layout.Regions[0].Address,
            CodeplugMemoryEnd: (uint)Layout.Regions[^1].End - 1,
            RawIdentifyHex: Convert.ToHexString(_identity!));
    }

    private async Task HandshakeAsync(ISerialLink link, CancellationToken ct)
    {
        if (_open) return;
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                link.DiscardInput();
                foreach (byte b in Magic)                      // one byte at a time [§2]
                {
                    await link.WriteAsync(new[] { b }, ct);
                    await Task.Delay(MagicByteGapMs, ct);
                }
                var ack = new byte[1];
                if (!await ReadExactAsync(link, ack, CommandTimeout, ct) || ack[0] != Ack)
                    throw new Uv5rProtocolException("no acknowledge to the handshake");

                await link.WriteAsync(new byte[] { 0x02 }, ct);
                var ident = new byte[8];
                if (!await ReadExactAsync(link, ident, CommandTimeout, ct))
                    throw new Uv5rProtocolException("no identify response");

                await link.WriteAsync(new byte[] { Ack }, ct);
                var confirm = new byte[1];
                if (!await ReadExactAsync(link, confirm, CommandTimeout, ct) || confirm[0] != Ack)
                    throw new Uv5rProtocolException("identify was not confirmed");

                _identity = ident;
                _open = true;
                return;
            }
            catch (Uv5rProtocolException) when (attempt + 1 < HandshakeRetries)
            {
                await Task.Delay(300, ct);
            }
            catch (Uv5rProtocolException e)
            {
                throw new Uv5rProtocolException(
                    $"{e.Message}. Is the radio on, the plug fully seated, and — the one that " +
                    "actually catches people — **the volume turned up**? This radio carries " +
                    "programming data on the speaker path and stays silent when it is low. " +
                    "[uv5r-protocol.md §0]");
            }
        }
    }

    public async Task EndSessionAsync(ISerialLink link, CancellationToken ct)
    {
        // The capture shows no teardown command: CHIRP simply stops talking and closes.
        _open = false;
        await Task.CompletedTask;
    }

    // ------------------------------------------------------------ read / write

    /// <summary>Read `length` bytes from `address`, chunked per §3.</summary>
    public async Task<byte[]> ReadRegionAsync(ISerialLink link, ushort address, int length, CancellationToken ct)
    {
        await HandshakeAsync(link, ct);
        var result = new byte[length];
        for (int done = 0; done < length;)
        {
            int want = Math.Min(Layout.ReadChunk, length - done);
            var chunk = await ReadChunkAsync(link, (ushort)(address + done), want, ct);
            chunk.CopyTo(result.AsSpan(done));
            done += want;
        }
        return result;
    }

    private async Task<byte[]> ReadChunkAsync(ISerialLink link, ushort address, int length, CancellationToken ct)
    {
        await link.WriteAsync(new byte[] { CmdRead, (byte)(address >> 8), (byte)address, (byte)length }, ct);

        var header = new byte[4];
        if (!await ReadExactAsync(link, header, CommandTimeout, ct))
            throw new Uv5rProtocolException($"Timeout reading 0x{address:X4}.");
        if (header[0] != CmdData)
            throw new Uv5rProtocolException($"Read 0x{address:X4}: expected 'X', got 0x{header[0]:X2}.");
        ushort echo = (ushort)(header[1] << 8 | header[2]);
        if (echo != address || header[3] != length)
            throw new Uv5rProtocolException(
                $"Read 0x{address:X4}: echo 0x{echo:X4}+{header[3]} does not match the request.");

        var data = new byte[length];
        if (!await ReadExactAsync(link, data, CommandTimeout, ct))
            throw new Uv5rProtocolException($"Short data reading 0x{address:X4}.");

        await link.WriteAsync(new byte[] { Ack }, ct);          // host acknowledges [§3]
        var ack = new byte[1];
        if (!await ReadExactAsync(link, ack, CommandTimeout, ct) || ack[0] != Ack)
            throw new Uv5rProtocolException($"Read 0x{address:X4}: no acknowledge.");
        return data;
    }

    /// <summary>Write one 16-byte chunk. Bounds-checked (I8). [protocol §3/§5]</summary>
    public async Task WriteChunkAsync(ISerialLink link, ushort address, ReadOnlyMemory<byte> data, CancellationToken ct)
    {
        if (data.Length != Layout.WriteChunk)
            throw new Uv5rProtocolException($"Writes must be {Layout.WriteChunk} bytes, got {data.Length}.");
        if (!Layout.IsWritable(address, data.Length))
            throw new Uv5rProtocolException(
                $"I8 bounds violation: 0x{address:X4}+{data.Length} is outside the writable map " +
                "in uv5r-protocol.md §4. Refusing.");

        await HandshakeAsync(link, ct);
        var frame = new byte[4 + Layout.WriteChunk];
        frame[0] = CmdData;
        frame[1] = (byte)(address >> 8);
        frame[2] = (byte)address;
        frame[3] = Layout.WriteChunk;
        data.Span.CopyTo(frame.AsSpan(4));
        await link.WriteAsync(frame, ct);

        var ack = new byte[1];
        if (!await ReadExactAsync(link, ack, CommandTimeout, ct) || ack[0] != Ack)
            throw new Uv5rProtocolException($"Write 0x{address:X4}: no acknowledge.");
    }

    // ------------------------------------------------------------ image

    public async Task<byte[]> ReadImageAsync(ISerialLink link, IProgress<TransferProgress>? progress, CancellationToken ct)
    {
        await HandshakeAsync(link, ct);          // the radio answers nothing before it
        var image = new byte[Layout.ImageSize];
        int total = Layout.ImageSize, done = 0;
        foreach (var region in Layout.Regions)
        {
            for (int n = 0; n < region.Length; n += Layout.ReadChunk)
            {
                int want = Math.Min(Layout.ReadChunk, region.Length - n);
                var chunk = await ReadChunkAsync(link, (ushort)(region.Address + n), want, ct);
                chunk.CopyTo(image.AsSpan(Layout.OffsetOf((ushort)(region.Address + n))));
                done += want;
                progress?.Report(new TransferProgress("read", done, total));
            }
        }
        return image;
    }

    public async Task WriteImageAsync(ISerialLink link, ReadOnlyMemory<byte> image, ReadOnlyMemory<byte>? baseline,
                                      IProgress<TransferProgress>? progress, CancellationToken ct)
    {
        if (image.Length != Layout.ImageSize)
            throw new Uv5rProtocolException($"Image must be {Layout.ImageSize} bytes, got {image.Length}.");

        await HandshakeAsync(link, ct);
        var plan = new List<(ushort Address, int Offset)>();
        foreach (var region in Layout.Regions)
            for (int n = 0; n < region.Length; n += Layout.WriteChunk)
            {
                ushort at = (ushort)(region.Address + n);
                if (Layout.IsWritable(at, Layout.WriteChunk))
                    plan.Add((at, Layout.OffsetOf(at)));
            }

        int done = 0, total = plan.Count * Layout.WriteChunk;
        foreach (var (address, offset) in plan)
        {
            await WriteChunkAsync(link, address, image.Slice(offset, Layout.WriteChunk), ct);
            done += Layout.WriteChunk;
            progress?.Report(new TransferProgress("write", done, total));
        }
    }

    // ------------------------------------------------------------ link helper

    private static async Task<bool> ReadExactAsync(ISerialLink link, Memory<byte> buffer, TimeSpan timeout, CancellationToken ct)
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
