using System.Buffers.Binary;
using System.Text;
using Plugmatic.Radios;
using Plugmatic.Radios.Dm32uvRf.Format;
using Plugmatic.Radios.Dm32uvRf.Protocol;

namespace Plugmatic.Tests;

/// <summary>
/// In-process ISerialLink implementing the RADIO side of docs/formats/dm32uv-rf-protocol.md:
/// a DM-32UV running RadioFoundry. When a real capture contradicts this class, one of them is
/// wrong and the doc gets fixed.
/// </summary>
public sealed class FakeRadioFoundry : ISerialLink
{
    public const uint ImageBase = 0x700000;        // [protocol §5]
    private const uint EepromEnd = 0x710000;
    private const uint FlashStart = 0x720000;
    private const uint FlashEnd = 0xF00000;
    private const uint ChipSize = 0x1000000;
    private const int Sector = 0x1000;

    private readonly Dictionary<uint, byte[]> _sectors = [];
    private readonly Queue<byte> _toHost = new();
    private readonly List<byte> _fromHost = [];

    private (uint Number, byte[] Buffer)? _pending;
    private bool _committedThisSession;

    public string? Board { get; init; } = "DM-32UV";
    public uint RadioType { get; init; } = 6;
    public string Git { get; init; } = "59fa5a15";
    /// <summary>Present only in a build made from a release tag. [protocol §3]</summary>
    public string? Release { get; init; }
    public string BuildDate { get; init; } = "20261215010035";
    /// <summary>False models a build without the debug link: its frames go unanswered.</summary>
    public bool DebugLink { get; init; } = true;
    /// <summary>Where area 2 reads really come from; differs from ImageBase to fail §4.1.</summary>
    public uint EepromBase { get; init; } = ImageBase;

    /// <summary>The settings region still holds stock-firmware data: every prepare is refused. [protocol §6.4]</summary>
    public bool ForeignSettingsRegion { get; set; }
    /// <summary>What the radio shows for VFO A in place of the stored record. [protocol §5.2]</summary>
    public byte[]? LiveVfoA { get; set; }

    // Fault injection
    /// <summary>The next N replies are lost on the way to the host.</summary>
    public int LoseReplies { get; set; }
    /// <summary>Line noise delivered ahead of the next reply.</summary>
    public byte[]? NoiseBeforeNextReply { get; set; }
    /// <summary>The next commit stores one wrong byte and still acknowledges.</summary>
    public bool CorruptNextCommit { get; set; }

    public List<uint> PreparedSectors { get; } = [];
    public List<uint> CommittedSectors { get; } = [];
    public List<string> Requests { get; } = [];
    public int Reloads { get; private set; }
    public int Reboots { get; private set; }
    public int JunkBytes { get; private set; }

    // ------------------------------------------------------------ test access to the flash

    public byte[] Peek(uint address, int length)
    {
        var data = new byte[length];
        for (int i = 0; i < length; i++)
        {
            uint a = address + (uint)i;
            data[i] = _sectors.TryGetValue(a / Sector, out var s) ? s[a % Sector] : (byte)0xFF;
        }
        return data;
    }

    public void Poke(uint address, ReadOnlySpan<byte> data)
    {
        for (int i = 0; i < data.Length; i++)
        {
            uint a = address + (uint)i;
            if (!_sectors.TryGetValue(a / Sector, out var s))
            {
                s = new byte[Sector];
                s.AsSpan().Fill(0xFF);
                _sectors[a / Sector] = s;
            }
            s[a % Sector] = data[i];
        }
    }

    /// <summary>Store an image's read regions where the radio keeps them.</summary>
    public void LoadImage(byte[] image)
    {
        foreach (var region in Layout.ReadRegions)
            Poke(ImageBase + (uint)region.Start, image.AsSpan(region.Start, region.Length));
    }

    /// <summary>The image a read would return, taken straight from the flash.</summary>
    public byte[] Image()
    {
        var image = new byte[Layout.ImageSize];
        image.AsSpan().Fill(0xFF);
        foreach (var region in Layout.ReadRegions)
            Peek(ImageBase + (uint)region.Start, region.Length).CopyTo(image.AsSpan(region.Start));
        return image;
    }

    // ------------------------------------------------------------ ISerialLink (host side)

    public Task OpenAsync(SerialSettings settings, CancellationToken ct) => Task.CompletedTask;

    public ValueTask<int> ReadAsync(Memory<byte> buffer, TimeSpan timeout, CancellationToken ct)
    {
        int n = 0;
        while (n < buffer.Length && _toHost.Count > 0) buffer.Span[n++] = _toHost.Dequeue();
        return ValueTask.FromResult(n);
    }

    public ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct)
    {
        _fromHost.AddRange(buffer.ToArray());
        while (TryConsumeRequest()) { }
        return ValueTask.CompletedTask;
    }

    public void DiscardInput() => _toHost.Clear();
    public void SetDtr(bool asserted) { }
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    // ------------------------------------------------------------ host link dispatch [protocol §2]

    private void Reply(params byte[] bytes)
    {
        if (NoiseBeforeNextReply is { } noise)
        {
            foreach (var b in noise) _toHost.Enqueue(b);
            NoiseBeforeNextReply = null;
        }
        if (LoseReplies > 0) { LoseReplies--; return; }
        foreach (var b in bytes) _toHost.Enqueue(b);
    }

    private bool Take(int length, out byte[] request)
    {
        request = [];
        if (_fromHost.Count < length) return false;
        request = [.. _fromHost.Take(length)];
        _fromHost.RemoveRange(0, length);
        return true;
    }

    private bool TryConsumeRequest()
    {
        if (_fromHost.Count == 0) return false;
        switch (_fromHost[0])
        {
            case 0xA5:
                if (_fromHost.Count < 2) return false;
                if (_fromHost[1] != 0x5A) { _fromHost.RemoveAt(0); JunkBytes++; return true; }
                return TryDebugFrame();
            case (byte)'R':
                if (!Take(8, out var read)) return false;
                HandleRead(read);
                return true;
            case (byte)'X' or (byte)'W':
                return TryWriteRequest();
            case (byte)'C':
                return TryControl();
            default:
                // A byte no request starts with is dropped and never answered. [protocol §2]
                _fromHost.RemoveAt(0);
                JunkBytes++;
                return true;
        }
    }

    // ------------------------------------------------------------ debug link [protocol §3]

    private bool TryDebugFrame()
    {
        if (_fromHost.Count < 6) return false;
        int length = _fromHost[4] | _fromHost[5] << 8;
        if (!Take(6 + length + 2, out var frame)) return false;
        Requests.Add($"debug {frame[2]:X2}");
        if (!DebugLink) return true;
        if (Dm32uvRfProtocol.Crc16(frame.AsSpan(2, 4 + length)) != BinaryPrimitives.ReadUInt16LittleEndian(frame.AsSpan(6 + length)))
            return true;

        byte[] payload = frame[2] == 0x02
            ? [0, .. Encoding.ASCII.GetBytes(
                $"proto=1\nview=7\ngit={Git}\n" + (Release is null ? "" : $"release={Release}\n") +
                "source=official\n" + (Board is null ? "" : $"board={Board}\n") +
                "features=FM,SUBTONE,DMR,HOSTLINK,DEBUGLINK\ndisplay=240x320x4\nuptime_ms=123456\n")]
            : [1];                                                        // unknown command
        var reply = new byte[6 + payload.Length + 2];
        reply[0] = 0xA5; reply[1] = 0x5A; reply[2] = (byte)(frame[2] | 0x80); reply[3] = frame[3];
        BinaryPrimitives.WriteUInt16LittleEndian(reply.AsSpan(4), (ushort)payload.Length);
        payload.CopyTo(reply.AsSpan(6));
        BinaryPrimitives.WriteUInt16LittleEndian(reply.AsSpan(6 + payload.Length),
            Dm32uvRfProtocol.Crc16(reply.AsSpan(2, 4 + payload.Length)));
        Reply(reply);
        return true;
    }

    // ------------------------------------------------------------ reads [protocol §5]

    private void HandleRead(byte[] request)
    {
        byte area = request[1];
        uint address = BinaryPrimitives.ReadUInt32BigEndian(request.AsSpan(2));
        int length = BinaryPrimitives.ReadUInt16BigEndian(request.AsSpan(6));
        Requests.Add($"R {area} {address:X6} {length}");
        byte[] data;
        switch (area)
        {
            case 1 when address + (uint)length <= ChipSize && length <= 0x8000:
                data = Peek(address, length);
                OverlayLiveVfo(data, address);
                break;
            case 2 when address + (uint)length <= 0x10000:
                data = Peek(EepromBase + address, length);
                OverlayLiveVfo(data, EepromBase + address);
                break;
            case 9:
                data = RadioInfo();
                break;
            default:
                Reply((byte)'-');
                return;
        }
        var reply = new byte[3 + data.Length];
        reply[0] = (byte)'R';
        BinaryPrimitives.WriteUInt16BigEndian(reply.AsSpan(1), (ushort)data.Length);
        data.CopyTo(reply.AsSpan(3));
        Reply(reply);
    }

    private void OverlayLiveVfo(byte[] data, uint address)
    {
        if (LiveVfoA is not { } live) return;
        uint vfo = ImageBase + (uint)Layout.VfoA.Start;
        for (int i = 0; i < data.Length; i++)
        {
            uint a = address + (uint)i;
            if (a >= vfo && a < vfo + live.Length) data[i] = live[a - vfo];
        }
    }

    /// <summary>46 bytes, structure version 3. [protocol §4]</summary>
    private byte[] RadioInfo()
    {
        var info = new byte[46];
        BinaryPrimitives.WriteUInt32LittleEndian(info, 3);
        BinaryPrimitives.WriteUInt32LittleEndian(info.AsSpan(4), RadioType);
        Encoding.ASCII.GetBytes(Git).CopyTo(info.AsSpan(8));
        Encoding.ASCII.GetBytes(BuildDate).CopyTo(info.AsSpan(24));
        BinaryPrimitives.WriteUInt32LittleEndian(info.AsSpan(40), 0x4018);
        return info;
    }

    // ------------------------------------------------------------ writes [protocol §6]

    private static bool Writable(uint sector)
    {
        uint address = sector * Sector;
        return address >= ImageBase && address + Sector <= EepromEnd
               || address >= FlashStart && address + Sector <= FlashEnd;
    }

    private bool TryWriteRequest()
    {
        if (_fromHost.Count < 2) return false;
        bool real = _fromHost[0] == (byte)'X';        // 'W' is acknowledged and does nothing
        byte sub = _fromHost[1];
        switch (sub)
        {
            case 1:
            {
                if (!Take(5, out var r)) return false;
                uint sector = (uint)(r[2] << 16 | r[3] << 8 | r[4]);
                Requests.Add($"{(char)r[0]} 1 {sector:X}");
                if (!real) { Reply(r[0], 1); return true; }
                if (_pending is not null) { _pending = null; Reply((byte)'-'); return true; }
                if (ForeignSettingsRegion || !Writable(sector)) { Reply((byte)'-'); return true; }
                _pending = (sector, Peek(sector * Sector, Sector));
                PreparedSectors.Add(sector);
                Reply(r[0], 1);
                return true;
            }
            case 2 or 4 or 7:
            {
                if (_fromHost.Count < 8) return false;
                int length = _fromHost[6] << 8 | _fromHost[7];
                if (!Take(8 + length, out var r)) return false;
                uint address = BinaryPrimitives.ReadUInt32BigEndian(r.AsSpan(2));
                Requests.Add($"{(char)r[0]} {sub} {address:X6} {length}");
                if (!real || sub == 4) { Reply(r[0], sub); return true; }
                if (sub == 7 || _pending is not { } pending) { _pending = null; Reply((byte)'-'); return true; }
                for (int i = 0; i < length; i++)
                {
                    uint a = address + (uint)i;
                    if (a / Sector == pending.Number) pending.Buffer[a % Sector] = r[8 + i];   // others ignored
                }
                Reply(r[0], 2);
                return true;
            }
            case 3:
            {
                if (!Take(2, out var r)) return false;
                Requests.Add($"{(char)r[0]} 3");
                if (!real) { Reply(r[0], 3); return true; }
                if (_pending is not { } pending) { Reply((byte)'-'); return true; }
                if (CorruptNextCommit) { pending.Buffer[Sector / 2] ^= 0x5A; CorruptNextCommit = false; }
                _sectors[pending.Number] = pending.Buffer;
                CommittedSectors.Add(pending.Number);
                _committedThisSession = true;
                _pending = null;
                Reply(r[0], 3);
                return true;
            }
            default:
                Take(2, out _);
                _pending = null;
                Reply((byte)'-');
                return true;
        }
    }

    // ------------------------------------------------------------ control [protocol §6.3]

    private bool TryControl()
    {
        if (_fromHost.Count < 2) return false;
        byte sub = _fromHost[1];
        byte[] r;
        if (sub == 2)
        {
            int nul = _fromHost.IndexOf(0, 7);
            int length = nul >= 0 ? Math.Min(nul + 1, 23) : _fromHost.Count >= 23 ? 23 : 0;
            if (length == 0 || !Take(length, out r)) return false;
        }
        else if (sub == 6)
        {
            if (_fromHost.Count < 3) return false;
            if (!Take(_fromHost[2] == 7 ? 7 : 3, out r)) return false;
        }
        else if (!Take(2, out r)) return false;

        Requests.Add($"C {string.Join(" ", r.Skip(1).Take(2))}");
        if (sub == 5)
        {
            _pending = null;
            if (_committedThisSession) Reloads++;
            _committedThisSession = false;
        }
        if (sub == 6 && r[2] is 0 or 1) Reboots++;
        Reply((byte)'-');                              // "done", for every C request
        return true;
    }
}
