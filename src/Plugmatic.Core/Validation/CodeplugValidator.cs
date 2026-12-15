using Plugmatic.Core.Model;

namespace Plugmatic.Core.Validation;

/// <summary>
/// Pre-encode validation — hard-fail with a readable report; no silent truncation. [spec §6.3.5]
/// Enforces I4 (NOAA always TxInhibited), D9 (467 interstitials capped at their rated power)
/// and structural integrity.
/// GMRS class conformance (I5) is asserted by the builder and re-checked here.
/// </summary>
public static class CodeplugValidator
{
    public const string NoaaZoneName = "NOAA WX";

    /// <summary>NOAA WX frequencies (Hz). [spec §6.3.4, LOCKED D10]</summary>
    public static readonly ulong[] NoaaFrequenciesHz =
        [162_550_000, 162_400_000, 162_475_000, 162_425_000, 162_450_000, 162_500_000, 162_525_000];

    /// <summary>467 MHz interstitials (FRS 8–14). [D9]</summary>
    public static readonly ulong[] Gmrs467InterstitialsHz =
        [467_562_500, 467_587_500, 467_612_500, 467_637_500, 467_662_500, 467_687_500, 467_712_500];

    /// <summary>462 MHz interstitials (GMRS 1–7), a 5 W ERP class. [D9]</summary>
    public static readonly ulong[] Gmrs462InterstitialsHz =
        [462_562_500, 462_587_500, 462_612_500, 462_637_500, 462_662_500, 462_687_500, 462_712_500];

    /// <summary>Power ceilings by frequency, in watts. Applies to any channel, however it got here.</summary>
    private const decimal Gmrs467Watts = 0.5m;
    private const decimal Gmrs462Watts = 5m;

    public static List<string> Validate(Codeplug plug, RadioCapabilities caps)
    {
        var errors = new List<string>();
        void Err(string e) => errors.Add(e);

        // Counts
        if (plug.Channels.Count == 0) Err("codeplug has no channels");
        if (plug.Channels.Count > caps.MaxChannels) Err($"{plug.Channels.Count} channels exceed limit {caps.MaxChannels}");
        if (plug.Zones.Count > caps.MaxZones) Err($"{plug.Zones.Count} zones exceed limit {caps.MaxZones}");
        if (plug.Contacts.Count > caps.MaxContacts) Err($"{plug.Contacts.Count} contacts exceed limit {caps.MaxContacts}");
        if (plug.RxGroupLists.Count > caps.MaxGroupLists) Err($"{plug.RxGroupLists.Count} group lists exceed limit {caps.MaxGroupLists}");
        if (plug.ScanLists.Count > caps.MaxScanLists) Err($"{plug.ScanLists.Count} scan lists exceed limit {caps.MaxScanLists}");

        // Names: unique, non-empty, within length. No silent truncation anywhere.
        void CheckNames<T>(string what, IEnumerable<T> items, Func<T, string> name, int max)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in items)
            {
                var n = name(item);
                if (string.IsNullOrWhiteSpace(n)) Err($"{what} with empty name");
                else if (n.Length > max) Err($"{what} name '{n}' exceeds {max} characters");
                else if (!n.All(c => c is >= ' ' and <= '~')) Err($"{what} name '{n}' contains non-ASCII characters");
                if (n.Length > 0 && !seen.Add(n)) Err($"duplicate {what} name '{n}'");
            }
        }
        CheckNames("channel", plug.Channels, c => c.Name, caps.MaxNameLength);
        CheckNames("zone", plug.Zones, z => z.Name, caps.MaxNameLength);
        CheckNames("contact", plug.Contacts, c => c.Name, caps.MaxNameLength);
        CheckNames("group list", plug.RxGroupLists, g => g.Name, caps.MaxListNameLength);
        CheckNames("scan list", plug.ScanLists, s => s.Name, caps.MaxListNameLength);

        // Frequencies in-band (TX only enforced for TX-allowed channels; RX-only channels may
        // listen out of band, e.g. NOAA at 162 MHz).
        foreach (var ch in plug.Channels)
        {
            if (ch.RxFrequency.Hz == 0) Err($"channel '{ch.Name}': RX frequency missing");
            if (ch.TxPermit == TxPermit.Allowed)
            {
                if (ch.TxFrequency.Hz == 0) Err($"channel '{ch.Name}': TX allowed but no TX frequency");
                else if (!caps.InBand(ch.TxFrequency))
                    Err($"channel '{ch.Name}': TX {ch.TxFrequency} MHz outside radio TX bands");
            }
        }

        // Modulation: a radio that cannot do SSB must not be handed an SSB channel. The
        // builder filters these out by construction; this catches a hand-written one.
        foreach (var a in plug.Channels.OfType<AnalogChannel>().Where(a => !caps.SupportsMode(a.Mode)))
            Err($"channel '{a.Name}': mode {a.Mode.ToString().ToUpperInvariant()} is not something " +
                $"this radio can do ({string.Join("/", caps.Modes).ToUpperInvariant()})");

        // Referential integrity
        var channelNames = plug.Channels.Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
        var contactNames = plug.Contacts.Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
        var groupListNames = plug.RxGroupLists.Select(g => g.Name).ToHashSet(StringComparer.Ordinal);
        var scanListNames = plug.ScanLists.Select(s => s.Name).ToHashSet(StringComparer.Ordinal);

        foreach (var ch in plug.Channels)
        {
            // "#N" is a dangling raw index preserved from a decoded image, not a reference.
            if (ch.ScanListName is { } sl && !scanListNames.Contains(sl) && !IsRawScanListRef(sl))
                Err($"channel '{ch.Name}': unknown scan list '{sl}'");
            if (ch is DStarChannel dv)
            {
                if (!caps.SupportsDStar)
                    Err($"channel '{ch.Name}': D-Star, and {caps.Model} has no D-Star");
                foreach (var (field, value) in
                         new[] { ("UR", dv.UrCall), ("RPT1", dv.Rpt1Call), ("RPT2", dv.Rpt2Call) })
                {
                    if (string.IsNullOrWhiteSpace(value))
                        Err($"channel '{ch.Name}': D-Star {field} callsign is empty");
                    else if (value.Length > 8)
                        Err($"channel '{ch.Name}': D-Star {field} callsign '{value}' exceeds 8 characters");
                    else if (!value.All(c => c is >= ' ' and <= '~'))
                        Err($"channel '{ch.Name}': D-Star {field} callsign '{value}' contains non-ASCII characters");
                }
                // A repeater channel needs both halves or neither. One `DIRECT` beside a real
                // repeater callsign is the shape of a half-filled record, and it fails on the
                // air rather than in the radio: the call keys the repeater and goes nowhere.
                if (dv.Rpt1Call is "DIRECT" ^ dv.Rpt2Call is "DIRECT")
                    Err($"channel '{ch.Name}': D-Star RPT1 '{dv.Rpt1Call}' and RPT2 '{dv.Rpt2Call}' — " +
                        "either both are DIRECT (simplex) or both name the repeater");
            }
            if (ch is DigitalChannel d)
            {
                if (d.TxContactName is { } tc && !contactNames.Contains(tc))
                    Err($"channel '{ch.Name}': unknown TX contact '{tc}'");
                if (d.RxGroupListName is { } gl && !groupListNames.Contains(gl))
                    Err($"channel '{ch.Name}': unknown RX group list '{gl}'");
                if (d.ColorCode is < 0 or > 15) Err($"channel '{ch.Name}': color code {d.ColorCode} out of 0-15");
            }
        }
        foreach (var z in plug.Zones)
        {
            if (z.ChannelNames.Count == 0) Err($"zone '{z.Name}' is empty");
            if (z.ChannelNames.Count > caps.MaxChannelsPerZone)
                Err($"zone '{z.Name}': {z.ChannelNames.Count} channels exceed {caps.MaxChannelsPerZone}");
            foreach (var cn in z.ChannelNames.Where(cn => !channelNames.Contains(cn)))
                Err($"zone '{z.Name}': unknown channel '{cn}'");
        }
        foreach (var g in plug.RxGroupLists)
        {
            if (g.ContactNames.Count > caps.MaxContactsPerGroupList)
                Err($"group list '{g.Name}': {g.ContactNames.Count} members exceed {caps.MaxContactsPerGroupList}");
            // "TG<id>" pseudo-names denote raw talkgroup IDs with no contact entry — legal on the wire.
            foreach (var cn in g.ContactNames.Where(cn => !contactNames.Contains(cn) && !IsRawTalkgroupRef(cn)))
                Err($"group list '{g.Name}': unknown contact '{cn}'");
        }
        foreach (var s in plug.ScanLists)
        {
            if (s.ChannelNames.Count > caps.MaxChannelsPerScanList)
                Err($"scan list '{s.Name}': {s.ChannelNames.Count} channels exceed {caps.MaxChannelsPerScanList}");
            // The current-channel member marker is not a channel reference.
            foreach (var cn in s.ChannelNames.Where(cn =>
                         cn != ScanList.CurrentChannelMarker && !channelNames.Contains(cn)))
                Err($"scan list '{s.Name}': unknown channel '{cn}'");
        }

        // Duplicate channel definitions: same RX+TX+mode+selector is a true duplicate
        // (simplex vs repeater on a shared output differ by TX frequency).
        foreach (var dupe in plug.Channels.GroupBy(DuplicateKey)
                     .Where(g => g.Count() > 1 && g.Key.RxHz != 0))
        {
            var names = string.Join("', '", dupe.Select(c => c.Name));
            Err($"duplicate channels (same RX/TX/mode/selector): '{names}'");
        }

        // I4/D9: what a channel is allowed to do is decided by its frequency, whoever
        // authored it — generated here or written by hand in a user channel file.
        foreach (var ch in plug.Channels)
            foreach (var e in FrequencyClassErrors(ch, caps)) Err(e);

        // DMR ID sanity
        foreach (var c in plug.Contacts.Where(c => c.DmrId == 0 || c.DmrId > 0xFFFFFF))
            Err($"contact '{c.Name}': DMR ID {c.DmrId} out of 24-bit range");

        // An unidentified radio must not transmit digital: DMR TX requires an operator DMR ID.
        if (plug.Settings.RadioId == 0
            && plug.Channels.OfType<DigitalChannel>().Any(c => c.TxPermit == TxPermit.Allowed))
            Err("DMR channels with TX enabled but no DMR ID set — configure it with " +
                "'plugmatic config set dmr.id <your id>' or make the channels RX-only");

        return errors;
    }

    /// <summary>
    /// What makes two channels the same channel as far as the radio is concerned: the same
    /// frequencies, the same modulation, and the same thing opening the squelch. Two entries
    /// with this key differ only in name, and the operator has no way to tell them apart.
    ///
    /// Shared with the builder, which uses it to avoid generating a standard channel the
    /// operator has already defined in their own file under a different name — 146.520 is
    /// both the 2m calling frequency and the first thing anyone puts in a channel file.
    /// </summary>
    public static (ulong RxHz, ulong TxHz, string Kind, string Selector) DuplicateKey(Channel c) =>
    (
        c.RxFrequency.Hz,
        c.TxFrequency.Hz,
        c switch
        {
            AnalogChannel a => $"analog/{a.Mode}",
            DStarChannel => "dstar",
            _ => "digital",
        },
        c switch
        {
            // Color code is part of what a DMR channel *is*: two repeaters that reuse a pair a
            // long way apart are told apart by nothing else, and a radio on the wrong
            // one keys neither. Leaving it out called them duplicates and failed the build.
            DigitalChannel d => $"{d.TxContactName}/{d.TimeSlot}/cc{d.ColorCode}",
            AnalogChannel an => an.TxTone.ToString(),
            // Two D-Star channels on one pair are the same channel only if they call the same
            // place through the same repeater — a gateway channel and a local-only one on the
            // same repeater are different things and both are worth having.
            DStarChannel dv => $"{dv.UrCall}/{dv.Rpt1Call}/{dv.Rpt2Call}",
            _ => "",
        }
    );

    /// <summary>
    /// The rules that follow from a channel's frequency alone: NOAA is receive-only (I4), and
    /// the GMRS interstitials are power-capped by their class (D9). Shared with the user
    /// channel checker so `plugmatic channels check` catches these without a build.
    /// </summary>
    public static IEnumerable<string> FrequencyClassErrors(Channel ch, RadioCapabilities caps)
    {
        if (NoaaFrequenciesHz.Contains(ch.RxFrequency.Hz) && ch.TxPermit != TxPermit.Inhibited)
            yield return $"I4 violation: NOAA channel '{ch.Name}' must be RX-only";

        // D9 (revised 2026-08-22): the 467 interstitials may transmit, but never above the
        // step closest to the 0.5 W they are rated for. The operator can enable transmit; the
        // operator cannot end up transmitting on FRS at the radio's maximum by accident.
        //
        // On a radio that keeps power per band rather than per channel there is nothing to
        // check: the channel carries no power, so asserting one here would be checking a field
        // the encoder is about to discard, and a green validator would imply a cap the format
        // cannot enforce. The honest handling is the radio's `PostWriteNote`, which tells the
        // operator the cap is theirs to keep. [thd75a-format.md §4.3]
        if (Gmrs467InterstitialsHz.Contains(ch.RxFrequency.Hz)
            && ch.TxPermit != TxPermit.Inhibited
            && caps.PowerIsPerChannel
            && ch.Power != caps.PowerNearestWatts(Gmrs467Watts))
            yield return $"D9 violation: 467-interstitial channel '{ch.Name}' transmits at " +
                         $"{ch.Power}; these are rated {Gmrs467Watts} W, so this radio's " +
                         $"closest step is {caps.PowerNearestWatts(Gmrs467Watts)}";

        // The 462 interstitials are a 5 W ERP class. The builder puts its own on Medium, well
        // under it; this catches a hand-written channel asking for Turbo on GMRS 1-7.
        if (Gmrs462InterstitialsHz.Contains(ch.RxFrequency.Hz)
            && ch.TxPermit != TxPermit.Inhibited
            && caps.PowerIsPerChannel
            && WattsOf(caps, ch.Power) > Gmrs462Watts)
            yield return $"D9 violation: 462-interstitial channel '{ch.Name}' transmits at " +
                         $"{ch.Power} (~{WattsOf(caps, ch.Power)} W); GMRS 1-7 are a " +
                         $"{Gmrs462Watts} W class";
    }

    /// <summary>The nominal wattage of a level on this radio; 0 if the radio has no such step.</summary>
    private static decimal WattsOf(RadioCapabilities caps, PowerLevel level) =>
        caps.PowerSteps.FirstOrDefault(s => s.Level == level)?.Watts ?? 0m;

    public static bool IsRawScanListRef(string name) =>
        name.StartsWith('#') && int.TryParse(name.AsSpan(1), out int n) && n is > 0 and < 64;

    public static bool IsRawTalkgroupRef(string name) =>
        name.StartsWith("TG", StringComparison.Ordinal)
        && uint.TryParse(name.AsSpan(2), out uint id) && id is > 0 and <= 0xFFFFFF;
}
