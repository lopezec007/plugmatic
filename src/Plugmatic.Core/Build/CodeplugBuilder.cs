using Plugmatic.Core.Model;
using Plugmatic.Core.Validation;

namespace Plugmatic.Core.Build;

public interface ICodeplugBuilder
{
    BuildResult Build(IReadOnlyList<Repeater> repeaters, BuildProfile profile, GmrsPolicy gmrs,
                      UserChannelSet? userChannels = null);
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

    public BuildResult Build(IReadOnlyList<Repeater> repeaters, BuildProfile profile, GmrsPolicy gmrs,
                            UserChannelSet? userChannels = null)
    {
        var notes = new List<string>();
        var warnings = new List<string>();
        var plug = new Codeplug();
        var names = new HashSet<string>(StringComparer.Ordinal);
        // Case-insensitive so a user channel asking for zone "gmrs" merges into the built-in
        // "GMRS" rather than sitting in a near-identical second zone next to it.
        var zones = new Dictionary<string, Zone>(StringComparer.OrdinalIgnoreCase);
        // Names of channels that came from the operator's own file, not from a provider.
        var userNames = new HashSet<string>(StringComparer.Ordinal);
        // ...and what those channels *are*, so a standard channel the operator has already
        // defined under their own name is not generated a second time beside it. 146.520 is
        // both the 2m calling frequency and the first thing anyone puts in a channel file.
        var userSignatures = new HashSet<(ulong, ulong, string, string)>();
        // Frequency alone, for the near-miss: same frequency, different tone. Those are
        // genuinely two channels and both are kept — but it is worth saying out loud.
        var userFrequencies = new Dictionary<(ulong, ulong), string>();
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
        // Names that are distinct in the profile can still collide once cut to this radio's
        // width — "North Colorado" and "North Colorado HD" are the same eleven characters.
        // That is the radio's shape rather than a mistake in the file (a profile with two
        // talkgroups genuinely sharing a name is refused before the build starts), so the
        // second one is disambiguated the way zones and channels already are, and said out
        // loud: a contact is what the operator reads off the display.
        var contactNames = new HashSet<string>(StringComparer.Ordinal);
        var contactFor = new Dictionary<uint, string>();
        foreach (var tg in caps.SupportsDigital ? profile.Talkgroups : [])
        {
            var name = Unique(tg.Name, contactNames, caps.MaxNameLength);
            if (name != Fit(tg.Name, caps.MaxNameLength))
                notes.Add($"Talkgroup '{tg.Name}' ({tg.Id}) is named '{name}' here: " +
                          $"{caps.Model} shows {caps.MaxNameLength} characters, and the name it " +
                          "would otherwise have is already taken by another talkgroup.");
            contactFor[tg.Id] = name;
            plug.Contacts.Add(new Contact
            {
                Name = name,
                Type = tg.Private ? CallType.Private : CallType.Group,
                DmrId = tg.Id,
            });
        }

        var groupTgs = caps.SupportsDigital
            ? profile.Talkgroups.Where(t => !t.Private).ToList()
            : [];
        if (groupTgs.Count > 0)
            plug.RxGroupLists.Add(new RxGroupList
            {
                Name = Fit("RX All", 11),
                // The names the contacts actually got, not a second fitting of the profile's:
                // a group list that points at 'North Colo~2' by its untruncated name points at
                // nothing.
                ContactNames = groupTgs.Select(t => contactFor[t.Id])
                                       .Take(caps.MaxContactsPerGroupList).ToList(),
            });

        // ---- the operator's own channels ----
        // Added before anything generated: their names are reserved first (so a generated
        // channel is the one that gets disambiguated, never the operator's), they are placed
        // at the low memory slots where a zone-less radio can actually reach them, and their
        // zones exist before the repeater pass so a city zone merges instead of duplicating.
        var mine = userChannels?.Buildable(caps) ?? [];
        foreach (var uc in mine)
        {
            string? contactName = null;
            if (uc.IsDigital)
            {
                if (!caps.SupportsDigital)
                {
                    notes.Add($"User channel '{uc.Name}' is DMR and {caps.Model} is analog-only; skipped.");
                    continue;
                }
                contactName = EnsureUserContact(plug, uc, caps.MaxNameLength, notes);
            }
            if (caps.HasBuiltInWeatherChannels
                && CodeplugValidator.NoaaFrequenciesHz.Contains(uc.Rx.Hz))
            {
                notes.Add($"User channel '{uc.Name}' is a NOAA weather frequency and " +
                          $"{caps.Model} has its own permanent, receive-only weather group; " +
                          "skipped in favour of that. This radio cannot mark a memory " +
                          "receive-only, so a weather memory here would be transmittable.");
                continue;
            }
            var ch = UserChannelSet.Materialise(uc, caps, contactName);
            if (ch is DigitalChannel dch && dch.RxGroupListName is null)
                dch.RxGroupListName = plug.RxGroupLists.FirstOrDefault()?.Name;
            if (!names.Add(ch.Name))
            {
                notes.Add($"User channel '{ch.Name}' duplicates an earlier one on this radio; skipped.");
                continue;
            }
            userNames.Add(ch.Name);
            userSignatures.Add(CodeplugValidator.DuplicateKey(ch));
            userFrequencies.TryAdd((ch.RxFrequency.Hz, ch.TxFrequency.Hz), ch.Name);
            plug.Channels.Add(ch);
            if (uc.Zone is { } zoneName)
                GetZone(zones, zoneName, caps.MaxNameLength).ChannelNames.Add(ch.Name);
        }
        if (userNames.Count > 0)
            notes.Add($"{userNames.Count} channel(s) from your own channel file, placed first " +
                      $"(memory 1-{userNames.Count}).");

        var ordered = repeaters.OrderBy(r => r.DistanceKm).ToList();

        // Channel budget. On a radio with room to spare this never bites; on a 128-channel
        // one it decides what survives. Repeaters are nearest-first, so the budget truncates
        // the far ones — but the fixed GMRS and NOAA channels are reserved up front, because
        // "the standard frequencies are in there" should not depend on how many repeaters
        // happen to be in range.
        // The operator's own channels are already in the list and are never what gets cut,
        // so the budget below is a ceiling on the running total rather than on repeaters alone.
        int budget = Math.Min(caps.MaxChannels, profile.MaxChannels);
        int fixedChannels = (profile.Gmrs ? Gmrs462Interstitial.Length + Gmrs467Interstitial.Length + GmrsMain.Length : 0)
                          + (profile.Noaa ? NoaaChannels.Length : 0)
                          + (profile.HamCalling ? HamCallingFrequencies.For(caps).Count() : 0);
        int repeaterBudget = Math.Max(0, budget - fixedChannels);
        bool RepeaterRoom() => plug.Channels.Count < repeaterBudget;

        // A repeater this radio cannot key is skipped with a note — never silently. Which
        // note matters: the two reasons look identical in the output and are nothing alike.
        //
        //   * The source's input is unusable. That is a data problem, and the operator can
        //     only work around it (by hand, in their own channel file) once they know.
        //   * The pair is perfectly good and this radio has no transmitter in that band — a
        //     33 cm machine on a dual-band handheld. Nothing is wrong and nothing can be
        //     fixed; saying "bad source offset?" here sends the operator hunting a bug that
        //     does not exist, which is what the old single note did.
        //
        // A repeater carrying FM and DMR passes through here once per mode, so each is said
        // once — the notes are for the operator, not a tally of the loops.
        var inputNoted = new HashSet<Repeater>();
        bool UsableInput(Repeater r)
        {
            if (r.InputProblem is { } problem)
            {
                if (inputNoted.Add(r))
                    notes.Add($"{r.Callsign} {r.Output}: {problem}; skipped. Nothing is programmed " +
                              "for it, because the transmit frequency would be a guess.");
                return false;
            }
            if (!caps.InBand(r.Input))
            {
                if (inputNoted.Add(r))
                    notes.Add($"{r.Callsign} {r.Output}: its input {r.Input} is a valid pair, but " +
                              $"outside this radio's transmit bands ({caps.TxBandSummary}); skipped. " +
                              "The source is fine — the radio has no transmitter in that band.");
                return false;
            }
            // A correction to a transmit frequency is never applied quietly, even a
            // well-founded one: the operator is the one who will key it.
            if (r.InputNote is { } note && inputNoted.Add(r))
                notes.Add($"{r.Callsign} {r.Output}: {note}, giving an input of {r.Input}. " +
                          "Check it against the repeater's own listing before you transmit.");
            return true;
        }

        // Co-channel repeaters. A wide radius reaches the second user of a frequency pair, and
        // where it also has the same tone — or, on DMR, the same color code, slot and
        // talkgroup — the radio could not tell a channel for it from the one already made.
        // The validator rejects such a pair as duplicates, so the far repeater does not get a
        // copy: its zone lists the channel that exists, which works there exactly as well,
        // and one note says so. Repeaters are nearest-first, so the near one keeps the name.
        var channelByKey = plug.Channels
            .GroupBy(CodeplugValidator.DuplicateKey)
            .ToDictionary(g => g.Key, g => g.First().Name);
        var sharedWith = new Dictionary<(Repeater Repeater, string Other), int>();
        bool SharesExisting(Channel candidate, Repeater r, Zone zone)
        {
            if (!channelByKey.TryGetValue(CodeplugValidator.DuplicateKey(candidate), out var existing))
                return false;
            if (!zone.ChannelNames.Contains(existing)) zone.ChannelNames.Add(existing);
            var key = (r, sourceOf.GetValueOrDefault(existing, ""));
            sharedWith[key] = sharedWith.GetValueOrDefault(key) + 1;
            return true;
        }
        void Register(Channel ch) => channelByKey.TryAdd(CodeplugValidator.DuplicateKey(ch), ch.Name);

        // ---- Ham analog ----
        if (profile.AnalogHam)
            foreach (var r in ordered.Where(r => r.Service == RepeaterService.Ham && r.HasFm && UsableInput(r)))
            {
                if (!RepeaterRoom()) break;
                var zone = ZoneFor(zones, profile, r, "Analog");
                if (SharesExisting(new AnalogChannel { RxFrequency = r.Output, TxFrequency = r.Input, TxTone = r.UplinkTone }, r, zone))
                    continue;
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
                Register(ch);
                sourceOf[ch.Name] = r.Callsign;
                zone.ChannelNames.Add(ch.Name);
            }

        // ---- Ham DMR: one channel per (repeater x talkgroup) ----
        if (profile.DigitalHam && caps.SupportsDigital)
            foreach (var r in ordered.Where(r => r.Service == RepeaterService.Ham && r.HasDmr && UsableInput(r)))
            {
                var slots = TalkgroupsFor(r, profile);
                foreach (var (tg, slot) in slots)
                {
                    if (!RepeaterRoom()) break;
                    var contactName = EnsureContact(plug, tg, caps.MaxNameLength, notes);
                    if (contactName is null) continue;
                    var zone = ZoneFor(zones, profile, r, "DMR");
                    if (SharesExisting(new DigitalChannel
                        {
                            RxFrequency = r.Output, TxFrequency = r.Input, ColorCode = r.ColorCode ?? 1,
                            TimeSlot = slot == 2 ? TimeSlot.TS2 : TimeSlot.TS1, TxContactName = contactName,
                        }, r, zone))
                        continue;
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
                    Register(ch);
                    sourceOf[ch.Name] = r.Callsign;
                    zone.ChannelNames.Add(ch.Name);
                }
            }

        foreach (var ((r, other), count) in sharedWith)
            notes.Add($"{r.Callsign} {r.Output}{(r.City is { Length: > 0 } city ? $" ({city})" : "")}: " +
                      (count == 1 ? "its channel" : $"{count} of its channels") + " would be identical to " +
                      (other.Length > 0 ? $"{other}'s, a nearer repeater on the same pair" : "one already in the plug") +
                      "; its zone lists " + (count == 1 ? "that one" : "those") + " instead of a copy.");

        // ---- Ham D-Star: one channel per repeater ----
        // Unlike DMR there is no talkgroup dimension to multiply out — a D-Star repeater is
        // one channel, calling CQ through the gateway.
        if (profile.DStarHam && caps.SupportsDStar)
        {
            int noModule = 0;
            foreach (var r in ordered.Where(r => r.Service == RepeaterService.Ham && r.HasDStar && UsableInput(r)))
            {
                if (!RepeaterRoom()) break;
                // The module letter comes from the band, and a repeater outside the bands
                // D-Star assigns letters to cannot be addressed at all. Skipping beats
                // guessing: a channel with the wrong letter keys nothing and looks correct.
                if (r.DStarModule is not { } module) { noModule++; continue; }
                if (string.IsNullOrWhiteSpace(r.Callsign) || r.Callsign == "?")
                {
                    notes.Add($"D-Star repeater on {r.Output} has no callsign in the provider " +
                              "data; skipped (a D-Star channel is addressed by callsign).");
                    continue;
                }
                var ch = new DStarChannel
                {
                    Name = DStarName(profile, r, module, names, caps.MaxNameLength),
                    RxFrequency = r.Output,
                    TxFrequency = r.Input,
                    Power = caps.NearestPower(PowerLevel.High),
                    UrCall = "CQCQCQ",
                    Rpt1Call = DStarChannel.Address(r.Callsign, module),
                    Rpt2Call = DStarChannel.Address(r.Callsign, 'G'),
                };
                plug.Channels.Add(ch);
                sourceOf[ch.Name] = r.Callsign;
                ZoneFor(zones, profile, r, "DV").ChannelNames.Add(ch.Name);
            }
            int made = plug.Channels.OfType<DStarChannel>().Count();
            if (made > 0 || noModule > 0)
                notes.Add($"D-Star: {made} channel(s), each calling CQCQCQ through the repeater's " +
                          $"gateway." + (noModule > 0
                              ? $" {noModule} skipped — outside the 2 m / 70 cm / 23 cm bands D-Star " +
                                "gives a module letter to."
                              : ""));
        }

        // ---- ham calling frequencies (§6.3.7) ----
        // The frequencies you call on when there is no repeater. Every radio gets the ones it
        // can reach in the mode the band plan calls for, so a VHF/UHF FM handheld takes two of
        // them and an all-mode HF rig takes most of the table.
        if (profile.HamCalling)
        {
            var callZone = GetZone(zones, HamCallingFrequencies.ZoneName, caps.MaxNameLength);
            int unreachable = 0, yours = 0;
            foreach (var f in HamCallingFrequencies.All)
            {
                if (!caps.CanTransmit(Frequency.FromMHz(f.MHz), f.Mode)) { unreachable++; continue; }
                var name = HamCallingFrequencies.NameFor(f, caps.MaxNameLength);
                var ch = new AnalogChannel
                {
                    Name = name,
                    RxFrequency = Frequency.FromMHz(f.MHz),
                    TxFrequency = Frequency.FromMHz(f.MHz),
                    Power = caps.NearestPower(PowerLevel.High),
                    Mode = f.Mode,
                    // Bandwidth is an FM notion; leaving a 25 kHz flag on an SSB or CW
                    // channel would claim something about it that is not true.
                    WideBandwidth = f.Mode == EmissionMode.Fm,
                };
                if (ShadowedByUser(name, ch, names, userSignatures, userFrequencies, notes)) { yours++; continue; }
                names.Add(name);
                plug.Channels.Add(ch);
                callZone.ChannelNames.Add(name);
            }
            // The three counts add up to the table, so the note can be read as an account of
            // every entry rather than a number to take on trust.
            notes.Add($"Ham calling frequencies: {callZone.ChannelNames.Count} of " +
                      $"{HamCallingFrequencies.All.Length} programmed; {unreachable} need a band or " +
                      $"mode this radio does not have (it does " +
                      $"{string.Join("/", caps.Modes).ToUpperInvariant()} on {caps.TxBandSummary})" +
                      (yours > 0 ? $"; {yours} already in your own channel file." : "."));
        }

        // ---- GMRS (D8/D9, I5 by construction) ----
        if (profile.Gmrs)
        {
            var gmrsZone = GetZone(zones, "GMRS", caps.MaxNameLength);

            // Transmitting on GMRS needs two separate things to be true: the operator has
            // acknowledged the licence, and the radio can actually reach 462/467 MHz. Until
            // the TH-D75A every radio here covered those frequencies, so the second condition
            // was invisible; that radio transmits on 144/222/430 only and receives far wider,
            // which makes GMRS a listening band on it and nothing else. Receive-only channels
            // are worth generating — you can hear the traffic — but claiming transmit on a
            // band the radio has no transmitter for produces a plug the validator rejects.
            bool gmrsInBand = caps.InBand(Frequency.FromMHz(462.5625m))
                           && caps.InBand(Frequency.FromMHz(467.5625m));
            var gmrsPermit = gmrs.TxEnabled && gmrsInBand ? TxPermit.Allowed : TxPermit.Inhibited;
            foreach (var (num, mhz) in Gmrs462Interstitial)
                AddGmrs(plug, gmrsZone, names, $"GMRS {num}", mhz, mhz,
                    gmrsPermit,
                    // 5 W ERP class, and 12.5 kHz: the 462 interstitials are narrowband
                    // channels under Part 95E, unlike the 20 kHz main channels below.
                    caps.NearestPower(PowerLevel.Medium), wide: false, caps.MaxNameLength,
                    userSignatures, userFrequencies, notes);
            foreach (var (num, mhz) in Gmrs467Interstitial)
                AddGmrs(plug, gmrsZone, names, $"GMRS {num}", mhz, mhz,
                    gmrsPermit,
                    caps.PowerNearestWatts(Gmrs467Watts), wide: false, caps.MaxNameLength, userSignatures, userFrequencies, notes);   // narrow 12.5 kHz
            foreach (var (num, mhz) in GmrsMain)
                AddGmrs(plug, gmrsZone, names, $"GMRS {num}", mhz, mhz,
                    gmrsPermit,
                    caps.NearestPower(PowerLevel.High), wide: true, caps.MaxNameLength, userSignatures, userFrequencies, notes);       // 50 W class -> radio max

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
                    TxPermit = gmrsPermit,
                    Power = caps.NearestPower(PowerLevel.High),
                    WideBandwidth = true,
                    TxTone = r.UplinkTone,
                    RxTone = RxToneFor(profile, r),
                    Admit = AdmitCriterion.ChannelFree,
                };
                plug.Channels.Add(ch);
                gmrsZone.ChannelNames.Add(ch.Name);
            }
            if (!gmrsInBand)
            {
                var why = $"GMRS channels are RX-only: {caps.Model} transmits on " +
                          $"{caps.TxBandSummary} and 462/467 MHz is outside that. It receives " +
                          "them, so the channels are still worth having.";
                // Out of band as it left the factory is not the end of the story on a radio
                // with a documented transmit-range modification. Still not assumed — the bands
                // move only when the operator declares it — but a limit the operator can
                // actually do something about should say what, and where it is written up.
                if (caps.AvailableExtendedTransmit is { } mod
                    && caps.ModificationWouldReach(Frequency.FromMHz(462.5625m))
                    && caps.ModificationWouldReach(Frequency.FromMHz(467.5625m)))
                    // The reference goes last and bare: a URL with a full stop welded to its
                    // tail is a URL that does not open when the operator clicks it.
                    why += $" That is the stock radio: the modification this model accepts " +
                           $"({mod.Name}) brings 462/467 MHz into transmit range. If you have " +
                           $"done it on this unit, declare it with 'plugmatic config " +
                           $"extended-tx enable --radio {caps.Model}' and rebuild. The " +
                           $"procedure is written up at {mod.Reference}";
                notes.Add(why);
            }
            else if (!gmrs.TxEnabled)
                notes.Add("GMRS channels are RX-only (enable with: plugmatic config gmrs-tx enable).");
            else if (!caps.PowerIsPerChannel)
                // The one case where plugmatic cannot keep the 0.5 W class limit for the
                // operator, so it has to say so instead of quietly not doing it. Phrased as an
                // instruction rather than a caveat because there is an action to take.
                notes.Add(
                    $"WARNING: {caps.Model} sets transmit power per *band*, not per channel, so " +
                    "plugmatic cannot cap GMRS 8-14 (467 MHz) at the 0.5 W they are rated for. " +
                    "Set the band to L (0.5 W) or EL (0.05 W) by hand before transmitting on " +
                    "those channels — H is 5 W and M is 2 W. GMRS 1-7 and 15-22 are a 5 W class " +
                    "and any step is within it.");
            else
                notes.Add($"GMRS 8-14 (467 MHz, rated {Gmrs467Watts} W) transmit at this radio's " +
                          $"closest step: {caps.PowerNearestWatts(Gmrs467Watts)}.");
        }

        // ---- NOAA (D10, I4 by construction) ----
        // A radio with its own permanent weather channels gets none from plugmatic. On the
        // TH-D75A that is not tidiness: it has no transmit-inhibit field, so a *generated*
        // NOAA memory on a unit with the extended-transmit modification would be a weather
        // channel the operator could key. Its built-in Weather group cannot transmit at all,
        // which removes the hazard rather than describing it.
        if (profile.Noaa && caps.HasBuiltInWeatherChannels)
            notes.Add($"NOAA channels are not generated for {caps.Model}: it has its own " +
                      "permanent weather group, which is receive-only and always present. " +
                      "Use that rather than a memory channel.");
        else if (profile.Noaa)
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
                if (ShadowedByUser(wx, ch, names, userSignatures, userFrequencies, notes)) continue;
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
            foreach (var part in SplitByRepeater(zone, sourceOf, caps.MaxChannelsPerZone, caps.MaxNameLength, warnings))
                plug.Zones.Add(part);
        }

        // ---- zone order: your zones, ham calling, GMRS, places A-Z, NOAA last ----
        // A zone made entirely of your own channels comes first: "Work" and "Family" are the
        // things you reach for, not places you happen to be driving through. The calling
        // frequencies follow, ahead of GMRS — they are the ham fallback when no repeater
        // answers, and this is a ham-first tool.
        int Rank(Zone z) =>
            z.Name.StartsWith(HamCallingFrequencies.ZoneName, StringComparison.Ordinal) ? 1
            : z.Name.StartsWith("GMRS", StringComparison.Ordinal) ? 2
            : z.Name.StartsWith(CodeplugValidator.NoaaZoneName, StringComparison.Ordinal) ? 4
            : z.ChannelNames.All(userNames.Contains) ? 0
            : 3;
        plug.Zones.Sort((a, b) =>
        {
            int byRank = Rank(a).CompareTo(Rank(b));
            return byRank != 0 ? byRank
                 : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
        });
        // GMRS and NOAA keep their channels in service order (GMRS 1..22, WX1..WX7), which is
        // the order anyone reads them in; everywhere else alphabetical is what makes a mixed
        // analog/DMR zone navigable.
        // Place zones are alphabetised — that is what makes a mixed analog/DMR zone navigable,
        // and a user channel merged into one takes its place in that order. GMRS and NOAA keep
        // service order (GMRS 1..22, WX1..WX7), with anything of yours ahead of it because
        // your channels occupy the low memory slots; a zone of your own keeps file order.
        foreach (var zone in plug.Zones.Where(z => Rank(z) == 3))
            zone.ChannelNames.Sort((a, b) => string.Compare(a, b, StringComparison.OrdinalIgnoreCase));

        // ---- fit the radio's zone list ----
        // A radio can have zones and still not have many: the HA1G holds 16, and a county
        // with 142 repeaters in range produces 32. Merging is done here, after the sort, so
        // it can keep the zones that are chosen deliberately and combine only the place ones.
        if (caps.HasZones && plug.Zones.Count > caps.MaxZones)
            MergePlaceZones(plug, caps, z => Rank(z) == 3, warnings);

        // ---- memory order on a radio with no zones ----
        // Where there is no zone selector the memory list *is* the interface, so the same
        // grouping has to be expressed by position instead: yours, GMRS, everything else
        // A-Z, NOAA last. Zoned radios keep provider order in memory, because there the zone
        // list is what you navigate and memory position is not visible.
        if (!caps.HasZones)
            OrderFlatMemory(plug, zones, userNames);

        BuildScanLists(plug, notes);

        if (plug.Channels.Count > profile.MaxChannels)
            warnings.Add($"{plug.Channels.Count} channels exceed profile maxChannels {profile.MaxChannels}; " +
                      "reduce radius or talkgroup fan-out (channels are distance-sorted, nothing was cut silently).");

        return new BuildResult(plug, notes) { Warnings = warnings };
    }

    /// <summary>
    /// Impose the zone grouping on the channel list itself, for a radio that has no zones.
    /// The groups are read out of the zone map the builder built anyway — it is used for
    /// grouping and ordering on every radio, and only *emitted* on those that have zones.
    ///
    /// Your channels stay together at the front in the order you wrote them, whichever zone
    /// they asked for: on a radio where memory position is the only thing you navigate,
    /// "mine are the low numbers" is worth more than filing one of them under GMRS.
    /// </summary>
    private static void OrderFlatMemory(
        Codeplug plug, Dictionary<string, Zone> zones, HashSet<string> userNames)
    {
        var byName = plug.Channels.ToDictionary(c => c.Name, StringComparer.Ordinal);
        var placed = new HashSet<string>(StringComparer.Ordinal);
        var ordered = new List<Channel>(plug.Channels.Count);

        void Take(IEnumerable<string> names)
        {
            foreach (var name in names)
                if (placed.Add(name) && byName.TryGetValue(name, out var ch)) ordered.Add(ch);
        }

        // 1. Yours, in file order.
        Take(plug.Channels.Where(c => userNames.Contains(c.Name)).Select(c => c.Name));

        // 2. The calling frequencies, low band to high — the order a band plan lists them.
        if (zones.TryGetValue(HamCallingFrequencies.ZoneName, out var callZone))
            Take(callZone.ChannelNames);

        // 3. GMRS, in service order (1..22, then any GMRS repeaters) — the order the zone
        //    was built in, which is the order anyone reads those channels in.
        if (zones.TryGetValue("GMRS", out var gmrsZone)) Take(gmrsZone.ChannelNames);

        // NOAA is reserved now, before the alphabetical pass below can claim it, so WX1..WX7
        // stay together at the end rather than being scattered through the alphabet.
        var noaa = zones.TryGetValue(CodeplugValidator.NoaaZoneName, out var wxZone)
            ? wxZone.ChannelNames.Where(n => !placed.Contains(n)).ToList()
            : [];
        foreach (var name in noaa) placed.Add(name);

        // 4. Everything else generated, alphabetically.
        Take(plug.Channels.Select(c => c.Name)
                          .Where(n => !placed.Contains(n) && !noaa.Contains(n))
                          .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                          .ToList());

        // 5. NOAA last, in service order.
        placed.ExceptWith(noaa);
        Take(noaa);

        // Anything the zone map did not account for keeps its existing position at the end;
        // dropping a channel here would silently lose it.
        foreach (var ch in plug.Channels)
            if (placed.Add(ch.Name)) ordered.Add(ch);

        plug.Channels.Clear();
        plug.Channels.AddRange(ordered);
    }

    /// <summary>
    /// One scan list per zone, mirroring the factory CPS convention: the current-channel
    /// marker first, then the zone's channels. The channel record's scan-list field is a
    /// 4-bit 1-based index, so only the first 15 lists are referencable — zones beyond
    /// that get no list (noted, not silent).
    ///
    /// Both limits — how many lists, and how many channels one holds — belong to the radio.
    /// One that scans the zone it is in has neither, and gets no lists at all.
    /// [RadioCapabilities.ScansWholeZone]
    /// </summary>
    private void BuildScanLists(Codeplug plug, List<string> notes)
    {
        int maxReferencable = caps.MaxScanLists;
        if (maxReferencable == 0)
        {
            // A radio that carries no scan lists at all does not need this said once per
            // zone; it is one fact about the radio, not a problem with each zone.
            if (plug.Zones.Count > 0)
                notes.Add(caps.ScansWholeZone
                    ? "No scan lists on this radio: it scans the zone you are in, every channel " +
                      "of it, so each zone is its own scan list."
                    : "Scan lists are not generated for this radio: plugmatic does not model " +
                      "its scan-list section yet, so the radio's own lists are left as they are.");
            return;
        }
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
    /// <summary>
    /// Bring a plug down to the radio's zone limit by combining **place** zones, leaving the
    /// deliberate ones — yours, ham calling, GMRS, NOAA — untouched.
    ///
    /// Place zones are the numerous ones and the least individually meaningful: nobody picks
    /// "Berthoud" off a zone list on purpose, they scroll to roughly where they are. Merging
    /// alphabetically-adjacent places keeps that scroll working, where dropping the far ones
    /// would quietly lose repeaters the operator can see on the map.
    ///
    /// Channels are never removed from the plug, only regrouped: a channel that will not fit
    /// any zone stays in memory and is reachable by number.
    /// </summary>
    private static void MergePlaceZones(Codeplug plug, RadioCapabilities caps,
                                        Func<Zone, bool> isPlace, List<string> warnings)
    {
        var places = plug.Zones.Where(isPlace).ToList();
        if (places.Count == 0) return;

        int reserved = plug.Zones.Count - places.Count;
        int available = caps.MaxZones - reserved;
        if (available < 1)
        {
            warnings.Add($"this radio holds {caps.MaxZones} zones and the fixed ones " +
                      $"(yours, ham calling, GMRS, NOAA) already fill them, so {places.Count} " +
                      "place zone(s) were not created. Their channels are still in memory.");
            plug.Zones.RemoveAll(z => isPlace(z));
            return;
        }
        if (places.Count <= available) return;

        // Pack in the order they already sit in — alphabetical — so a merged zone is a
        // contiguous run of the alphabet rather than an arbitrary handful.
        var merged = new List<Zone>();
        int remainingZones = available;
        int index = 0;
        while (index < places.Count && merged.Count < available)
        {
            int left = places.Count - index;
            int take = Math.Max(1, (int)Math.Ceiling(left / (double)remainingZones));
            var group = new Zone { Name = places[index].Name };
            int taken = 0;
            while (taken < take && index < places.Count)
            {
                var next = places[index];
                if (taken > 0
                    && group.ChannelNames.Count + next.ChannelNames.Count > caps.MaxChannelsPerZone)
                    break;
                group.ChannelNames.AddRange(next.ChannelNames);
                index++;
                taken++;
            }
            if (taken > 1)
            {
                // Trim the place, never the suffix: "Allenspark +" reads as a typo, and the
                // count is the part that says this zone holds more than its name.
                string suffix = $" +{taken - 1}";
                group.Name = Fit(places[index - taken].Name,
                                 Math.Max(1, caps.MaxNameLength - suffix.Length)) + suffix;
            }
            merged.Add(group);
            remainingZones = Math.Max(1, remainingZones - 1);
        }
        // Anything still unplaced could not be merged without breaking the per-zone limit.
        int orphanZones = places.Count - index;

        int first = plug.Zones.FindIndex(z => isPlace(z));
        plug.Zones.RemoveAll(z => isPlace(z));
        plug.Zones.InsertRange(first < 0 ? plug.Zones.Count : first, merged);

        warnings.Add($"this radio holds {caps.MaxZones} zones; {places.Count} place zones were " +
                  $"combined into {merged.Count} (named \"first place +N\"). Channel names and " +
                  "memory positions are unchanged. A smaller radius gives every place its own zone." +
                  (orphanZones > 0
                      ? $" {orphanZones} place zone(s) did not fit at all — their channels remain in memory."
                      : ""));
    }

    private static List<Zone> SplitByRepeater(
        Zone zone, Dictionary<string, string> sourceOf, int limit, int nameWidth, List<string> warnings)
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

        // A warning, not a note: the plug is valid, but the zone list is not the one the
        // profile describes, and the operator can have it back by generating fewer channels.
        // The overshoot is stated because it is what decides how: six over is one talkgroup,
        // sixty over is a smaller radius.
        int over = zone.ChannelNames.Count - limit;
        warnings.Add($"zone '{zone.Name}' has {zone.ChannelNames.Count} channels, {over} more than the {limit} " +
                     $"this radio holds in a zone, so it was split by repeater into {named.Count}: " +
                     $"{string.Join(", ", named.Select(p => $"{p.Name} ({p.ChannelNames.Count})"))}. " +
                     "To keep it whole, lower maxTalkgroupsPerRepeater or drop a talkgroup in the profile.");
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

    /// <summary>
    /// The zone a repeater channel belongs in. `networkZone` is the bucket the "by-network"
    /// strategy uses — "Analog", "DMR" or "DV" — and is ignored by the other strategies,
    /// which group by place or by machine and deliberately keep a repeater's modes together.
    /// </summary>
    private Zone ZoneFor(Dictionary<string, Zone> zones, BuildProfile profile, Repeater r, string networkZone)
    {
        var key = profile.ZoneStrategy switch
        {
            "by-repeater" => Fit(r.Callsign, caps.MaxNameLength),
            "by-network" => networkZone,
            // One zone per place, holding both its analog and its DMR channels. Splitting
            // them produced two entries per town in the zone selector — "Estes Park" and
            // "Estes Park DMR" — with the pair separated by the whole alphabet.
            _ => Fit(TitleCase(r.City ?? r.Callsign), caps.MaxNameLength),
        };
        return GetZone(zones, key, caps.MaxNameLength);
    }

    /// <summary>
    /// The zone names the builder owns. A user channel naming one of these — in any casing —
    /// joins that zone rather than creating a second one beside it, and the zone keeps the
    /// canonical spelling so the ordering rules below still recognise it.
    /// </summary>
    private static readonly string[] ReservedZones = ["GMRS", CodeplugValidator.NoaaZoneName];

    private static Zone GetZone(Dictionary<string, Zone> zones, string name, int nameWidth)
    {
        foreach (var reserved in ReservedZones)
            if (name.Equals(reserved, StringComparison.OrdinalIgnoreCase)) { name = reserved; break; }
        if (!zones.TryGetValue(name, out var zone))
            zones[name] = zone = new Zone { Name = Fit(name, nameWidth) };
        return zone;
    }

    /// <summary>
    /// The contact a user DMR channel transmits to. An ID already in the table wins — the
    /// profile's "Colorado" and a user channel's "CO Statewide" on 3108 are the same
    /// talkgroup, and giving the radio two contacts for one ID makes the received-call
    /// display depend on which one it finds first.
    /// </summary>
    private string? EnsureUserContact(
        Codeplug plug, ResolvedUserChannel uc, int nameWidth, List<string> notes)
    {
        var byId = plug.Contacts.FirstOrDefault(c => c.DmrId == uc.TalkgroupId);
        if (byId is not null)
        {
            var wanted = Fit(uc.TalkgroupName ?? "", nameWidth);
            if (wanted.Length > 0 && wanted != byId.Name)
                notes.Add($"User channel '{uc.Name}': talkgroup {uc.TalkgroupId} is already in the " +
                          $"contact list as '{byId.Name}'; using that rather than adding " +
                          $"'{wanted}' as a second contact for the same ID.");
            return byId.Name;
        }
        if (plug.Contacts.Count >= caps.MaxContacts)
        {
            notes.Add($"User channel '{uc.Name}': contact table is full; talkgroup " +
                      $"{uc.TalkgroupId} not added.");
            return null;
        }
        var name = Fit(uc.TalkgroupName ?? $"TG{uc.TalkgroupId}", nameWidth);
        for (int i = 2; plug.Contacts.Any(c => c.Name == name); i++)
            name = Fit(uc.TalkgroupName ?? "", Math.Max(1, nameWidth - (i.ToString().Length + 1))) + "~" + i;
        plug.Contacts.Add(new Contact { Name = name, Type = uc.TalkgroupType, DmrId = uc.TalkgroupId });
        return name;
    }


    /// <summary>
    /// True when the operator's own file already covers this standard channel — by name, or
    /// by being the same channel under a different name. Theirs wins either way, and ours is
    /// dropped with a note rather than appearing beside it as a near-duplicate.
    /// </summary>
    private static bool ShadowedByUser(
        string name, Channel candidate, HashSet<string> names,
        HashSet<(ulong, ulong, string, string)> userSignatures,
        Dictionary<(ulong, ulong), string> userFrequencies, List<string>? notes)
    {
        if (names.Contains(name))
        {
            notes?.Add($"Standard {name} not generated: your own channel file defines a channel " +
                       "by that name, and it takes precedence.");
            return true;
        }
        if (userSignatures.Contains(CodeplugValidator.DuplicateKey(candidate)))
        {
            notes?.Add($"Standard {name} not generated: your own channel file already has " +
                       $"{candidate.RxFrequency} MHz with the same settings under another name.");
            return true;
        }
        // Same frequency, different tone or mode: two real channels, both kept. Worth a note
        // because two entries on one frequency looks like a mistake until you know why.
        if (userFrequencies.TryGetValue((candidate.RxFrequency.Hz, candidate.TxFrequency.Hz), out var yours))
            notes?.Add($"{name} and your own '{yours}' are both on {candidate.RxFrequency} MHz " +
                       "with different settings; both are programmed.");
        return false;
    }

    /// <summary>
    /// Add one fixed-frequency GMRS channel. Returns false when the operator already defined
    /// a channel by that name: theirs wins, and ours is dropped with a note rather than
    /// appearing beside it as "GMRS 5~2".
    /// </summary>
    private static bool AddGmrs(Codeplug plug, Zone zone, HashSet<string> names, string name,
        decimal rxMHz, decimal txMHz, TxPermit permit, PowerLevel power, bool wide, int nameWidth,
        HashSet<(ulong, ulong, string, string)> userSignatures,
        Dictionary<(ulong, ulong), string> userFrequencies, List<string>? notes = null)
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
        if (ShadowedByUser(name, ch, names, userSignatures, userFrequencies, notes)) return false;
        names.Add(name);
        plug.Channels.Add(ch);
        zone.ChannelNames.Add(ch.Name);
        return true;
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

    /// <summary>
    /// A D-Star channel's name. The module letter earns its place here: a repeater with both
    /// a 2 m and a 70 cm port is two channels with one callsign, and "W0QEY B" / "W0QEY C" is
    /// how the D-Star world writes that distinction everywhere else.
    /// </summary>
    private static string DStarName(BuildProfile profile, Repeater r, char module,
                                    HashSet<string> taken, int nameWidth) =>
        profile.NameStyle switch
        {
            ChannelNameStyle.Frequency => Unique($"{KhzFrag(r)} DV", taken, nameWidth, r),
            _ => Unique($"{r.Callsign} {module}", taken, nameWidth, r),
        };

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
