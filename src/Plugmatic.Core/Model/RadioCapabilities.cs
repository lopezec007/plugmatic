namespace Plugmatic.Core.Model;

public sealed record BandRange(Frequency Lower, Frequency Upper)
{
    public bool Contains(Frequency f) => f.Hz >= Lower.Hz && f.Hz <= Upper.Hz;
}

/// <summary>One of a radio's transmit power steps and its nominal output in watts.</summary>
public sealed record TxPowerStep(PowerLevel Level, decimal Watts);

/// <summary>Per-radio limits consumed by the builder and validator. [spec §6.4]</summary>
public sealed record RadioCapabilities(
    string Model,
    int MaxChannels, int MaxZones, int MaxChannelsPerZone,
    int MaxContacts, int MaxGroupLists, int MaxContactsPerGroupList,
    int MaxScanLists, int MaxChannelsPerScanList,
    int MaxNameLength,
    IReadOnlyList<BandRange> TxBands)
{
    public bool InBand(Frequency f) => TxBands.Any(b => b.Contains(f));

    /// <summary>
    /// What the radio can tune to receive. Defaults to the transmit bands, which is the
    /// honest answer until a model's wider receive coverage is actually documented — every
    /// radio here receives at least where it transmits.
    /// </summary>
    public IReadOnlyList<BandRange> RxBands { get; init; } = [];

    public bool CanReceive(Frequency f) =>
        (RxBands.Count > 0 ? RxBands : TxBands).Any(b => b.Contains(f));

    /// <summary>Human-readable band list for error text: "136-174, 400-480 MHz".</summary>
    public string BandSummary(IReadOnlyList<BandRange> bands) =>
        string.Join(", ", bands.Select(b => $"{b.Lower.MHz:0.###}-{b.Upper.MHz:0.###}")) + " MHz";

    public string TxBandSummary => BandSummary(TxBands);
    public string RxBandSummary => BandSummary(RxBands.Count > 0 ? RxBands : TxBands);

    /// <summary>
    /// False where the radio's format has no representation for an inverted DCS code. The
    /// UV-5R stores DCS as a one-based table index with no polarity bit anywhere we have
    /// seen, so a channel asking for D023I cannot be programmed rather than programmed
    /// wrong. [uv5r-format.md §2.1]
    /// </summary>
    public bool SupportsInvertedDcs { get; init; } = true;

    /// <summary>
    /// False on analog-only radios. The builder emits no DMR channels, contacts or group
    /// lists for them — a UV-5R has no digital mode at all, so generating them would
    /// produce a plug it cannot represent.
    /// </summary>
    public bool SupportsDigital { get; init; } = true;

    /// <summary>
    /// The transmit power steps this radio actually has, with their nominal output.
    ///
    /// **Required, and deliberately without a default.** There used to be one — a four-step
    /// 1/2.5/5/7 W table — and it was a trap of exactly the kind this project keeps finding:
    /// a plausible set of numbers, written in the same voice as a measured one, that any new
    /// radio would inherit in silence. A two-step radio would have claimed four steps and
    /// invented wattages for all of them, and nothing in the suite could have noticed, because
    /// encode and decode would have agreed with each other the whole way. The HA1G has two
    /// steps; the DM-32UV has three; the AnyTone has four. There is no sensible default.
    ///
    /// Both the **step list** and the **wattages** have to be established per radio and
    /// recorded with their source in that radio's format doc. The step list is checkable on the
    /// radio's own display and should be anchored like any other lookup. The wattages are
    /// approximate manufacturer figures, used only to choose *between* a radio's own steps —
    /// never as a claim about what it actually radiates — but a wrong one still picks the wrong
    /// step, which is how a 0.5 W GMRS interstitial ends up transmitting at 5 W.
    /// </summary>
    public required IReadOnlyList<TxPowerStep> PowerSteps { get; init; }

    /// <summary>
    /// Display width for **group-list and scan-list** names, which is not always the channel
    /// name width. Required, and for the same reason `PowerSteps` is: this was a hardcoded
    /// `11` in the validator, applied to every radio regardless of format. It came from the
    /// first radio supported and then rejected the AnyTone's own factory group list,
    /// `Group List 1`, whose name field that radio's format doc documents as 16 characters.
    /// A per-radio limit written as a constant is a per-radio limit that is wrong for every
    /// radio but one.
    /// </summary>
    public required int MaxListNameLength { get; init; }

    public IReadOnlyList<PowerLevel> PowerLevels => [.. PowerSteps.Select(s => s.Level)];

    /// <summary>Highest supported level not above `wanted`, falling back to the lowest there is.</summary>
    public PowerLevel NearestPower(PowerLevel wanted)
    {
        PowerLevel best = PowerLevels[0];
        bool found = false;
        foreach (var level in PowerLevels)
        {
            if (level > wanted) continue;
            if (!found || level > best) { best = level; found = true; }
        }
        if (found) return best;
        foreach (var level in PowerLevels) if (level < best) best = level;
        return best;
    }

    /// <summary>
    /// The step whose nominal output is closest to `watts`. Deliberately *closest*, not
    /// lowest: a radio offering 0.5 W and 0.05 W should pick 0.5 W for a 0.5 W channel, not
    /// the smallest thing it has. On radios whose minimum is above the target it comes out as
    /// the lowest step, which is the right answer there too.
    /// </summary>
    public PowerLevel PowerNearestWatts(decimal watts)
    {
        var best = PowerSteps[0];
        foreach (var step in PowerSteps)
            if (Math.Abs(step.Watts - watts) < Math.Abs(best.Watts - watts)) best = step;
        return best.Level;
    }

    /// <summary>True when the radio has no zone concept at all (`MaxZones` of 0).</summary>
    public bool HasZones => MaxZones > 0;

    /// <summary>
    /// Modulations this radio can be programmed for. FM only by default, which is what every
    /// radio supported so far actually does — an HF or all-mode radio declares more. A
    /// standard channel whose mode is not here is not generated for this radio rather than
    /// being quietly turned into an FM channel on a weak-signal frequency.
    /// </summary>
    public IReadOnlyList<EmissionMode> Modes { get; init; } = [EmissionMode.Fm];

    public bool SupportsMode(EmissionMode mode) => Modes.Contains(mode);

    /// <summary>Can this radio be programmed to transmit here, in this mode, at all?</summary>
    public bool CanTransmit(Frequency f, EmissionMode mode) => InBand(f) && SupportsMode(mode);
}
