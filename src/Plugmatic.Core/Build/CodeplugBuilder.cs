using Plugmatic.Core.Model;
using Plugmatic.Core.Validation;

namespace Plugmatic.Core.Build;

public interface ICodeplugBuilder
{
    BuildResult Build(IReadOnlyList<Repeater> repeaters, BuildProfile profile, GmrsPolicy gmrs);
}

/// <summary>Repeaters + profile + policy -> IR. Enforces I4/I5 by construction. [spec §6.3]</summary>
public sealed class CodeplugBuilder(RadioCapabilities caps, GeneralSettings? settings = null) : ICodeplugBuilder
{
    /// <summary>GMRS main channels 15-22 (repeater outputs / simplex). [spec §6.3.3]</summary>
    private static readonly (int Num, decimal MHz)[] GmrsMain =
        [(15, 462.550m), (16, 462.575m), (17, 462.600m), (18, 462.625m),
         (19, 462.650m), (20, 462.675m), (21, 462.700m), (22, 462.725m)];

    /// <summary>GMRS 462 interstitials 1-7 (5 W ERP class => Medium power).</summary>
    private static readonly (int Num, decimal MHz)[] Gmrs462Interstitial =
        [(1, 462.5625m), (2, 462.5875m), (3, 462.6125m), (4, 462.6375m),
         (5, 462.6625m), (6, 462.6875m), (7, 462.7125m)];

    /// <summary>
    /// 467 MHz interstitials, FRS 8-14. Transmit follows the GMRS acknowledgment like every
    /// other GMRS channel, at whichever of the radio's steps is closest to the 0.5 W the
    /// channels are rated for. [D9, revised 2026-08-22]
    /// </summary>
    private static readonly (int Num, decimal MHz)[] Gmrs467Interstitial =
        [(8, 467.5625m), (9, 467.5875m), (10, 467.6125m), (11, 467.6375m),
         (12, 467.6625m), (13, 467.6875m), (14, 467.7125m)];

    /// <summary>What FRS 8-14 are rated for. Not necessarily any radio's lowest step. [D9]</summary>
    private const decimal Gmrs467Watts = 0.5m;

    private static readonly (string Name, decimal MHz)[] NoaaChannels =
        [("NOAA WX1", 162.550m), ("NOAA WX2", 162.400m), ("NOAA WX3", 162.475m),
         ("NOAA WX4", 162.425m), ("NOAA WX5", 162.450m), ("NOAA WX6", 162.500m),
         ("NOAA WX7", 162.525m)];

    public BuildResult Build(IReadOnlyList<Repeater> repeaters, BuildProfile profile, GmrsPolicy gmrs)
    {
        var notes = new List<string>();
        var plug = new Codeplug();
        var names = new HashSet<string>(StringComparer.Ordinal);
        var zones = new Dictionary<string, Zone>(StringComparer.Ordinal);
        // Which repeater produced each channel. Used when a zone has to be split: a radio
        // with small zones should still never cut one repeater's channels across two of them.
        var sourceOf = new Dictionary<string, string>(StringComparer.Ordinal);

        // Operator identity: from injected settings, else config. Without a DMR ID, ALL DMR
        // channels are forced RX-only — an unidentified radio must not transmit digital.
        plug.Settings = settings ?? LoadSettingsFromConfig();
        if (plug.Settings.RadioId != 0 && plug.Settings.Callsign.Length == 0)
            plug.Settings.Callsign = plug.Settings.RadioId.ToString();   // radio shows the ID as its name
        bool dmrTxAllowed = plug.Settings.RadioId != 0;
        if (!dmrTxAllowed)
            notes.Add("No DMR ID configured — every DMR channel is RX-only. " +
                      "Enable DMR transmit with: plugmatic config set dmr.id <your id>");

        // Contacts from profile talkgroups (in profile order: TX-contact slots stay <= 255).
        // Contacts and group lists are DMR constructs; an analog-only radio has nowhere to
        // put them and the validator rejects the plug if they exist.
        foreach (var tg in caps.SupportsDigital ? profile.Talkgroups : [])
            plug.Contacts.Add(new Contact
            {
                Name = Fit(tg.Name, caps.MaxNameLength),
                Type = tg.Private ? CallType.Private : CallType.Group,
                DmrId = tg.Id,
            });

        var groupTgs = caps.SupportsDigital
            ? profile.Talkgroups.Where(t => !t.Private).ToList()
            : [];
        if (groupTgs.Count > 0)
            plug.RxGroupLists.Add(new RxGroupList
            {
                Name = Fit("RX All", 11),
                ContactNames = groupTgs.Select(t => Fit(t.Name, caps.MaxNameLength))
                                       .Take(caps.MaxContactsPerGroupList).ToList(),
            });

        var ordered = repeaters.OrderBy(r => r.DistanceKm).ToList();

        // Channel budget. On a radio with room to spare this never bites; on a 128-channel
        // one it decides what survives. Repeaters are nearest-first, so the budget truncates
        // the far ones — but the fixed GMRS and NOAA channels are reserved up front, because
        // "the standard frequencies are in there" should not depend on how many repeaters
        // happen to be in range.
        int budget = Math.Min(caps.MaxChannels, profile.MaxChannels);
        int reserved = (profile.Gmrs ? Gmrs462Interstitial.Length + Gmrs467Interstitial.Length + GmrsMain.Length : 0)
                     + (profile.Noaa ? NoaaChannels.Length : 0);
        int repeaterBudget = Math.Max(0, budget - reserved);
        bool RepeaterRoom() => plug.Channels.Count < repeaterBudget;

        // Provider data sometimes carries corrupt offsets (e.g. +600 MHz); a repeater whose
        // input we cannot transmit on is skipped with a note — never silently.
        bool UsableInput(Repeater r)
        {
            if (caps.InBand(r.Input)) return true;
            notes.Add($"{r.Callsign} {r.Output}: input {r.Input} outside radio TX bands (bad source offset?); skipped.");
            return false;
        }

        // ---- Ham analog ----
        if (profile.AnalogHam)
            foreach (var r in ordered.Where(r => r.Service == RepeaterService.Ham && r.Mode != RepeaterMode.Dmr && UsableInput(r)))
            {
                if (!RepeaterRoom()) break;
                var ch = new AnalogChannel
                {
                    Name = AnalogName(profile, r, names, caps.MaxNameLength),
                    RxFrequency = r.Output,
                    TxFrequency = r.Input,
                    Power = caps.NearestPower(PowerLevel.High),
                    WideBandwidth = true,
                    TxTone = r.UplinkTone,
                    RxTone = RxToneFor(profile, r),
                    Admit = AdmitCriterion.ChannelFree,
                };
                plug.Channels.Add(ch);
                sourceOf[ch.Name] = r.Callsign;
                ZoneFor(zones, profile, r, digital: false).ChannelNames.Add(ch.Name);
            }

        // ---- Ham DMR: one channel per (repeater x talkgroup) ----
        if (profile.DigitalHam && caps.SupportsDigital)
            foreach (var r in ordered.Where(r => r.Service == RepeaterService.Ham && r.Mode != RepeaterMode.Fm && UsableInput(r)))
            {
                var slots = TalkgroupsFor(r, profile);
                foreach (var (tg, slot) in slots)
                {
                    if (!RepeaterRoom()) break;
                    var contactName = EnsureContact(plug, tg, caps.MaxNameLength, notes);
                    if (contactName is null) continue;
                    var ch = new DigitalChannel
                    {
                        Name = DigitalName(profile, r, contactName, names, caps.MaxNameLength),
                        RxFrequency = r.Output,
                        TxFrequency = r.Input,
                        TxPermit = dmrTxAllowed ? TxPermit.Allowed : TxPermit.Inhibited,
                        Power = caps.NearestPower(PowerLevel.High),
                        ColorCode = r.ColorCode ?? 1,
                        TimeSlot = slot == 2 ? TimeSlot.TS2 : TimeSlot.TS1,
                        TxContactName = contactName,
                        RxGroupListName = plug.RxGroupLists.FirstOrDefault()?.Name,
                    };
                    plug.Channels.Add(ch);
                    sourceOf[ch.Name] = r.Callsign;
                    ZoneFor(zones, profile, r, digital: true).ChannelNames.Add(ch.Name);
                }
            }

        // ---- GMRS (D8/D9, I5 by construction) ----
        if (profile.Gmrs)
        {
            var gmrsZone = GetZone(zones, "GMRS", caps.MaxNameLength);
            foreach (var (num, mhz) in Gmrs462Interstitial)
                AddGmrs(plug, gmrsZone, names, $"GMRS {num}", mhz, mhz,
                    gmrs.TxEnabled ? TxPermit.Allowed : TxPermit.Inhibited,
                    caps.NearestPower(PowerLevel.Medium), wide: true, caps.MaxNameLength);            // 5 W ERP class: never High
            foreach (var (num, mhz) in Gmrs467Interstitial)
                AddGmrs(plug, gmrsZone, names, $"GMRS {num}", mhz, mhz,
                    gmrs.TxEnabled ? TxPermit.Allowed : TxPermit.Inhibited,
                    caps.PowerNearestWatts(Gmrs467Watts), wide: false, caps.MaxNameLength);   // narrow 12.5 kHz
            foreach (var (num, mhz) in GmrsMain)
                AddGmrs(plug, gmrsZone, names, $"GMRS {num}", mhz, mhz,
                    gmrs.TxEnabled ? TxPermit.Allowed : TxPermit.Inhibited,
                    caps.NearestPower(PowerLevel.High), wide: true, caps.MaxNameLength);              // 50 W class -> radio max

            var gmrsRepeaters = ordered.Where(r => r.Service == RepeaterService.Gmrs).ToList();
            // Two GMRS repeaters on the same channel with the same uplink tone are the same
            // channel as far as the radio is concerned — identical RX, TX and selector. The
            // list is distance-ordered, so the first one wins and the rest are noted. Without
            // this the validator rejects the whole plug for duplicate channels, which is what
            // RepeaterBook's Colorado GMRS data (several tone-less entries on R20/R21, some
            // with blank callsigns) actually produces.
            var gmrsSeen = new HashSet<(ulong Hz, string Tone)>();
            foreach (var r in gmrsRepeaters)
            {
                var main = GmrsMain.FirstOrDefault(m => Frequency.FromMHz(m.MHz).Hz == r.Output.Hz);
                if (main.Num == 0)
                {
                    notes.Add($"GMRS repeater {r.Callsign} output {r.Output} not a GMRS main channel; skipped.");
                    continue;
                }
                if (!RepeaterRoom()) break;
                if (!gmrsSeen.Add((r.Output.Hz, r.UplinkTone.ToString())))
                {
                    notes.Add($"GMRS R{main.Num} {r.Callsign}: another repeater already uses that " +
                              "channel and tone; skipped as a duplicate.");
                    continue;
                }
                var ch = new AnalogChannel
                {
                    Name = Unique($"GMRS R{main.Num} {r.Callsign}".TrimEnd(), names, caps.MaxNameLength, r),
                    RxFrequency = r.Output,
                    TxFrequency = r.Output + 5_000_000,        // +5.000 MHz repeater input [spec §6.3.3]
                    TxPermit = gmrs.TxEnabled ? TxPermit.Allowed : TxPermit.Inhibited,
                    Power = caps.NearestPower(PowerLevel.High),
                    WideBandwidth = true,
                    TxTone = r.UplinkTone,
                    RxTone = RxToneFor(profile, r),
                    Admit = AdmitCriterion.ChannelFree,
                };
                plug.Channels.Add(ch);
                gmrsZone.ChannelNames.Add(ch.Name);
            }
            if (!gmrs.TxEnabled)
                notes.Add("GMRS channels are RX-only (enable with: plugmatic config gmrs-tx enable).");
            else
                notes.Add($"GMRS 8-14 (467 MHz, rated {Gmrs467Watts} W) transmit at this radio's " +
                          $"closest step: {caps.PowerNearestWatts(Gmrs467Watts)}.");
        }

        // ---- NOAA (D10, I4 by construction) ----
        if (profile.Noaa)
        {
            var wxZone = GetZone(zones, CodeplugValidator.NoaaZoneName, caps.MaxNameLength);
            foreach (var (name, mhz) in NoaaChannels)
            {
                // "NOAA WX3" does not fit a 7-character field, and truncating it collapses
                // all seven onto one name — drop the prefix instead of the number.
                string wx = Fit(name, caps.MaxNameLength);
                if (wx != name) wx = Fit(name.Replace("NOAA ", ""), caps.MaxNameLength);
                var ch = new AnalogChannel
                {
                    Name = wx,
                    RxFrequency = Frequency.FromMHz(mhz),
                    TxFrequency = Frequency.FromMHz(mhz),
                    TxPermit = TxPermit.Inhibited,             // I4: no acknowledgment path exists
                    Power = caps.NearestPower(PowerLevel.Low),
                    WideBandwidth = true,                      // NOAA deviation is wide-FM (user-verified on air)
                };
                names.Add(ch.Name);
                plug.Channels.Add(ch);
                wxZone.ChannelNames.Add(ch.Name);
            }
        }

        // ---- assemble zones (split by repeater where the radio's limit forces it) ----
        // A radio with no zone concept keeps its channel list and nothing else; the zone
        // names were still useful above for grouping and ordering.
        foreach (var zone in caps.HasZones
                     ? zones.Values.Where(z => z.ChannelNames.Count > 0)
                     : [])
        {
            if (zone.ChannelNames.Count <= caps.MaxChannelsPerZone)
            {
                plug.Zones.Add(zone);
                continue;
            }
            foreach (var part in SplitByRepeater(zone, sourceOf, caps.MaxChannelsPerZone, caps.MaxNameLength, notes))
                plug.Zones.Add(part);
        }

        // ---- zone order: GMRS, places A-Z, NOAA last; channels A-Z within each ----
        int Rank(Zone z) =>
            z.Name.StartsWith("GMRS", StringComparison.Ordinal) ? 0
            : z.Name.StartsWith(CodeplugValidator.NoaaZoneName, StringComparison.Ordinal) ? 2
            : 1;
        plug.Zones.Sort((a, b) =>
        {
            int byRank = Rank(a).CompareTo(Rank(b));
            return byRank != 0 ? byRank
                 : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
        });
        // GMRS and NOAA keep their channels in service order (GMRS 1..22, WX1..WX7), which is
        // the order anyone reads them in; everywhere else alphabetical is what makes a mixed
        // analog/DMR zone navigable.
        foreach (var zone in plug.Zones.Where(z => Rank(z) == 1))
            zone.ChannelNames.Sort((a, b) => string.Compare(a, b, StringComparison.OrdinalIgnoreCase));

        BuildScanLists(plug, notes);

        if (plug.Channels.Count > profile.MaxChannels)
            notes.Add($"NOTE: {plug.Channels.Count} channels exceed profile maxChannels {profile.MaxChannels}; " +
                      "reduce radius or talkgroup fan-out (channels are distance-sorted, nothing was cut silently).");

        return new BuildResult(plug, notes);
    }

    /// <summary>
    /// One scan list per zone, mirroring the factory CPS convention: the current-channel
    /// marker first, then the zone's channels. The channel record's scan-list field is a
    /// 4-bit 1-based index, so only the first 15 lists are referencable — zones beyond
    /// that get no list (noted, not silent).
    /// </summary>
    private void BuildScanLists(Codeplug plug, List<string> notes)
    {
        int maxReferencable = caps.MaxScanLists;
        var listNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var zone in plug.Zones)
        {
            if (plug.ScanLists.Count >= maxReferencable)
            {
                notes.Add($"Zone '{zone.Name}' has no scan list (channel records can only reference {maxReferencable}).");
                continue;
            }
            var name = UniqueListName(zone.Name, listNames);
            var sl = new ScanList { Name = name };
            sl.ChannelNames.Add(ScanList.CurrentChannelMarker);
            foreach (var ch in zone.ChannelNames.Take(caps.MaxChannelsPerScanList - 1))
                sl.ChannelNames.Add(ch);
            if (zone.ChannelNames.Count > caps.MaxChannelsPerScanList - 1)
                notes.Add($"Scan list '{name}' covers the first {caps.MaxChannelsPerScanList - 1} of " +
                          $"{zone.ChannelNames.Count} channels in zone '{zone.Name}'.");
            plug.ScanLists.Add(sl);
            foreach (var chName in zone.ChannelNames)
                if (plug.FindChannel(chName) is { ScanListName: null } ch)
                    ch.ScanListName = name;
        }
    }

    private static string UniqueListName(string zoneName, HashSet<string> taken)
    {
        // Keep a " DMR" suffix visible when the 11-char budget would truncate it away
        // (zones "Fort Collins" / "Fort Collins DMR" must not collapse to the same list name).
        var name = zoneName.Length > 11 && zoneName.EndsWith(" DMR", StringComparison.Ordinal)
            ? Fit(zoneName[..^4], 7) + " DMR"
            : Fit(zoneName, 11);
        if (taken.Add(name)) return name;
        for (int i = 2; ; i++)
        {
            var candidate = Fit(zoneName, 11 - (i.ToString().Length + 1)) + "~" + i;
            if (taken.Add(candidate)) return candidate;
        }
    }

    // ---------------------------------------------------------------- helpers

    private static GeneralSettings LoadSettingsFromConfig()
    {
        var cfg = ConfigStore.Load();
        var s = new GeneralSettings { Callsign = cfg.GetValueOrDefault("dmr.callsign") ?? "" };
        if (uint.TryParse(cfg.GetValueOrDefault("dmr.id"), out var dmrId)) s.RadioId = dmrId;
        return s;
    }

    private static List<(uint Tg, int Slot)> TalkgroupsFor(Repeater r, BuildProfile profile)
    {
        // Static talkgroups first (authoritative slots), then group profile talkgroups, with
        // the fan-out cap applied to those; private profile talkgroups (Parrot) are appended
        // AFTER the cap so every repeater keeps its TX/RX self-test channel (user requirement).
        var result = new List<(uint, int)>();
        foreach (var (tg, slot) in r.StaticTalkgroups)
            result.Add((tg, slot));
        foreach (var tg in profile.Talkgroups.Where(t => !t.Private))
            if (!result.Any(x => x.Item1 == tg.Id))
                result.Add((tg.Id, tg.Slot));
        var capped = result.Take(profile.MaxTalkgroupsPerRepeater).ToList();
        foreach (var tg in profile.Talkgroups.Where(t => t.Private))
            if (!capped.Any(x => x.Item1 == tg.Id))
                capped.Add((tg.Id, tg.Slot));
        return capped;
    }

    private static string? EnsureContact(Codeplug plug, uint tgId, int nameWidth, List<string> notes)
    {
        var existing = plug.Contacts.FirstOrDefault(c => c.DmrId == tgId);
        if (existing is not null) return existing.Name;
        var name = Fit($"TG{tgId}", nameWidth);
        if (plug.Contacts.Count >= 250)
        {
            notes.Add($"Contact table budget reached; talkgroup {tgId} skipped.");
            return null;
        }
        if (plug.Contacts.Any(c => c.Name == name)) return name;
        plug.Contacts.Add(new Contact { Name = name, Type = CallType.Group, DmrId = tgId });
        return name;
    }

    /// <summary>
    /// Split an over-large zone into parts that each fit the radio's limit.
    ///
    /// Parts are packed out of whole repeaters, so a repeater's channels are never cut
    /// across two zones — on a radio with 64-channel zones, "Denver 1"/"Denver 2" otherwise
    /// lands half of a repeater's talkgroups in each. Each part is named for the repeater it
    /// starts at, so the split is something you can navigate rather than an arbitrary count.
    /// A single repeater larger than the whole limit falls back to chunking, which cannot
    /// happen with the profile's talkgroup cap but is not worth crashing over.
    /// </summary>
    private static List<Zone> SplitByRepeater(
        Zone zone, Dictionary<string, string> sourceOf, int limit, int nameWidth, List<string> notes)
    {
        // Group channels by their repeater, keeping the zone's existing (alphabetical) order.
        var groups = new List<List<string>>();
        foreach (var name in zone.ChannelNames)
        {
            string source = sourceOf.GetValueOrDefault(name, name);
            if (groups.Count > 0 && sourceOf.GetValueOrDefault(groups[^1][0], groups[^1][0]) == source)
                groups[^1].Add(name);
            else
                groups.Add([name]);
        }

        // Pack whole repeater groups, remembering which repeater each part starts at; the
        // names are assigned afterwards so every part of a place shares one prefix.
        var parts = new List<(string Call, List<string> Channels)>();
        var current = new List<string>();
        void Flush()
        {
            if (current.Count == 0) return;
            parts.Add((sourceOf.GetValueOrDefault(current[0], ""), current));
            current = [];
        }

        foreach (var group in groups)
        {
            if (group.Count > limit)
            {
                Flush();
                foreach (var chunk in group.Chunk(limit)) parts.Add(("", [.. chunk]));
                continue;
            }
            if (current.Count + group.Count > limit) Flush();
            current.AddRange(group);
        }
        Flush();

        // Trim the place to the same width for every part — sized by the longest callsign —
        // so they share a prefix and stay together in an alphabetical zone list. Trimming per
        // part instead gives "Fort Colli W0QEY" next to "Fort Coll KB0VGD".
        int longest = parts.Max(p => p.Call.Length);
        string place = longest == 0 ? zone.Name : Fit(zone.Name, Math.Max(1, nameWidth - longest - 1));
        var named = parts
            .Select((p, i) => new Zone
            {
                Name = Fit(p.Call.Length == 0 ? $"{zone.Name} {i + 1}" : $"{place} {p.Call}", nameWidth),
                ChannelNames = p.Channels,
            })
            .ToList();

        notes.Add($"Zone '{zone.Name}' holds {zone.ChannelNames.Count} channels but this radio allows " +
                  $"{limit}; split by repeater into {named.Count}: {string.Join(", ", named.Select(p => p.Name))}.");
        return named;
    }

    /// <summary>
    /// RX tone squelch for one repeater. `downlink` uses the published downlink tone and
    /// falls back to carrier squelch where the source has none — never the uplink tone,
    /// which is a different tone on 35 of the 182 Colorado repeaters that publish both, and
    /// guessing it wrong makes the channel deaf. [profile §6.3.2]
    /// </summary>
    private static SelectiveCall RxToneFor(BuildProfile profile, Repeater r) =>
        profile.RxTone == RxTonePolicy.Downlink ? r.DownlinkTone : SelectiveCall.None;

    private Zone ZoneFor(Dictionary<string, Zone> zones, BuildProfile profile, Repeater r, bool digital)
    {
        var key = profile.ZoneStrategy switch
        {
            "by-repeater" => Fit(r.Callsign, caps.MaxNameLength),
            "by-network" => digital ? "DMR" : "Analog",
            // One zone per place, holding both its analog and its DMR channels. Splitting
            // them produced two entries per town in the zone selector — "Estes Park" and
            // "Estes Park DMR" — with the pair separated by the whole alphabet.
            _ => Fit(TitleCase(r.City ?? r.Callsign), caps.MaxNameLength),
        };
        return GetZone(zones, key, caps.MaxNameLength);
    }

    private static Zone GetZone(Dictionary<string, Zone> zones, string name, int nameWidth)
    {
        if (!zones.TryGetValue(name, out var zone))
            zones[name] = zone = new Zone { Name = Fit(name, nameWidth) };
        return zone;
    }

    private static void AddGmrs(Codeplug plug, Zone zone, HashSet<string> names, string name,
        decimal rxMHz, decimal txMHz, TxPermit permit, PowerLevel power, bool wide, int nameWidth)
    {
        name = Fit(name, nameWidth);
        var ch = new AnalogChannel
        {
            Name = name,
            RxFrequency = Frequency.FromMHz(rxMHz),
            TxFrequency = Frequency.FromMHz(txMHz),
            TxPermit = permit,
            Power = power,
            WideBandwidth = wide,
        };
        names.Add(name);
        plug.Channels.Add(ch);
        zone.ChannelNames.Add(ch.Name);
    }

    /// <summary>kHz fragment of the output frequency, e.g. 448.775 MHz -> "775".</summary>
    private static string KhzFrag(Repeater r) => (r.Output.Hz % 1_000_000 / 1000).ToString("D3");

    private static string AnalogName(BuildProfile profile, Repeater r, HashSet<string> taken, int nameWidth)
    {
        switch (profile.NameStyle)
        {
            case ChannelNameStyle.Frequency:
                var khz = (r.Output.Hz / 1000 % 1000000).ToString("D6").TrimStart('0');
                var name = profile.NamingTemplate
                    .Replace("{call}", r.Callsign)
                    .Replace("{city}", TitleCase(r.City ?? ""))
                    .Replace("{mhz}", r.Output.MHz.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture))
                    .Replace("{khz}", khz)
                    .Trim();
                return Unique(name, taken, nameWidth, r);
            default:   // Callsign: bare callsign; collisions disambiguated by kHz fragment
                return Unique(r.Callsign, taken, nameWidth, r);
        }
    }

    private static string DigitalName(BuildProfile profile, Repeater r, string contactName, HashSet<string> taken, int nameWidth)
    {
        // "TG" is dropped from raw-talkgroup pseudo-names to save screen space.
        var tg = contactName.StartsWith("TG", StringComparison.Ordinal)
                 && contactName.Length > 2 && char.IsDigit(contactName[2])
            ? contactName[2..] : contactName;
        return profile.NameStyle switch
        {
            ChannelNameStyle.Frequency => Unique($"{KhzFrag(r)} {contactName}", taken, nameWidth, r),
            _ => Unique($"{r.Callsign} {tg}", taken, nameWidth, r),   // Callsign (default)
        };
    }

    /// <summary>Reserve a unique name within the radio's field width: as-is, then with the
    /// kHz fragment, then ~n.</summary>
    private static string Unique(string name, HashSet<string> taken, int nameWidth, Repeater? r = null)
    {
        name = Fit(name, nameWidth);
        if (taken.Add(name)) return name;
        if (r is not null)
        {
            var frag = KhzFrag(r);
            var withFrag = Fit(name, Math.Max(1, nameWidth - frag.Length - 1)) + " " + frag;
            if (taken.Add(withFrag)) return Fit(withFrag, nameWidth);
        }
        for (int i = 2; ; i++)
        {
            var candidate = Fit(name, Math.Max(1, nameWidth - (i.ToString().Length + 1))) + "~" + i;
            if (taken.Add(candidate)) return candidate;
        }
    }

    private static string Fit(string s, int max) => s.Length <= max ? s : s[..max].TrimEnd();

    private static string TitleCase(string s) =>
        System.Globalization.CultureInfo.InvariantCulture.TextInfo.ToTitleCase(s.ToLowerInvariant());
}
