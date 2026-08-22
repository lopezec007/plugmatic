using System.Buffers.Binary;
using Plugmatic.Core.Model;

namespace Plugmatic.Radios.Uv5r.Format;

public sealed class Uv5rFormatException(string message) : Exception(message);

/// <summary>
/// Baofeng UV-5RA capabilities. Encode/Decode are **not implemented**: the memory layout
/// has not been verified against this radio, and this project does not ship a codec built
/// from unverified facts. `plugmatic build --radio uv5r` works today — it only needs the
/// limits below — and produces a plug that can be reviewed before any of it reaches a
/// radio. [uv5r-format.md]
/// </summary>
public sealed class Uv5rCodec : IRadioCodec
{
    public static readonly Uv5rCodec Instance = new();

    /// <summary>
    /// 128 memories, no zones, no DMR. Bands are the UV-5RA's published TX ranges; NOAA
    /// (162 MHz) is inside the VHF range but is generated receive-only regardless (I4), and
    /// GMRS (462/467 MHz) sits inside the UHF range.
    /// </summary>
    public RadioCapabilities Capabilities { get; } = new(
        Model: "uv5r",
        MaxChannels: 128,
        MaxZones: 0,                       // the radio has no zone concept at all
        MaxChannelsPerZone: 0,
        MaxContacts: 0,                    // analog only
        MaxGroupLists: 0,
        MaxContactsPerGroupList: 0,
        MaxScanLists: 0,
        MaxChannelsPerScanList: 0,
        MaxNameLength: 7,                  // 7-character display names
        TxBands:
        [
            new BandRange(Frequency.FromMHz(136m), Frequency.FromMHz(174m)),
            new BandRange(Frequency.FromMHz(400m), Frequency.FromMHz(520m)),
        ])
    {
        SupportsDigital = false,
    };

    // ------------------------------------------------------------------ decode

    /// <summary>
    /// Read the 128 channel records and their names. Everything else in the image — settings,
    /// VFO state, the power-on messages — is not modelled and is carried forward by
    /// <see cref="Encode"/> rather than represented here. [format §3]
    /// </summary>
    public Codeplug Decode(ReadOnlyMemory<byte> image)
    {
        if (image.Length != Layout.ImageSize)
            throw new Uv5rFormatException($"Image must be {Layout.ImageSize} bytes, got {image.Length}.");
        var span = image.Span;
        var plug = new Codeplug();

        for (int i = 0; i < Layout.MaxChannels; i++)
        {
            var rec = span.Slice(Layout.ChannelOffset(i), Layout.ChannelRecordSize);
            if (IsEmptyRecord(rec)) continue;

            var rx = DecodeBcdFrequency(rec);
            var txRaw = rec[4..8];
            bool rxOnly = txRaw.IndexOfAnyExcept((byte)0xFF) < 0;   // conservative reading [§2.3]

            var ch = new AnalogChannel
            {
                Name = ReadName(span, i),
                RxFrequency = rx,
                TxFrequency = rxOnly ? rx : DecodeBcdFrequency(txRaw),
                TxPermit = rxOnly ? TxPermit.Inhibited : TxPermit.Allowed,
                RxTone = ToneCodec.Decode(BinaryPrimitives.ReadUInt16LittleEndian(rec[0x08..])),
                TxTone = ToneCodec.Decode(BinaryPrimitives.ReadUInt16LittleEndian(rec[0x0A..])),
                Power = (rec[0x0E] & 0x01) != 0 ? PowerLevel.Low : PowerLevel.High,
                WideBandwidth = (rec[0x0F] & 0x40) != 0,
                RawRecord = rec.ToArray(),
                MemoryIndex = i,                 // the slot IS the channel number here [§2]
            };
            if (ch.Name.Length == 0) ch.Name = $"CH{i + 1}";
            plug.Channels.Add(ch);
        }
        return plug;
    }

    // ------------------------------------------------------------------ encode

    /// <summary>
    /// Rewrite the channel tables over `baseImage`, leaving every other byte alone.
    ///
    /// A base image is required: this radio's memory is mostly settings this codec does not
    /// model, and building one from nothing would blank them. [format §3]
    /// </summary>
    public byte[] Encode(Codeplug ir, ReadOnlyMemory<byte>? baseImage = null)
    {
        if (baseImage is not { } basis)
            throw new Uv5rFormatException(
                "UV-5R encoding requires a base image: most of this radio's memory is settings " +
                "the codec does not model and must carry forward. The hardware write path always " +
                "supplies the same-run pre-write read (D7). [uv5r-format.md §3]");
        if (basis.Length != Layout.ImageSize)
            throw new Uv5rFormatException($"Base image must be {Layout.ImageSize} bytes, got {basis.Length}.");
        if (ir.Channels.Count > Layout.MaxChannels)
            throw new Uv5rFormatException($"{ir.Channels.Count} channels exceed the radio's {Layout.MaxChannels}.");

        // This radio numbers channels by memory slot, with no allocation table, so a channel
        // that came from slot 45 goes back to slot 45. Channels without a slot — anything the
        // builder generated — take the lowest free ones in order.
        var bySlot = new Dictionary<int, Channel>();
        var unplaced = new List<Channel>();
        foreach (var ch in ir.Channels)
        {
            if (ch.MemoryIndex is { } slot && slot >= 0 && slot < Layout.MaxChannels && bySlot.TryAdd(slot, ch))
                continue;
            unplaced.Add(ch);
        }
        int next = 0;
        foreach (var ch in unplaced)
        {
            while (next < Layout.MaxChannels && bySlot.ContainsKey(next)) next++;
            if (next >= Layout.MaxChannels)
                throw new Uv5rFormatException($"More channels than the radio's {Layout.MaxChannels} memories.");
            bySlot[next++] = ch;
        }

        var image = basis.ToArray();
        var span = image.AsSpan();

        for (int i = 0; i < Layout.MaxChannels; i++)
        {
            var rec = span.Slice(Layout.ChannelOffset(i), Layout.ChannelRecordSize);
            var name = span.Slice(Layout.NameOffset(i), Layout.ChannelRecordSize);

            if (!bySlot.TryGetValue(i, out var channel))     // free the slot the way the radio does
            {
                rec.Fill(0xFF);
                name.Fill(0xFF);
                continue;
            }
            if (channel is not AnalogChannel ch)
                throw new Uv5rFormatException(
                    $"Channel {i + 1} '{channel.Name}' is digital; this radio is analog only.");

            EncodeChannel(rec, ch, i);
            WriteName(name, ch.Name);
        }
        return image;
    }

    private static void EncodeChannel(Span<byte> rec, AnalogChannel ch, int index)
    {
        if (ch.TxPermit == TxPermit.Inhibited)
            throw new Uv5rFormatException(
                $"Channel {index + 1} '{ch.Name}' is receive-only, and how this radio represents " +
                "that is not established — its own codeplug has no receive-only channel to learn " +
                "from. Refusing rather than guess: guessing wrong here puts a transmit-enabled " +
                "channel on a weather or FRS frequency. [uv5r-format.md §2.3]");

        // Start from erased rather than whatever the slot held: the AnyTone taught this project
        // what inheriting a previous occupant's bits costs. The two unknown bytes are then set
        // to the value every channel of this radio carries.
        rec.Fill(0x00);
        EncodeBcdFrequency(rec, ch.RxFrequency);
        EncodeBcdFrequency(rec[4..], ch.TxFrequency);
        BinaryPrimitives.WriteUInt16LittleEndian(rec[0x08..], ToneCodec.Encode(ch.RxTone));
        BinaryPrimitives.WriteUInt16LittleEndian(rec[0x0A..], ToneCodec.Encode(ch.TxTone));
        rec[0x0E] = (byte)(ch.Power == PowerLevel.Low ? 0x01 : 0x00);
        rec[0x0F] = (byte)(0x04 | (ch.WideBandwidth ? 0x40 : 0x00));   // bit 2 set on every channel
    }

    // ------------------------------------------------------------------ compare

    public ImageComparison Compare(ReadOnlyMemory<byte> aBytes, ReadOnlyMemory<byte> bBytes)
    {
        var a = aBytes.Span;
        var b = bBytes.Span;
        if (a.Length != b.Length)
            return new ImageComparison(false, [$"sizes differ: {a.Length} vs {b.Length}"]);

        var diffs = new List<string>();
        int? runStart = null;
        for (int i = 0; i <= a.Length; i++)
        {
            bool differ = i < a.Length && a[i] != b[i];
            if (differ) runStart ??= i;
            else if (runStart is { } s)
            {
                diffs.Add($"0x{Layout.AddressOf(s):X4}..0x{Layout.AddressOf(i - 1):X4} ({i - s} bytes)");
                runStart = null;
                if (diffs.Count >= 200) { diffs.Add("… truncated"); break; }
            }
        }
        return diffs.Count == 0 ? ImageComparison.Same : new ImageComparison(false, diffs);
    }

    // ------------------------------------------------------------------ helpers

    private static bool IsEmptyRecord(ReadOnlySpan<byte> rec) => rec.IndexOfAnyExcept((byte)0xFF) < 0;

    private static string ReadName(ReadOnlySpan<byte> image, int index)
    {
        var raw = image.Slice(Layout.NameOffset(index), Layout.ChannelRecordSize);
        int n = 0;
        while (n < raw.Length && raw[n] is not (0xFF or 0x00)) n++;
        return System.Text.Encoding.ASCII.GetString(raw[..n]).TrimEnd();
    }

    private static void WriteName(Span<byte> field, string name)
    {
        field.Fill(0xFF);
        var bytes = System.Text.Encoding.ASCII.GetBytes(name);
        bytes.AsSpan(0, Math.Min(bytes.Length, field.Length)).CopyTo(field);
    }

    /// <summary>4-byte BCD, least-significant byte first, unit 10 Hz. [format §2]</summary>
    internal static Frequency DecodeBcdFrequency(ReadOnlySpan<byte> rec)
    {
        ulong digits = 0;
        for (int i = 3; i >= 0; i--)
        {
            digits = digits * 10 + (ulong)(rec[i] >> 4);
            digits = digits * 10 + (ulong)(rec[i] & 0x0F);
        }
        return new Frequency(digits * 10);
    }

    internal static void EncodeBcdFrequency(Span<byte> rec, Frequency f)
    {
        ulong digits = f.Hz / 10;
        for (int i = 0; i < 4; i++)
        {
            int lo = (int)(digits % 10); digits /= 10;
            int hi = (int)(digits % 10); digits /= 10;
            rec[i] = (byte)(hi << 4 | lo);
        }
    }
}

/// <summary>
/// CTCSS/DCS for UV-5R channel records: `0x0000` is none, a CTCSS tone is tenths of a Hz,
/// and a DCS code is its octal digits read as a decimal number. Decoding is by membership in
/// the two valid sets, which are disjoint — see the format doc §2.1 for why DCS is still
/// `VERIFY`.
/// </summary>
internal static class ToneCodec
{
    /// <summary>Standard CTCSS tones, tenths of a Hz.</summary>
    private static readonly HashSet<int> CtcssTenths =
    [
        670, 693, 719, 744, 770, 797, 825, 854, 885, 915, 948, 974, 1000, 1035, 1072, 1109,
        1148, 1188, 1230, 1273, 1318, 1365, 1413, 1462, 1514, 1567, 1598, 1622, 1655, 1679,
        1713, 1738, 1773, 1799, 1835, 1862, 1899, 1928, 1966, 1995, 2035, 2065, 2107, 2181,
        2257, 2291, 2336, 2418, 2503, 2541,
    ];

    /// <summary>Standard DCS codes, written the way the radio stores them: octal digits as decimal.</summary>
    private static readonly HashSet<int> DcsCodes =
    [
        23, 25, 26, 31, 32, 36, 43, 47, 51, 53, 54, 65, 71, 72, 73, 74, 114, 115, 116, 122,
        125, 131, 132, 134, 143, 145, 152, 155, 156, 162, 165, 172, 174, 205, 212, 223, 225,
        226, 243, 244, 245, 246, 251, 252, 255, 261, 263, 265, 266, 271, 274, 306, 311, 315,
        325, 331, 332, 343, 346, 351, 356, 364, 365, 371, 411, 412, 413, 423, 431, 432, 445,
        446, 452, 454, 455, 462, 464, 465, 466, 503, 506, 516, 523, 526, 532, 546, 565, 606,
        612, 624, 627, 631, 632, 654, 662, 664, 703, 712, 723, 731, 732, 734, 743, 754,
    ];

    public static SelectiveCall Decode(ushort raw)
    {
        if (raw == 0) return SelectiveCall.None;
        if (CtcssTenths.Contains(raw)) return SelectiveCall.Ctcss(raw / 10m);
        if (DcsCodes.Contains(raw)) return SelectiveCall.Dcs(Convert.ToInt32(raw.ToString(), 8), inverted: false);
        return SelectiveCall.None;                 // unrecognised: not invented into a tone
    }

    public static ushort Encode(SelectiveCall call) => call.Kind switch
    {
        ToneKind.Ctcss when CtcssTenths.Contains(call.Value) => (ushort)call.Value,
        ToneKind.Ctcss => throw new Uv5rFormatException(
            $"CTCSS {call} is not one of the radio's standard tones."),
        ToneKind.Dcs when call.Inverted => throw new Uv5rFormatException(
            $"Inverted DCS ({call}) has no established representation on this radio. " +
            "[uv5r-format.md §2.1]"),
        ToneKind.Dcs when DcsCodes.Contains(int.Parse(Convert.ToString(call.Value, 8)))
            => (ushort)int.Parse(Convert.ToString(call.Value, 8)),
        ToneKind.Dcs => throw new Uv5rFormatException($"DCS {call} is not a standard code."),
        _ => 0,
    };
}
