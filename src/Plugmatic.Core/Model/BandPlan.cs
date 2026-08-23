namespace Plugmatic.Core.Model;

/// <summary>
/// Where the modulation is not the operator's choice.
///
/// Deliberately limited to allocations where the *rules* fix the emission, not to voluntary
/// band plans. "144.200 is the SSB calling frequency" is a convention worth following and a
/// terrible thing to hard-fail on; "GMRS is FM" and "30m carries no phone" are not
/// conventions. Anything not listed here is unconstrained, which is the honest default —
/// the amateur bands mostly let you choose, and this table should never grow into a
/// gatekeeper for etiquette. [spec §6.3.8]
/// </summary>
public static class BandPlan
{
    private sealed record Rule(
        decimal LowMHz, decimal HighMHz, EmissionMode[] Allowed, string Service, string Why);

    private static readonly Rule[] Rules =
    [
        // 30m is CW and data only — no phone of any kind. It is the reason the 30m entry in
        // the calling table is a CW frequency.
        new(10.100m, 10.150m, [EmissionMode.Cw], "the 30m band",
            "30m carries no phone at all — CW and data only"),

        // The five 60m channels are USB by rule rather than by convention.
        new(5.330m, 5.406m, [EmissionMode.Usb, EmissionMode.Cw], "the 60m channels",
            "60m phone is upper sideband only"),

        // Aeronautical mobile is AM. A ham radio can only listen here, but listening in the
        // wrong mode gets you nothing.
        new(108m, 137m, [EmissionMode.Am], "the aviation band",
            "aeronautical voice is AM"),

        // MURS, marine VHF and NOAA are all FM services.
        new(151.820m, 151.940m, [EmissionMode.Fm], "MURS", "MURS is an FM service"),
        new(154.570m, 154.600m, [EmissionMode.Fm], "MURS", "MURS is an FM service"),
        new(156.000m, 162.025m, [EmissionMode.Fm], "marine VHF", "marine VHF is an FM service"),
        new(162.400m, 162.550m, [EmissionMode.Fm], "the NOAA weather band",
            "NOAA weather radio is FM"),

        // GMRS and FRS: FM (and data), never CW or sideband.
        new(462.550m, 462.7250m, [EmissionMode.Fm], "GMRS/FRS", "GMRS and FRS are FM services"),
        new(467.550m, 467.7250m, [EmissionMode.Fm], "GMRS/FRS", "GMRS and FRS are FM services"),
    ];

    /// <summary>
    /// The problem with using `mode` here, or null if there is none. Frequency and modulation
    /// are all this needs — the answer does not depend on which radio is being programmed.
    /// </summary>
    public static string? ModulationConflict(Frequency f, EmissionMode mode)
    {
        decimal mhz = f.MHz;
        foreach (var r in Rules)
        {
            if (mhz < r.LowMHz || mhz > r.HighMHz) continue;
            if (r.Allowed.Contains(mode)) return null;
            string allowed = string.Join(" or ", r.Allowed.Select(m => m.ToString().ToUpperInvariant()));
            return $"{mode.ToString().ToUpperInvariant()} is not usable on {f} MHz — " +
                   $"that is {r.Service}, and {r.Why} (use {allowed})";
        }
        return null;
    }
}
