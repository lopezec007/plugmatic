using System.Buffers.Binary;
using System.Text;
using Plugmatic.Radios.Dm32uvRf.Format;

namespace Plugmatic.Radios.Dm32uvRf.Protocol;

public sealed class Dm32uvRfProtocolException(string message) : Exception(message);

/// <summary>
/// The programming protocol a DM-32UV speaks once it runs RadioFoundry: the open-firmware
/// CPS requests (`R`, `X`, `C`) on the same cable, plus one read-only debug-link query used
/// to learn which board is answering. Every frame cites docs/formats/dm32uv-rf-protocol.md.
///
/// Nothing here can reach the bootloader, and no reboot is ever requested (D14). Writes are
/// refused before a byte is sent unless they fall inside the codeplug regions and above the
/// radio's stock-firmware data. [protocol §6.1]
/// </summary>
public sealed class Dm32uvRfProtocol : IRadioProtocol
{
    /// <summary>The board name RadioFoundry reports for this radio. [protocol §3]</summary>
    public const string ExpectedBoard = "DM-32UV";

    /// <summary>
    /// Where the open-firmware image starts in this radio's data flash. Everything below is
    /// Baofeng's own: the stock codeplug and the factory calibration. [protocol §5]
    /// </summary>
    public const uint WireOffset = 0x700000;
    /// <summary>End of the 64 KiB "EEPROM" half of the image on the wire. [protocol §5]</summary>
    private const uint WireEepromEnd = WireOffset + 0x10000;
    /// <summary>Start of the "flash" half; the gap below it is the radio's own storage.</summary>
    private const uint WireFlashStart = WireOffset + 0x20000;
    private const uint WireFlashEnd = 0xF00000;

    private const byte AreaFlash = 1, AreaEeprom = 2, AreaRadioInfo = 9;
    private const byte Refused = (byte)'-';

    /// <summary>Bytes per read request. [protocol §5.1]</summary>
    public const int ReadBlock = 512;
    /// <summary>Bytes per write-data request. [protocol §6]</summary>
    public const int WriteBlock = 32;
    /// <summary>Further attempts after a spoiled exchange. [protocol §7]</summary>
    private const int Retries = 2;

    /// <summary>Timing, overridable so tests against the fake radio run fast. [protocol §2, §7]</summary>
    public int OpenSettleMs { get; init; } = 300;
    public int ReplyTimeoutMs { get; init; } = 2000;
    public int CommitTimeoutMs { get; init; } = 6000;
    public int DrainQuietMs { get; init; } = 100;

    private RadioIdentity? _identity;
    private bool _cpsUsed;

    // ------------------------------------------------------------ identify

    public async Task<RadioIdentity> IdentifyAsync(ISerialLink link, CancellationToken ct)
    {
        await Task.Delay(OpenSettleMs, ct);
        link.DiscardInput();

        var version = await DebugVersionAsync(link, ct);                     // [protocol §3]
        if (!version.TryGetValue("board", out var board) || board.Length == 0)
            throw new Dm32uvRfProtocolException("RadioFoundry answered, but did not say which board it runs on.");

        var info = await ReadWithRetryAsync(link, AreaRadioInfo, 0, 0x20, ct);    // [protocol §4]
        if (info.Length < 44)
            throw new Dm32uvRfProtocolException($"Radio info is {info.Length} bytes; expected at least 44.");
        uint radioType = BinaryPrimitives.ReadUInt32LittleEndian(info.AsSpan(4));
        string git = Ascii(info.AsSpan(8, 16));
        string build = Ascii(info.AsSpan(24, 16));

        // Only for the board this driver is for: prove the image is where the write path will
        // address it, before anything can be written. Another board is turned away by the
        // model check without being asked anything further. [protocol §4.1]
        if (board == ExpectedBoard) await CheckImageAddressAsync(link, ct);

        string firmware = version.TryGetValue("release", out var release) && release.Length > 0
            ? $"RadioFoundry {release} ({git})"
            : $"RadioFoundry {git}";
        _identity = new RadioIdentity(
            board, $"{firmware}, radio type {radioType}", build,
            WireOffset, WireOffset + (uint)Layout.ReadRegions[^1].End - 1, Convert.ToHexString(info));
        return _identity;
    }

    /// <summary>
    /// The same bytes read two ways: by image address through the radio's own mapping, and at
    /// the data-flash address this driver computes. If they differ, the offset is wrong for
    /// this radio and every write would land somewhere else. [protocol §4.1]
    /// </summary>
    private async Task CheckImageAddressAsync(ISerialLink link, CancellationToken ct)
    {
        const uint address = 0x80;
        const int length = 0x88;                 // device info and general settings
        var mapped = await ReadWithRetryAsync(link, AreaEeprom, address, length, ct);
        var physical = await ReadWithRetryAsync(link, AreaFlash, WireOffset + address, length, ct);
        if (!mapped.AsSpan().SequenceEqual(physical))
            throw new Dm32uvRfProtocolException(
                $"This radio's codeplug is not at 0x{WireOffset:X} in its data flash, where RadioFoundry " +
                "keeps it on a DM-32UV. Nothing was written. This firmware build lays the radio out " +
                "differently from the one this driver was written against; see dm32uv-rf-protocol.md §4.1.");
    }

    private static string Ascii(ReadOnlySpan<byte> field)
    {
        int end = field.IndexOf((byte)0);
        return Encoding.ASCII.GetString(end < 0 ? field : field[..end]);
    }

    // ------------------------------------------------------------ debug link [protocol §3]

    private byte _sequence;

    /// <summary>VERSION: one framed query, answered with `key=value` lines.</summary>
    private async Task<Dictionary<string, string>> DebugVersionAsync(ISerialLink link, CancellationToken ct)
    {
        const byte version = 0x02;
        for (int attempt = 0; ; attempt++)
        {
            byte seq = ++_sequence;
            var frame = new byte[8] { 0xA5, 0x5A, version, seq, 0, 0, 0, 0 };
            BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(6), Crc16(frame.AsSpan(2, 4)));
            await link.WriteAsync(frame, ct);

            if (await TryReadDebugReplyAsync(link, version, seq, ct) is { } payload)
            {
                if (payload.Length == 0 || payload[0] != 0)
                    throw new Dm32uvRfProtocolException(
                        $"RadioFoundry's debug link refused VERSION (status {(payload.Length == 0 ? "missing" : payload[0])}).");
                var values = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var line in Encoding.ASCII.GetString(payload, 1, payload.Length - 1).Split('\n'))
                {
                    int eq = line.IndexOf('=');
                    if (eq > 0) values[line[..eq].Trim()] = line[(eq + 1)..].Trim();
                }
                return values;
            }
            if (attempt == Retries)
                throw new Dm32uvRfProtocolException(
                    "No answer from RadioFoundry. Check the radio is on, at its Home screen, and the cable is " +
                    "seated. If this radio still runs Baofeng's own firmware it is '--radio dm32uv' instead; " +
                    "a RadioFoundry build without the debug link cannot be identified and is not supported.");
            await DrainAsync(link, ct);
        }
    }

    private async Task<byte[]?> TryReadDebugReplyAsync(ISerialLink link, byte command, byte seq, CancellationToken ct)
    {
        var header = new byte[6];
        if (!await TryReadExactAsync(link, header, ReplyTimeoutMs, ct)) return null;
        if (header[0] != 0xA5 || header[1] != 0x5A || header[2] != (command | 0x80) || header[3] != seq) return null;
        int length = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(4));
        if (length > 1024) return null;
        var rest = new byte[length + 2];
        if (!await TryReadExactAsync(link, rest, ReplyTimeoutMs, ct)) return null;

        var summed = new byte[4 + length];
        header.AsSpan(2).CopyTo(summed);
        rest.AsSpan(0, length).CopyTo(summed.AsSpan(4));
        if (Crc16(summed) != BinaryPrimitives.ReadUInt16LittleEndian(rest.AsSpan(length))) return null;
        return rest[..length];
    }

    /// <summary>CRC-16/CCITT-FALSE; `123456789` sums to 0x29B1. [protocol §3]</summary>
    internal static ushort Crc16(ReadOnlySpan<byte> data)
    {
        ushort crc = 0xFFFF;
        foreach (byte b in data)
        {
            crc ^= (ushort)(b << 8);
            for (int bit = 0; bit < 8; bit++)
                crc = (ushort)((crc & 0x8000) != 0 ? crc << 1 ^ 0x1021 : crc << 1);
        }
        return crc;
    }

    // ------------------------------------------------------------ reads [protocol §5]

    /// <summary>`R area addr32 len16` → `R len16 data`; a lone `-` is a refusal.</summary>
    private async Task<byte[]> ReadOnceAsync(ISerialLink link, byte area, uint address, int length, CancellationToken ct)
    {
        _cpsUsed = true;
        var request = new byte[8];
        request[0] = (byte)'R';
        request[1] = area;
        BinaryPrimitives.WriteUInt32BigEndian(request.AsSpan(2), address);
        BinaryPrimitives.WriteUInt16BigEndian(request.AsSpan(6), (ushort)length);
        await link.WriteAsync(request, ct);

        string what = $"read of area {area} at 0x{address:X6}";
        var head = new byte[1];
        if (!await TryReadExactAsync(link, head, ReplyTimeoutMs, ct))
            throw new Dm32uvRfProtocolException($"No reply to the {what}.");
        if (head[0] == Refused) throw new Dm32uvRfProtocolException($"The radio refused the {what}.");
        if (head[0] != (byte)'R')
            throw new Dm32uvRfProtocolException($"Unexpected 0x{head[0]:X2} in reply to the {what}.");
        var len = new byte[2];
        if (!await TryReadExactAsync(link, len, ReplyTimeoutMs, ct))
            throw new Dm32uvRfProtocolException($"Reply to the {what} stopped after its first byte.");
        int returned = BinaryPrimitives.ReadUInt16BigEndian(len);
        // Radio info answers with its own structure length whatever was asked. [protocol §4]
        if (area != AreaRadioInfo && returned != length)
            throw new Dm32uvRfProtocolException($"The {what} returned {returned} bytes for {length} asked.");
        if (returned > 0x8000)
            throw new Dm32uvRfProtocolException($"The {what} claims {returned} bytes, more than a reply can hold.");
        var data = new byte[returned];
        if (!await TryReadExactAsync(link, data, ReplyTimeoutMs, ct))
            throw new Dm32uvRfProtocolException($"Reply to the {what} was cut short.");
        return data;
    }

    /// <summary>
    /// A read changes nothing, so one spoiled by line noise is simply asked again once the
    /// line has gone quiet. [protocol §7]
    /// </summary>
    private async Task<byte[]> ReadWithRetryAsync(ISerialLink link, byte area, uint address, int length, CancellationToken ct)
    {
        for (int attempt = 0; ; attempt++)
        {
            try { return await ReadOnceAsync(link, area, address, length, ct); }
            catch (Dm32uvRfProtocolException) when (attempt < Retries) { await DrainAsync(link, ct); }
        }
    }

    public async Task<byte[]> ReadImageAsync(ISerialLink link, IProgress<TransferProgress>? progress, CancellationToken ct)
    {
        RequireIdentified();
        var image = new byte[Layout.ImageSize];
        image.AsSpan().Fill(0xFF);                                           // unread bytes [format §1]
        int total = Layout.ReadRegions.Sum(r => (r.Length + ReadBlock - 1) / ReadBlock), done = 0;
        foreach (var region in Layout.ReadRegions)
            for (int at = region.Start; at < region.End; at += ReadBlock)
            {
                int n = Math.Min(ReadBlock, region.End - at);
                var data = await ReadWithRetryAsync(link, AreaFlash, WireOffset + (uint)at, n, ct);
                data.CopyTo(image.AsSpan(at));
                progress?.Report(new TransferProgress("read", ++done, total));
            }
        return image;
    }

    // ------------------------------------------------------------ writes [protocol §6]

    /// <summary>One sector's share of a write region, in image addresses.</summary>
    private readonly record struct SectorJob(int Sector, int Start, int End);

    public async Task WriteImageAsync(ISerialLink link, ReadOnlyMemory<byte> image, ReadOnlyMemory<byte>? baseline,
        IProgress<TransferProgress>? progress, CancellationToken ct)
    {
        RequireIdentified();
        if (image.Length != Layout.ImageSize || baseline is { Length: not Layout.ImageSize })
            throw new Dm32uvRfProtocolException($"A dm32uv-rf image is {Layout.ImageSize:N0} bytes.");

        // Plan first and check every address before the first byte goes out. With a baseline
        // only the sectors that differ are sent. [protocol §6.2]
        var jobs = new List<SectorJob>();
        foreach (var region in Layout.WriteRegions)
            for (int sector = region.Start / Layout.SectorSize; sector * Layout.SectorSize < region.End; sector++)
            {
                int start = Math.Max(region.Start, sector * Layout.SectorSize);
                int end = Math.Min(region.End, (sector + 1) * Layout.SectorSize);
                if (baseline is { } b && image.Span[start..end].SequenceEqual(b.Span[start..end])) continue;
                jobs.Add(new SectorJob(sector, start, end));
            }
        foreach (var job in jobs) GuardWritable(job);

        int done = 0;
        foreach (var job in jobs)
        {
            await WriteSectorAsync(link, image, job, ct);
            progress?.Report(new TransferProgress("write", ++done, jobs.Count));
        }
        // Close: the radio re-reads the codeplug it now holds. No reboot is asked for. [protocol §6.3]
        if (jobs.Count > 0) await CloseAsync(link, ct);
    }

    /// <summary>
    /// I8. A job must lie inside a write region, and its sector must be in one of the two
    /// halves of the open-firmware image on the wire. Below them is the stock codeplug and the
    /// factory calibration; between them, the radio's own settings and journal. [protocol §6.1]
    /// </summary>
    private static void GuardWritable(SectorJob job)
    {
        bool inRegion = Layout.WriteRegions.Any(r => job.Start >= r.Start && job.End <= r.End);
        uint wire = WireOffset + (uint)(job.Sector * Layout.SectorSize);
        bool inImage = wire >= WireOffset && wire + Layout.SectorSize <= WireEepromEnd
                       || wire >= WireFlashStart && wire + Layout.SectorSize <= WireFlashEnd;
        if (!inRegion || !inImage || job.Start >= job.End)
            throw new Dm32uvRfProtocolException(
                $"I8 bounds violation: write 0x{job.Start:X5}..0x{job.End:X5} (data flash 0x{wire:X6}) is " +
                "outside the codeplug regions. Refusing.");
    }

    /// <summary>
    /// Prepare, merge, commit, read back. A sector is staged in the radio and replaces the
    /// stored one only at the commit, and a fresh prepare discards a half-sent attempt, so the
    /// whole sector can be done again after a spoiled exchange. [protocol §6, §7]
    /// </summary>
    private async Task WriteSectorAsync(ISerialLink link, ReadOnlyMemory<byte> image, SectorJob job, CancellationToken ct)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                await WriteSectorOnceAsync(link, image, job, ct);
                var back = await ReadWithRetryAsync(link, AreaFlash, WireOffset + (uint)job.Start, job.End - job.Start, ct);
                for (int i = 0; i < back.Length; i++)
                    if (back[i] != image.Span[job.Start + i] && !Layout.VfoA.Contains(job.Start + i))
                        throw new Dm32uvRfProtocolException(
                            $"Sector 0x{job.Sector:X} read back differently at 0x{job.Start + i:X5}.");
                return;
            }
            catch (Dm32uvRfProtocolException) when (attempt < Retries) { await DrainAsync(link, ct); }
        }
    }

    private async Task WriteSectorOnceAsync(ISerialLink link, ReadOnlyMemory<byte> image, SectorJob job, CancellationToken ct)
    {
        _cpsUsed = true;
        link.DiscardInput();
        uint wireSector = (WireOffset + (uint)(job.Sector * Layout.SectorSize)) / Layout.SectorSize;
        var prepare = new byte[] { (byte)'X', 1, (byte)(wireSector >> 16), (byte)(wireSector >> 8), (byte)wireSector };
        await link.WriteAsync(prepare, ct);
        var reply = await ReadAckAsync(link, ReplyTimeoutMs, ct);
        if (reply is [Refused])
        {
            // A sector left staged by a spoiled attempt makes the radio refuse this prepare and
            // drop the old one, so the second ask is the real answer. [protocol §6]
            await link.WriteAsync(prepare, ct);
            reply = await ReadAckAsync(link, ReplyTimeoutMs, ct);
        }
        if (reply is [Refused])
            throw new Dm32uvRfProtocolException(
                $"The radio refused to open sector 0x{job.Sector:X} for writing. If it refuses every write, " +
                "RadioFoundry's settings area still holds the stock firmware's data: run \"Prepare Radio\" in " +
                "RadioFoundry's Codeplug Editor once, then try again. [dm32uv-rf-protocol.md §6.4]");
        ExpectAck(reply, 1, $"prepare of sector 0x{job.Sector:X}");

        for (int at = job.Start; at < job.End; at += WriteBlock)
        {
            int n = Math.Min(WriteBlock, job.End - at);
            var data = new byte[8 + n];
            data[0] = (byte)'X';
            data[1] = 2;
            BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(2), WireOffset + (uint)at);
            BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(6), (ushort)n);
            image.Span.Slice(at, n).CopyTo(data.AsSpan(8));
            await link.WriteAsync(data, ct);
            ExpectAck(await ReadAckAsync(link, ReplyTimeoutMs, ct), 2, $"data at 0x{at:X5}");
        }

        await link.WriteAsync(new byte[] { (byte)'X', 3 }, ct);
        ExpectAck(await ReadAckAsync(link, CommitTimeoutMs, ct), 3, $"commit of sector 0x{job.Sector:X}");
    }

    /// <summary>A write request is answered by its own first two bytes, or by a lone `-`.</summary>
    private static async Task<byte[]> ReadAckAsync(ISerialLink link, int timeoutMs, CancellationToken ct)
    {
        var first = new byte[1];
        if (!await TryReadExactAsync(link, first, timeoutMs, ct)) return [];
        if (first[0] == Refused) return first;
        var second = new byte[1];
        return await TryReadExactAsync(link, second, timeoutMs, ct) ? [first[0], second[0]] : first;
    }

    private static void ExpectAck(byte[] reply, byte sub, string what)
    {
        if (reply.Length == 0) throw new Dm32uvRfProtocolException($"No reply to the {what}.");
        if (reply is [Refused]) throw new Dm32uvRfProtocolException($"The radio refused the {what}.");
        if (reply is not [(byte)'X', var echoed] || echoed != sub)
            throw new Dm32uvRfProtocolException($"Unexpected reply {Convert.ToHexString(reply)} to the {what}.");
    }

    // ------------------------------------------------------------ session [protocol §6.3]

    /// <summary>`C 5`: ends the session; after a write the radio reloads its codeplug.</summary>
    private async Task CloseAsync(ISerialLink link, CancellationToken ct)
    {
        await link.WriteAsync(new byte[] { (byte)'C', 5 }, ct);
        var reply = new byte[1];
        if (!await TryReadExactAsync(link, reply, ReplyTimeoutMs, ct) || reply[0] != Refused)
            throw new Dm32uvRfProtocolException("The radio did not acknowledge the end of the write session.");
        _cpsUsed = false;
    }

    public async Task EndSessionAsync(ISerialLink link, CancellationToken ct)
    {
        // Nothing was asked of the CPS side, so there is no session to end — and a radio that
        // turned out not to be running RadioFoundry is sent nothing more.
        if (!_cpsUsed) return;
        try
        {
            await link.WriteAsync(new byte[] { (byte)'C', 5 }, ct);
            await TryReadExactAsync(link, new byte[1], ReplyTimeoutMs, ct);  // tolerate silence
        }
        catch { /* teardown is best-effort */ }
        finally { _cpsUsed = false; }
    }

    // ------------------------------------------------------------ link helpers

    private void RequireIdentified()
    {
        if (_identity is null) throw new InvalidOperationException("IdentifyAsync must run first (I2 preflight).");
    }

    /// <summary>Wait for the radio to give up on a spoiled request, then discard what is left.</summary>
    private async Task DrainAsync(ISerialLink link, CancellationToken ct)
    {
        await Task.Delay(DrainQuietMs, ct);
        var scratch = new byte[4096];
        while (await link.ReadAsync(scratch, TimeSpan.FromMilliseconds(DrainQuietMs), ct) > 0) { }
        link.DiscardInput();
    }

    private static async Task<bool> TryReadExactAsync(ISerialLink link, Memory<byte> buffer, int timeoutMs, CancellationToken ct)
    {
        int got = 0;
        var deadline = DateTime.UtcNow + TimeSpan.FromMilliseconds(timeoutMs);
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
