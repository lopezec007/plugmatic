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
    /// False on analog-only radios. The builder emits no DMR channels, contacts or group
    /// lists for them — a UV-5R has no digital mode at all, so generating them would
    /// produce a plug it cannot represent.
    /// </summary>
    public bool SupportsDigital { get; init; } = true;

    /// <summary>
    /// The transmit power steps this radio actually has, with their nominal output. Wattages
    /// are approximate manufacturer figures and are used only to choose *between* a radio's
    /// own steps — never as a claim about what it actually radiates.
    /// </summary>
    public IReadOnlyList<TxPowerStep> PowerSteps { get; init; } =
    [
        new(PowerLevel.Low, 1m), new(PowerLevel.Medium, 2.5m),
        new(PowerLevel.High, 5m), new(PowerLevel.Turbo, 7m),
    ];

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
}
