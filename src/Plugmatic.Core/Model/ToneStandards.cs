namespace Plugmatic.Core.Model;

/// <summary>
/// The standard CTCSS tones and DCS codes, as sets. These exist so a user-supplied channel
/// can be rejected at parse time — "type: ctcss, tone: 101.0" is a typo for 100.0, and
/// finding that out from a radio that will not open a repeater is a bad way to find out.
///
/// The per-radio codecs keep their own tables, because those tables are *ordered* (a radio
/// stores an index into them) and hardware-verified per model. This one is membership only.
/// </summary>
public static class ToneStandards
{
    /// <summary>
    /// CTCSS tones in tenths of Hz. The 50 EIA tones plus 62.5, which the AnyTone offers and
    /// which therefore has to be accepted here. [d878uv-format.md §3]
    /// </summary>
    public static readonly int[] CtcssTenths =
    [
        625,
        670, 693, 719, 744, 770, 797, 825, 854, 885, 915, 948, 974, 1000, 1035, 1072, 1109,
        1148, 1188, 1230, 1273, 1318, 1365, 1413, 1462, 1514, 1567, 1598, 1622, 1655, 1679,
        1713, 1738, 1773, 1799, 1835, 1862, 1899, 1928, 1966, 1995, 2035, 2065, 2107, 2181,
        2257, 2291, 2336, 2418, 2503, 2541,
    ];

    /// <summary>
    /// The 104 standard DCS codes, written the way they are spoken and printed — as octal
    /// digits. D023 is the int 23 here, not 19.
    /// </summary>
    public static readonly int[] DcsOctalCodes =
    [
         23,  25,  26,  31,  32,  36,  43,  47,  51,  53,  54,  65,  71,  72,  73,  74,
        114, 115, 116, 122, 125, 131, 132, 134, 143, 145, 152, 155, 156, 162, 165, 172,
        174, 205, 212, 223, 225, 226, 243, 244, 245, 246, 251, 252, 255, 261, 263, 265,
        266, 271, 274, 306, 311, 315, 325, 331, 332, 343, 346, 351, 356, 364, 365, 371,
        411, 412, 413, 423, 431, 432, 445, 446, 452, 454, 455, 462, 464, 465, 466, 503,
        506, 516, 523, 526, 532, 546, 565, 606, 612, 624, 627, 631, 632, 654, 662, 664,
        703, 712, 723, 731, 732, 734, 743, 754,
    ];

    public static bool IsStandardCtcss(int tenths) => Array.IndexOf(CtcssTenths, tenths) >= 0;

    /// <summary>`value` is a SelectiveCall.Value: the octal digits read as a number (D023 => 19).</summary>
    public static bool IsStandardDcs(int value) =>
        value >= 0 && Array.IndexOf(DcsOctalCodes, OctalDigitsOf(value)) >= 0;

    /// <summary>19 => 23, i.e. back to the printed form.</summary>
    public static int OctalDigitsOf(int value) => int.Parse(Convert.ToString(value, 8));

    /// <summary>The standard tone closest to `tenths`, for "did you mean" in error text.</summary>
    public static decimal NearestCtcss(int tenths)
    {
        int best = CtcssTenths[0];
        foreach (int t in CtcssTenths)
            if (Math.Abs(t - tenths) < Math.Abs(best - tenths)) best = t;
        return best / 10m;
    }

    /// <summary>The standard DCS code closest to the printed `octalDigits`, for error text.</summary>
    public static int NearestDcs(int octalDigits)
    {
        int best = DcsOctalCodes[0];
        foreach (int c in DcsOctalCodes)
            if (Math.Abs(c - octalDigits) < Math.Abs(best - octalDigits)) best = c;
        return best;
    }
}
