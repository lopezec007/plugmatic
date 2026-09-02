namespace Plugmatic.Core.Model;

/// <summary>
/// One amateur band, and the repeater splits its band plan actually uses.
///
/// The splits are here for one narrow job: deciding whether a provider's offset field was
/// written in kHz when it claims to be MHz. They are conventions from the ARRL band plan, not
/// rules — plenty of real repeaters use something else — so nothing may *require* an offset to
/// be on this list. A band with no entry simply gets no reinterpretation, which is the safe
/// direction: the source is believed or the repeater is skipped, never guessed at.
/// </summary>
/// <param name="StandardSplitsMHz">Magnitudes only; the sign varies by sub-band.</param>
public sealed record AmateurBand(
    string Name, Frequency Lower, Frequency Upper, IReadOnlyList<decimal> StandardSplitsMHz)
{
    public bool Contains(Frequency f) => f.Hz >= Lower.Hz && f.Hz <= Upper.Hz;
}

/// <summary>
/// The US amateur bands a repeater can live in, used to ask one question the providers cannot
/// answer for themselves: **is this output/input pair physically coherent?**
///
/// A repeater transmits and listens in the same band — that is what a repeater pair is. So an
/// output in an amateur band with an input outside it is not a repeater, it is bad data, and
/// saying so beats programming a channel that transmits 600 MHz away from where anything is
/// listening. Frequencies outside these bands (GMRS, MURS, marine) get no such rule and are
/// taken at face value.
/// </summary>
public static class AmateurBands
{
    public static readonly IReadOnlyList<AmateurBand> All =
    [
        new("10 m",   Frequency.FromMHz(28m),   Frequency.FromMHz(29.7m),  [0.1m]),
        new("6 m",    Frequency.FromMHz(50m),   Frequency.FromMHz(54m),    [0.5m, 1m]),
        new("2 m",    Frequency.FromMHz(144m),  Frequency.FromMHz(148m),   [0.6m]),
        new("1.25 m", Frequency.FromMHz(219m),  Frequency.FromMHz(225m),   [1.6m]),
        new("70 cm",  Frequency.FromMHz(420m),  Frequency.FromMHz(450m),   [5m]),
        new("33 cm",  Frequency.FromMHz(902m),  Frequency.FromMHz(928m),   [25m]),
        new("23 cm",  Frequency.FromMHz(1240m), Frequency.FromMHz(1300m),  [12m, 20m]),
    ];

    public static AmateurBand? Find(Frequency f) => All.FirstOrDefault(b => b.Contains(f));
}

/// <summary>
/// Turning a provider's offset field into a repeater input, and saying so when that cannot be
/// done honestly.
///
/// RadioID's `offset` is free text typed by the repeater's owner. It is nominally MHz and one
/// Colorado row in every twenty is not: `+600` means 600 kHz, `-25.000` on a 2 m machine means
/// nothing at all, `+5.000` on a 445 MHz output has the sign backwards. Read literally, the
/// first of those programs a transmit frequency 600 MHz up — the bug this class exists to fix.
///
/// Two rules, and the second is deliberately grudging:
///
///   1. Believe the source when the result is a coherent pair — same band as the output, or
///      any pair at all outside the amateur bands, where there is no rule to apply.
///   2. Reinterpret as kHz **only** when the literal reading is impossible, the number is too
///      large to be MHz (100 MHz splits do not exist), and the kHz reading lands on that
///      band's standard split. `+600` on 2 m passes all three. `-5.000` on 2 m fails the
///      second, and its kHz reading — a 5 kHz split — would have been nonsense dressed as a
///      frequency.
///
/// Anything else is reported as a problem rather than repaired. The alternative is inventing
/// an offset from the band plan, which would be a plausible number with nothing behind it, on
/// the one field in this record that decides where the radio transmits.
/// </summary>
public static class RepeaterOffset
{
    /// <param name="Input">Best available reading. Meaningless when <paramref name="Problem"/> is set.</param>
    /// <param name="Note">Set when the source's own value had to be interpreted to be used.</param>
    /// <param name="Problem">Set when no honest reading exists; the caller must not transmit on Input.</param>
    public sealed record Resolution(Frequency Input, string? Note = null, string? Problem = null);

    /// <summary>Below this a number is a plausible MHz split; at or above it, it is kHz or junk.</summary>
    private const decimal KilohertzThresholdMHz = 100m;

    public static Resolution Resolve(Frequency output, string? offsetText)
    {
        var text = offsetText?.Trim();
        if (string.IsNullOrEmpty(text)
            || !decimal.TryParse(text, System.Globalization.NumberStyles.Float,
                                 System.Globalization.CultureInfo.InvariantCulture, out var mhz))
            return new(output, Problem: $"the source gives no usable offset{(text is null or "" ? "" : $" ('{text}')")}");

        if (mhz == 0)
            return new(output, Problem:
                $"the source's offset is '{text}', which leaves the input on the output frequency");

        var band = AmateurBands.Find(output);
        if (Apply(output, mhz) is { } literal)
        {
            // Outside the amateur bands there is no pairing rule worth enforcing — GMRS, MURS
            // and the marine channels are what they are — so the source is taken at its word.
            if (band is null || band.Contains(literal)) return new(literal);

            // The literal reading is impossible. It is worth a second look only if the number
            // is far too big to be a split in MHz.
            if (Math.Abs(mhz) >= KilohertzThresholdMHz
                && band.StandardSplitsMHz.Contains(Math.Abs(mhz) / 1000m)
                && Apply(output, mhz / 1000m) is { } kilohertz
                && band.Contains(kilohertz))
                return new(kilohertz, Note:
                    $"the source's offset '{text}' is kHz, not MHz; read as {mhz / 1000m:+0.000;-0.000} MHz");

            return new(literal, Problem:
                $"the source's offset '{text}' puts the input at {literal} MHz, outside the " +
                $"{band.Name} band its output is in");
        }

        return new(output, Problem: $"the source's offset '{text}' does not give a valid frequency");
    }

    /// <summary>
    /// The pair a source states outright, checked by the same rule. RepeaterBook gives an
    /// input frequency rather than an offset, and has been clean everywhere we have looked —
    /// but a source that is right today is not a source that is right, and the failure this
    /// catches is a channel transmitting somewhere nothing is listening.
    /// </summary>
    public static string? ProblemWithPair(Frequency output, Frequency input)
    {
        if (input.Hz == output.Hz)
            return "the source lists no separate input frequency, so this is not a repeater pair";
        var band = AmateurBands.Find(output);
        if (band is not null && !band.Contains(input))
            return $"the source's input {input} MHz is outside the {band.Name} band its output is in";
        return null;
    }

    private static Frequency? Apply(Frequency output, decimal offsetMHz)
    {
        long hz = (long)output.Hz + (long)decimal.Round(offsetMHz * 1_000_000m);
        return hz > 0 ? new Frequency((ulong)hz) : null;
    }
}
