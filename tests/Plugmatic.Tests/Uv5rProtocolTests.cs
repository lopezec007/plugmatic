using Plugmatic.Radios;
using Plugmatic.Radios.Uv5r.Format;
using Plugmatic.Radios.Uv5r.Protocol;

namespace Plugmatic.Tests;

/// <summary>
/// In-process UV-5RA: the executable form of docs/formats/uv5r-protocol.md, which was itself
/// written from USB captures of CHIRP talking to the radio. When a capture and this class
/// disagree, the document is wrong first.
/// </summary>
public sealed class FakeUv5rRadio : ISerialLink
{
    private static readonly byte[] Magic = [0x50, 0xBB, 0xFF, 0x20, 0x12, 0x07, 0x25];
    private static readonly byte[] Ident = [0xAA, 0x36, 0x76, 0x04, 0x00, 0x05, 0x20, 0xDD];

    private readonly Queue<byte> _toHost = new();
    private readonly List<byte> _fromHost = [];
    private bool _open;

    public Dictionary<ushort, byte> Memory { get; } = [];
    public List<string> Log { get; } = [];

    /// <summary>Whether the magic arrived a byte at a time, as the capture shows CHIRP sending it.</summary>
    public bool MagicArrivedBytewise { get; private set; } = true;

    public Task OpenAsync(SerialSettings settings, CancellationToken ct)
    {
        Log.Add($"open@{settings.BaudRate}");
        return Task.CompletedTask;
    }

    public ValueTask<int> ReadAsync(Memory<byte> buffer, TimeSpan timeout, CancellationToken ct)
    {
        int n = 0;
        while (n < buffer.Length && _toHost.Count > 0) buffer.Span[n++] = _toHost.Dequeue();
        return ValueTask.FromResult(n);
    }

    public ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct)
    {
        // The magic is the only thing sent byte-at-a-time; anything longer arriving while the
        // session is closed means the host batched it.
        if (!_open && buffer.Length > 1 && buffer.Span[0] == Magic[0]) MagicArrivedBytewise = false;
        _fromHost.AddRange(buffer.ToArray());
        while (Consume()) { }
        return ValueTask.CompletedTask;
    }

    public void DiscardInput() => _toHost.Clear();
    public void SetDtr(bool asserted) { }
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private void Send(params byte[] bytes) { foreach (var b in bytes) _toHost.Enqueue(b); }

    private bool Consume()
    {
        if (_fromHost.Count == 0) return false;

        if (!_open)
        {
            if (_fromHost.Count < Magic.Length) return false;
            if (!_fromHost.Take(Magic.Length).SequenceEqual(Magic)) { _fromHost.RemoveAt(0); return true; }
            _fromHost.RemoveRange(0, Magic.Length);
            Log.Add("magic"); _open = true; Send(0x06);
            return true;
        }

        byte c = _fromHost[0];
        if (c == 0x02) { _fromHost.RemoveAt(0); Log.Add("identify"); Send(Ident); return true; }
        if (c == 0x06) { _fromHost.RemoveAt(0); Send(0x06); return true; }

        if (c == (byte)'S')                                  // read
        {
            if (_fromHost.Count < 4) return false;
            ushort addr = (ushort)(_fromHost[1] << 8 | _fromHost[2]);
            int len = _fromHost[3];
            _fromHost.RemoveRange(0, 4);
            Log.Add($"R:{addr:X4}+{len}");
            Send((byte)'X', (byte)(addr >> 8), (byte)addr, (byte)len);
            for (int i = 0; i < len; i++) Send(Memory.GetValueOrDefault((ushort)(addr + i), (byte)0xFF));
            return true;
        }
        if (c == (byte)'X')                                  // write
        {
            if (_fromHost.Count < 4) return false;
            int len = _fromHost[3];
            if (_fromHost.Count < 4 + len) return false;
            ushort addr = (ushort)(_fromHost[1] << 8 | _fromHost[2]);
            for (int i = 0; i < len; i++) Memory[(ushort)(addr + i)] = _fromHost[4 + i];
            _fromHost.RemoveRange(0, 4 + len);
            Log.Add($"W:{addr:X4}+{len}");
            Send(0x06);
            return true;
        }
        _fromHost.RemoveAt(0);
        return true;
    }
}

public class Uv5rProtocolTests
{
    private static Uv5rProtocol Fast() => new() { MagicByteGapMs = 0 };

    [Fact]
    public async Task Handshake_identifies_the_radio()
    {
        var radio = new FakeUv5rRadio();
        var id = await Fast().IdentifyAsync(radio, CancellationToken.None);

        Assert.Equal("UV-5R", id.Model);
        Assert.Equal("AA367604000520DD", id.RawIdentifyHex);
        Assert.Contains("magic", radio.Log);
        Assert.Contains("identify", radio.Log);
    }

    [Fact]
    public async Task The_magic_goes_out_one_byte_at_a_time()
    {
        // Not cosmetic: a single 7-byte write is what this radio ignored for three sessions,
        // and the capture shows CHIRP pacing the bytes ~15 ms apart. [protocol §2]
        var radio = new FakeUv5rRadio();
        await Fast().IdentifyAsync(radio, CancellationToken.None);
        Assert.True(radio.MagicArrivedBytewise, "the magic was written as one block");
    }

    [Fact]
    public async Task A_full_image_read_covers_the_map_exactly()
    {
        var radio = new FakeUv5rRadio();
        for (ushort a = 0x0000; a < 0x1800; a++) radio.Memory[a] = (byte)(a & 0xFF);
        for (int a = 0x1EC0; a < 0x2000; a++) radio.Memory[(ushort)a] = (byte)(a & 0xFF);

        var image = await Fast().ReadImageAsync(radio, null, CancellationToken.None);

        Assert.Equal(Layout.ImageSize, image.Length);
        Assert.Equal(6464, image.Length);
        Assert.Equal(0x12, image[Layout.OffsetOf(0x0012)]);
        Assert.Equal(0xC5, image[Layout.OffsetOf(0x1EC5)]);
        // Every read is a 0x40 block inside the map, and nothing outside it is touched.
        foreach (var entry in radio.Log.Where(e => e.StartsWith("R:")))
        {
            ushort at = Convert.ToUInt16(entry[2..entry.IndexOf('+')], 16);
            Assert.True(Layout.OffsetOf(at) >= 0, $"read outside the map at 0x{at:X4}");
        }
    }

    [Fact]
    public async Task A_write_never_touches_the_two_unwritten_holes()
    {
        var radio = new FakeUv5rRadio();
        await Fast().WriteImageAsync(radio, new byte[Layout.ImageSize], null, null, CancellationToken.None);

        foreach (var entry in radio.Log.Where(e => e.StartsWith("W:")))
        {
            ushort at = Convert.ToUInt16(entry[2..entry.IndexOf('+')], 16);
            Assert.True(Layout.IsWritable(at, Layout.WriteChunk), $"wrote into a hole at 0x{at:X4}");
        }
        Assert.DoesNotContain(radio.Log, e => e is "W:0CF0+16" or "W:0DF0+16");
    }

    [Fact]
    public async Task Writes_outside_the_map_are_refused()
    {
        var radio = new FakeUv5rRadio();
        var proto = Fast();
        await proto.IdentifyAsync(radio, CancellationToken.None);

        await Assert.ThrowsAsync<Uv5rProtocolException>(() =>
            proto.WriteChunkAsync(radio, 0x1900, new byte[Layout.WriteChunk], CancellationToken.None));
        await Assert.ThrowsAsync<Uv5rProtocolException>(() =>
            proto.WriteChunkAsync(radio, 0x0CF0, new byte[Layout.WriteChunk], CancellationToken.None));
    }

    [Fact]
    public void The_radio_runs_at_9600()
    {
        Assert.Equal(9600, Plugmatic.Radios.Uv5r.Uv5rRadio.Instance.BaudRate);
    }
}
