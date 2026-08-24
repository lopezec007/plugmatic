using Plugmatic.Core.Model;

namespace Plugmatic.Radios.Thd75a.Format;

/// <summary>
/// TH-D75A tone fields. Both are **zero-based indices into ordered tables**, not values —
/// the single most expensive mistake this project has made, and this radio makes it twice.
///
/// The UV-5R stores DCS as a table index and was read as octal digits for weeks: raw 47
/// decoded as D047 while the radio displayed D263, and every test passed because encode and
/// decode shared the misreading. This radio does the same thing, and small indices lie the
/// same way — raw 6 is the 82.5 Hz tone and raw 8 is 88.5 Hz, neither of which looks like an
/// index or a value from the outside.
///
/// What settles it here is that the radio itself reports both representations. Its `ME`
/// command prints the stored index, and the same channel read back through a decoder prints
/// the tone: memory 130 stores DCS 046 and is D263, memory 131 stores 070 and is D445. Those
/// are the 47th and 71st codes, far enough up the table that no off-by-one or
/// index-versus-value confusion survives them. That is evidence about the *format*; it is
/// still not a display reading, which is what the anchors in <see cref="Thd75aCodec"/> are for.
///
/// The CTCSS table is the plain 50-tone EIA set beginning at 67.0 Hz — **no leading 62.5**,
/// unlike the AnyTone, whose extra first entry put 71 channels one tone low. Confirmed
/// against the radio's own `ME` output for every occupied memory: index 6 ↔ 82.5, 8 ↔ 88.5,
/// 12 ↔ 100.0, 13 ↔ 103.5, 15 ↔ 110.9, 18 ↔ 123.0, 20 ↔ 131.8. [format §4.4]
/// </summary>
internal static class ToneCodec
{
    /// <summary>
    /// The 50 standard CTCSS tones in tenths of a hertz, in the order the radio indexes them.
    /// Order is the whole point: sorting or deduplicating this silently reassigns every tone.
    /// </summary>
    internal static readonly int[] CtcssTenths =
    [
        670, 693, 719, 744, 770, 797, 825, 854, 885, 915, 948, 974, 1000, 1035, 1072, 1109,
        1148, 1188, 1230, 1273, 1318, 1365, 1413, 1462, 1514, 1567, 1598, 1622, 1655, 1679,
        1713, 1738, 1773, 1799, 1835, 1862, 1899, 1928, 1966, 1995, 2035, 2065, 2107, 2181,
        2257, 2291, 2336, 2418, 2503, 2541,
    ];

    /// <summary>
    /// The 104 standard DCS codes as their octal digits, in the order the radio indexes them.
    /// Same warning as above, and the stakes are higher: this is the table that programmed a
    /// D047 channel as D263 on another radio.
    /// </summary>
    internal static readonly int[] DcsCodes =
    [
         23,  25,  26,  31,  32,  36,  43,  47,  51,  53,  54,  65,  71,  72,  73,  74,
        114, 115, 116, 122, 125, 131, 132, 134, 143, 145, 152, 155, 156, 162, 165, 172,
        174, 205, 212, 223, 225, 226, 243, 244, 245, 246, 251, 252, 255, 261, 263, 265,
        266, 271, 274, 306, 311, 315, 325, 331, 332, 343, 346, 351, 356, 364, 365, 371,
        411, 412, 413, 423, 431, 432, 445, 446, 452, 454, 455, 462, 464, 465, 466, 503,
        506, 516, 523, 526, 532, 546, 565, 606, 612, 624, 627, 631, 632, 654, 662, 664,
        703, 712, 723, 731, 732, 734, 743, 754,
    ];

    /// <summary>Zero-based CTCSS index to a tone. Out-of-range yields none rather than a guess.</summary>
    public static SelectiveCall DecodeCtcss(int index) =>
        index >= 0 && index < CtcssTenths.Length
            ? SelectiveCall.Ctcss(CtcssTenths[index] / 10m)
            : SelectiveCall.None;

    /// <summary>Zero-based DCS index to a code. Polarity is always normal — see below.</summary>
    public static SelectiveCall DecodeDcs(int index) =>
        index >= 0 && index < DcsCodes.Length
            ? SelectiveCall.Dcs(Convert.ToInt32(DcsCodes[index].ToString(), 8), inverted: false)
            : SelectiveCall.None;

    /// <summary>The index for a tone, or null when this radio has no such entry.</summary>
    public static int? EncodeCtcss(SelectiveCall call)
    {
        if (call.Kind != ToneKind.Ctcss) return null;
        int i = Array.IndexOf(CtcssTenths, call.Value);
        return i >= 0 ? i : null;
    }

    /// <summary>
    /// The index for a DCS code, or null when this radio has no such entry.
    ///
    /// An inverted code returns null. The record has no polarity bit — the eight bits of
    /// <see cref="Layout.RecDcs"/> are entirely consumed by an index into a 104-entry table,
    /// and the flag byte's other bits are accounted for as tone-mode and duplex. Refusing to
    /// program D023I is the same call the UV-5R makes for the same reason: a radio that cannot
    /// represent inverted polarity should decline the channel, not quietly send D023N and let
    /// the operator find out from a repeater that will not open. [format §4.5]
    /// </summary>
    public static int? EncodeDcs(SelectiveCall call)
    {
        if (call.Kind != ToneKind.Dcs || call.Inverted) return null;
        int printed = ToneStandards.OctalDigitsOf(call.Value);
        int i = Array.IndexOf(DcsCodes, printed);
        return i >= 0 ? i : null;
    }
}
