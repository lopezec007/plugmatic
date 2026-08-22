using Plugmatic.Core.Model;

namespace Plugmatic.Core.Build;

/// <summary>One entry in the standard-frequency table.</summary>
/// <param name="Band">Band label, e.g. "20m" — used for grouping and error text.</param>
/// <param name="MHz">The frequency. For SSB entries this is the conventional dial frequency.</summary>
/// <param name="Mode">What the band plan calls for here. Radios that lack it skip the entry.</param>
/// <param name="Name">Full name, for a 16-character display.</param>
/// <param name="ShortName">Name for a narrow display; must fit 7 characters.</param>
public sealed record StandardFrequency(
    string Band, decimal MHz, EmissionMode Mode, string Name, string ShortName);

/// <summary>
/// US national calling frequencies, band by band. These are the frequencies you call on when
/// you have no repeater — which makes them worth carrying on every radio that can reach them,
/// and worth getting exactly right.
///
/// Ordered by frequency, low to high, which is the order they appear in a band plan and the
/// order the generated zone keeps.
///
/// Each radio takes the entries it can actually transmit on **in the stated mode**. On a
/// VHF/UHF FM handheld that is two channels; on an all-mode HF rig it is most of the table.
/// Mode is not negotiable: 14.285 is USB and 10.106 is CW, and generating either as FM would
/// put a wideband FM signal in a weak-signal segment. [spec §6.3.7]
/// </summary>
public static class HamCallingFrequencies
{
    /// <summary>The zone these are collected into.</summary>
    public const string ZoneName = "Ham Calling";

    public static readonly StandardFrequency[] All =
    [
        // ---- HF: SSB calling, plus the QRP CW calling frequencies -------------------
        // Below 10 MHz the convention is LSB; above it, USB.
        new("160m",  1.910m,  EmissionMode.Lsb, "160m SSB Call", "160MSSB"),
        new("80m",   3.560m,  EmissionMode.Cw,  "80m CW QRP",    "80MCW"),
        new("80m",   3.985m,  EmissionMode.Lsb, "80m SSB Call",  "80MSSB"),

        // 60m is channelised: five fixed channels, USB only, by FCC rule rather than by
        // band plan. Listed by channel number because that is how they are referred to.
        new("60m",   5.3305m, EmissionMode.Usb, "60m Ch 1",      "60MCH1"),
        new("60m",   5.3465m, EmissionMode.Usb, "60m Ch 2",      "60MCH2"),
        new("60m",   5.3570m, EmissionMode.Usb, "60m Ch 3",      "60MCH3"),
        new("60m",   5.3715m, EmissionMode.Usb, "60m Ch 4",      "60MCH4"),
        new("60m",   5.4035m, EmissionMode.Usb, "60m Ch 5",      "60MCH5"),

        new("40m",   7.030m,  EmissionMode.Cw,  "40m CW QRP",    "40MCW"),
        new("40m",   7.285m,  EmissionMode.Lsb, "40m SSB Call",  "40MSSB"),
        // 30m is CW and data only — no phone is permitted, so the CW entry is the only one.
        new("30m",  10.106m,  EmissionMode.Cw,  "30m CW QRP",    "30MCW"),
        new("20m",  14.060m,  EmissionMode.Cw,  "20m CW QRP",    "20MCW"),
        new("20m",  14.285m,  EmissionMode.Usb, "20m SSB Call",  "20MSSB"),
        new("17m",  18.096m,  EmissionMode.Cw,  "17m CW QRP",    "17MCW"),
        new("17m",  18.130m,  EmissionMode.Usb, "17m SSB Call",  "17MSSB"),
        new("15m",  21.060m,  EmissionMode.Cw,  "15m CW QRP",    "15MCW"),
        new("15m",  21.385m,  EmissionMode.Usb, "15m SSB Call",  "15MSSB"),
        new("12m",  24.906m,  EmissionMode.Cw,  "12m CW QRP",    "12MCW"),
        new("12m",  24.950m,  EmissionMode.Usb, "12m SSB Call",  "12MSSB"),
        new("10m",  28.060m,  EmissionMode.Cw,  "10m CW QRP",    "10MCW"),
        new("10m",  28.400m,  EmissionMode.Usb, "10m SSB Call",  "10MSSB"),
        new("10m",  29.600m,  EmissionMode.Fm,  "10m FM Call",   "10MFM"),

        // ---- VHF --------------------------------------------------------------------
        new("6m",   50.125m,  EmissionMode.Usb, "6m SSB Call",   "6MSSB"),
        new("6m",   52.525m,  EmissionMode.Fm,  "6m FM Call",    "6MFM"),
        new("2m",  144.200m,  EmissionMode.Usb, "2m SSB Call",   "2MSSB"),
        new("2m",  146.520m,  EmissionMode.Fm,  "2m FM Call",    "2MFM"),

        // ---- 1.25m ------------------------------------------------------------------
        new("1.25m", 222.100m, EmissionMode.Usb, "1.25m SSB Call", "125MSSB"),
        new("1.25m", 223.500m, EmissionMode.Fm,  "1.25m FM Call",  "125MFM"),

        // ---- UHF --------------------------------------------------------------------
        new("70cm",  432.100m,  EmissionMode.Usb, "70cm SSB Call", "70CMSSB"),
        new("70cm",  446.000m,  EmissionMode.Fm,  "70cm FM Call",  "70CMFM"),
        new("33cm",  903.100m,  EmissionMode.Usb, "33cm SSB Call", "33CMSSB"),
        new("33cm",  927.500m,  EmissionMode.Fm,  "33cm FM Call",  "33CMFM"),
        new("23cm", 1294.500m,  EmissionMode.Fm,  "23cm FM Call",  "23CMFM"),
        new("23cm", 1296.100m,  EmissionMode.Usb, "23cm SSB Call", "23CMSSB"),
    ];

    /// <summary>What this radio can actually be programmed for, in table order.</summary>
    public static IEnumerable<StandardFrequency> For(RadioCapabilities caps) =>
        All.Where(f => caps.CanTransmit(Frequency.FromMHz(f.MHz), f.Mode));

    /// <summary>The name to use on a display `width` characters wide.</summary>
    public static string NameFor(StandardFrequency f, int width) =>
        f.Name.Length <= width ? f.Name
        : f.ShortName.Length <= width ? f.ShortName
        : f.ShortName[..width];
}
