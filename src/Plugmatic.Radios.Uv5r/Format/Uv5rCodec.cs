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
    public int ImageSize => Layout.ImageSize;

    /// <summary>
    /// All four read off this radio's display. The DCS pair established that the tone field is
    /// a one-based index into the standard DCS table rather than the octal digits — the codec
    /// had been reading 47 as D047, and the radio says D263, which is the 47th code.
    ///
    /// The CTCSS pair covers the other half of the same field, and does two jobs. It confirms
    /// that 670 and up is tenths of a hertz, at both ends of the range at once. And because
    /// both channels showed their tone under TX with RX off, it settles which of `0x08` and
    /// `0x0A` is which: every channel of every codeplug seen so far carries its tone in `0x0A`
    /// with `0x08` zero, so the two being swapped would have been invisible to the round trip,
    /// to conformance, and to the image itself. [format §2.1]
    /// </summary>
    public IReadOnlyList<HardwareAnchor> Anchors =>
    [
        new("DCS", "47", "D263N", () => ToneCodec.Decode(47).ToString(),
            "channel 'RU-High', this unit, 2026-08-22"),
        new("DCS", "71", "D445N", () => ToneCodec.Decode(71).ToString(),
            "channel 'RU-Low', this unit, 2026-08-22"),
        new("CTCSS", "2257", "225.7", () => ToneCodec.Decode(2257).ToString(),
            "channel 44 'KD0SSP' TX tone, RX off, this unit, 2026-08-23"),
        new("CTCSS", "770", "77.0", () => ToneCodec.Decode(770).ToString(),
            "channel 100 'W9SL' TX tone, RX off, this unit, 2026-08-23"),
    ];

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
        // This radio has no group or scan lists; matches its channel name width.
        MaxListNameLength = 7,
        SupportsDigital = false,
        // Two steps, not four. Nominal figures for the UV-5RA. [format §2.2]
        PowerSteps = [new(PowerLevel.Low, 1m), new(PowerLevel.High, 4m)],
        // No polarity bit has been found in the channel record; refusing beats guessing.
        SupportsInvertedDcs = false,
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
            // This radio numbers its memories from zero on the display, so slot 44 is the
            // channel the operator sees as 44. Naming it CH45 sends them to the wrong one.
            if (ch.Name.Length == 0) ch.Name = $"CH{i}";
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
                    $"Channel {i} '{channel.Name}' is digital; this radio is analog only.");

            EncodeChannel(rec, ch, i);
            WriteName(name, ch.Name);
        }
        return image;
    }

    private static void EncodeChannel(Span<byte> rec, AnalogChannel ch, int index)
    {
        // Start from erased rather than whatever the slot held: the AnyTone taught this project
        // what inheriting a previous occupant's bits costs. The two unknown bytes are then set
        // to the value every channel of this radio carries.
        rec.Fill(0x00);
        EncodeBcdFrequency(rec, ch.RxFrequency);

        // Receive-only is an all-0xFF TX field and nothing else — verified by setting two
        // channels to duplex=off in CHIRP and diffing: 8 of the 9 bytes that moved across the
        // whole image were these two fields. [format §2.3]
        if (ch.TxPermit == TxPermit.Inhibited) rec[4..8].Fill(0xFF);
        else EncodeBcdFrequency(rec[4..], ch.TxFrequency);
        BinaryPrimitives.WriteUInt16LittleEndian(rec[0x08..], ToneCodec.Encode(ch.RxTone));
        BinaryPrimitives.WriteUInt16LittleEndian(rec[0x0A..], ToneCodec.Encode(ch.TxTone));
        // <= Low, not == Low: this radio has two steps, and anything at or below Low belongs
        // on the low one. An equality test would put a future ExtraLow channel on high power.
        rec[0x0E] = (byte)(ch.Power <= PowerLevel.Low ? 0x01 : 0x00);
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
/// CTCSS/DCS for UV-5R channel records.
///
/// The field is one u16 carrying two different things, and the ranges do not overlap:
/// `0` is no tone, **1…104 is a one-based index into the standard DCS code table**, and a
/// value of 670 or more is a CTCSS tone in tenths of a Hz. Because DCS is an index rather
/// than the code itself, there is no ambiguity to resolve — 47 means D263, the 47th code,
/// not D047.
///
/// That distinction was got wrong first time round: the codec read the field as the octal
/// digits, so it decoded 47 as D047 and would have written D047 back as 47 — which the radio
/// reads as D263. Encode and decode agreed with each other perfectly and were both wrong, the
/// same shape of failure as the AnyTone CTCSS table. Two channels of a real codeplug
/// (`RU-High` = D263 stored as 47, `RU-Low` = D445 stored as 71) settled it. [format §2.1]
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

    /// <summary>
    /// The standard DCS codes in their conventional order, written as their octal digits.
    /// The radio stores a channel's DCS as this table's one-based index. Order is what makes
    /// the mapping correct, so it must not be sorted or deduplicated.
    /// </summary>
    private static readonly int[] DcsCodes =
    [
         23,  25,  26,  31,  32,  36,  43,  47,  51,  53,  54,  65,  71,  72,  73,  74,
        114, 115, 116, 122, 125, 131, 132, 134, 143, 145, 152, 155, 156, 162, 165, 172,
        174, 205, 212, 223, 225, 226, 243, 244, 245, 246, 251, 252, 255, 261, 263, 265,
        266, 271, 274, 306, 311, 315, 325, 331, 332, 343, 346, 351, 356, 364, 365, 371,
        411, 412, 413, 423, 431, 432, 445, 446, 452, 454, 455, 462, 464, 465, 466, 503,
        506, 516, 523, 526, 532, 546, 565, 606, 612, 624, 627, 631, 632, 654, 662, 664,
        703, 712, 723, 731, 732, 734, 743, 754,
    ];

    public static SelectiveCall Decode(ushort raw)
    {
        if (raw == 0) return SelectiveCall.None;
        if (raw <= DcsCodes.Length)
            return SelectiveCall.Dcs(Convert.ToInt32(DcsCodes[raw - 1].ToString(), 8), inverted: false);
        if (CtcssTenths.Contains(raw)) return SelectiveCall.Ctcss(raw / 10m);
        return SelectiveCall.None;                 // unrecognised: not invented into a tone
    }

    public static ushort Encode(SelectiveCall call)
    {
        switch (call.Kind)
        {
            case ToneKind.Ctcss when CtcssTenths.Contains(call.Value):
                return (ushort)call.Value;
            case ToneKind.Ctcss:
                throw new Uv5rFormatException($"CTCSS {call} is not one of the radio's standard tones.");

            case ToneKind.Dcs when call.Inverted:
                throw new Uv5rFormatException(
                    $"Inverted DCS ({call}) has no established representation on this radio. " +
                    "[uv5r-format.md §2.1]");
            case ToneKind.Dcs:
            {
                int octal = int.Parse(Convert.ToString(call.Value, 8));
                int index = Array.IndexOf(DcsCodes, octal);
                if (index < 0) throw new Uv5rFormatException($"DCS {call} is not a standard code.");
                return (ushort)(index + 1);                     // one-based
            }
            default:
                return 0;
        }
    }
}
