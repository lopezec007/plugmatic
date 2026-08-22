namespace Plugmatic.Core.Model;

public sealed record BandRange(Frequency Lower, Frequency Upper)
{
    public bool Contains(Frequency f) => f.Hz >= Lower.Hz && f.Hz <= Upper.Hz;
}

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
    /// The transmit power steps this radio actually has. The UV-5R has two; the AnyTone has
    /// four. The builder maps a requested level to the highest available one **not above** it,
    /// never rounding up — rounding a 5 W ERP GMRS channel up to a radio's maximum would
    /// exceed the class limit.
    /// </summary>
    public IReadOnlyList<PowerLevel> PowerLevels { get; init; } =
        [PowerLevel.Low, PowerLevel.Medium, PowerLevel.High, PowerLevel.Turbo];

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

    /// <summary>True when the radio has no zone concept at all (`MaxZones` of 0).</summary>
    public bool HasZones => MaxZones > 0;
}
