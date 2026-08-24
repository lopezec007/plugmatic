using Plugmatic.Core.Model;

namespace Plugmatic.Radios.Thd75a.Format;

/// <summary>
/// The TH-D75A's transmit-power encoding — which is a **per-band** setting, not a channel
/// field (see <see cref="Thd75aCodec"/> and format §4.3). The radio reports and accepts it
/// through its line-oriented `PC &lt;band&gt;` command.
///
/// **The index runs high to low**, which is the opposite of what every other radio here does
/// and the opposite of the obvious guess:
///
/// <code>
///   0 = High      (5 W)
///   1 = Medium    (2 W)
///   2 = Low       (0.5 W)
///   3 = ExtraLow  (0.05 W)
/// </code>
///
/// Worth stating plainly because assuming ascending order would have been wrong at both ends
/// simultaneously — asking for the lowest power would have transmitted at the highest. The
/// two endpoints are anchored on this unit's display: with band A showing **H** the radio
/// reported `PC 0,0`, and with band B showing **EL** it reported `PC 1,3`. Both were re-read
/// immediately before this table was written, because the operator had said the settings might
/// have moved since the earlier reading — and a mapping inferred from a stale pair of readings
/// is exactly the kind of plausible-looking fact this project keeps having to retract.
///
/// The two middle entries are **ordering, not observation**: four named steps in a known order
/// with both endpoints pinned leaves Medium and Low no room to be anywhere else. Said out loud
/// so nobody later mistakes them for readings.
/// </summary>
internal static class PowerCodec
{
    /// <summary>
    /// Wire index to level, in the radio's own order. An explicit table rather than arithmetic
    /// on the enum's ordinal: `PowerLevel` is a domain type whose numbering exists to order
    /// levels low-to-high for `NearestPower`, and casting it to a wire value is how adding a
    /// step at either end silently renumbers every channel on two other radios here.
    /// </summary>
    private static readonly (int Index, PowerLevel Level)[] Steps =
    [
        (0, PowerLevel.High),
        (1, PowerLevel.Medium),
        (2, PowerLevel.Low),
        (3, PowerLevel.ExtraLow),
    ];

    /// <summary>What the radio's `PC` index means, or null for an index it has no step for.</summary>
    public static PowerLevel? Decode(int index)
    {
        foreach (var (i, level) in Steps) if (i == index) return level;
        return null;
    }

    /// <summary>The `PC` index for a level, or null where this radio has no such step.</summary>
    public static int? Encode(PowerLevel level)
    {
        foreach (var (i, l) in Steps) if (l == level) return i;
        return null;
    }

    /// <summary>
    /// The step list as the radio's own menu names it, lowest to highest. Anchored against the
    /// menu rather than against the wattages, which come from the published specification.
    /// </summary>
    public static string MenuNames(IReadOnlyList<TxPowerStep> steps) =>
        string.Join(", ", steps.Select(s => s.Level switch
        {
            PowerLevel.ExtraLow => "EL",
            PowerLevel.Low => "L",
            PowerLevel.Medium => "M",
            PowerLevel.High => "H",
            _ => s.Level.ToString(),
        }));
}
