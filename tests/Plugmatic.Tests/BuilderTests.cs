using Plugmatic.Core.Build;
using Plugmatic.Core.Model;
using Plugmatic.Core.Validation;
using Plugmatic.Radios.Dm32uv.Format;

namespace Plugmatic.Tests;

public class BuilderTests
{
    private static readonly RadioCapabilities Caps = Dm32uvCodec.Instance.Capabilities;

    private static List<Repeater> SampleRepeaters() =>
    [
        new Repeater
        {
            Callsign = "W0UPS", Output = Frequency.FromMHz(145.115m), Input = Frequency.FromMHz(144.515m),
            Mode = RepeaterMode.Fm, UplinkTone = SelectiveCall.Ctcss(100.0m),
            City = "Fort Collins", Lat = 40.57, Lon = -105.09, DistanceKm = 5,
        },
        new Repeater
        {
            Callsign = "N0DMR", Output = Frequency.FromMHz(448.775m), Input = Frequency.FromMHz(443.775m),
            Mode = RepeaterMode.Dmr, ColorCode = 2, DmrId = 310999,
            City = "Loveland", Lat = 40.4, Lon = -105.07, DistanceKm = 15,
            StaticTalkgroups = { (310815, 2) },
        },
        new Repeater
        {
            Callsign = "WQAB123", Output = Frequency.FromMHz(462.600m), Input = Frequency.FromMHz(462.600m),
            Mode = RepeaterMode.Fm, Service = RepeaterService.Gmrs,
            UplinkTone = SelectiveCall.Ctcss(141.3m),
            City = "Fort Collins", Lat = 40.58, Lon = -105.08, DistanceKm = 6,
        },
    ];

    private static BuildResult BuildWith(bool gmrsTx, uint dmrId = 3217632,
        ChannelNameStyle style = ChannelNameStyle.Callsign)
    {
        var builder = new CodeplugBuilder(Caps, new GeneralSettings { RadioId = dmrId, Callsign = "TEST" });
        var profile = BuildProfile.ColoradoDefault();
        profile.NameStyle = style;
        return builder.Build(SampleRepeaters(), profile,
            new GmrsPolicy(gmrsTx, gmrsTx ? "2026-08-01T00:00:00Z" : null));
    }

    [Fact]
    public void Generated_plug_validates_clean()
    {
        var result = BuildWith(gmrsTx: false);
        var errors = CodeplugValidator.Validate(result.Codeplug, Caps);
        Assert.Empty(errors);
    }

    [Fact]
    public void Noaa_zone_present_rx_only_and_wideband()
    {
        var plug = BuildWith(gmrsTx: true).Codeplug;   // even with GMRS ack, NOAA stays inhibited (I4)
        var zone = plug.Zones.Single(z => z.Name == "NOAA WX");
        Assert.Equal(7, zone.ChannelNames.Count);
        foreach (var name in zone.ChannelNames)
        {
            var ch = (AnalogChannel)plug.FindChannel(name)!;
            Assert.Equal(TxPermit.Inhibited, ch.TxPermit);
            Assert.True(ch.WideBandwidth);             // NOAA is wide-FM (user-verified on air)
        }
    }

    [Fact]
    public void Every_dmr_repeater_gets_a_parrot_channel()
    {
        var plug = BuildWith(gmrsTx: false).Codeplug;
        var parrot = plug.Channels.OfType<DigitalChannel>()
            .Where(c => c.TxContactName == "Parrot").ToList();
        Assert.Single(parrot);                          // one DMR repeater in the sample
        Assert.Equal(TimeSlot.TS2, parrot[0].TimeSlot);
        Assert.Equal(CallType.Private, plug.FindContact("Parrot")!.Type);
    }

    [Fact]
    public void Gmrs_rx_only_without_acknowledgment()
    {
        var plug = BuildWith(gmrsTx: false).Codeplug;
        foreach (var ch in plug.Channels.Where(c => c.Name.StartsWith("GMRS")))
            Assert.Equal(TxPermit.Inhibited, ch.TxPermit);
    }

    [Fact]
    public void Gmrs_class_rules_with_acknowledgment()
    {
        var plug = BuildWith(gmrsTx: true).Codeplug;

        // 462 interstitials (1-7): TX allowed, Medium power (5 W class), never High. (I5)
        var g1 = (AnalogChannel)plug.FindChannel("GMRS 1")!;
        Assert.Equal(TxPermit.Allowed, g1.TxPermit);
        Assert.Equal(PowerLevel.Medium, g1.Power);

        // 467 interstitials (8-14): transmit like the rest once acknowledged, but at the step
        // closest to their 0.5 W rating, and still narrow. [D9, revised]
        var g8 = (AnalogChannel)plug.FindChannel("GMRS 8")!;
        Assert.Equal(TxPermit.Allowed, g8.TxPermit);
        Assert.Equal(Caps.PowerNearestWatts(0.5m), g8.Power);
        Assert.False(g8.WideBandwidth);

        // Main channels (15-22): TX allowed at High.
        var g15 = (AnalogChannel)plug.FindChannel("GMRS 15")!;
        Assert.Equal(TxPermit.Allowed, g15.TxPermit);
        Assert.Equal(PowerLevel.High, g15.Power);

        // Repeater: +5 MHz input, tone carried over.
        var rpt = (AnalogChannel)plug.Channels.Single(c => c.Name.Contains("WQAB123"));
        Assert.Equal(Frequency.FromMHz(467.600m), rpt.TxFrequency);
        Assert.Equal(SelectiveCall.Ctcss(141.3m), rpt.TxTone);

        var errors = CodeplugValidator.Validate(plug, Caps);
        Assert.Empty(errors);
    }

    [Fact]
    public void Dmr_channels_fan_out_over_talkgroups_with_slots()
    {
        var plug = BuildWith(gmrsTx: false).Codeplug;
        var dmr = plug.Channels.OfType<DigitalChannel>().ToList();
        Assert.NotEmpty(dmr);
        // BrandMeister static TG 310815 slot 2 comes first and wins its slot.
        var stat = dmr.Single(c => c.TxContactName == "TG310815");
        Assert.Equal(TimeSlot.TS2, stat.TimeSlot);
        Assert.Equal(2, stat.ColorCode);
        // Profile talkgroup Colorado on TS1.
        var co = dmr.Single(c => c.TxContactName == "Colorado");
        Assert.Equal(TimeSlot.TS1, co.TimeSlot);
        // All reference the RX group list.
        Assert.All(dmr, c => Assert.Equal("RX All", c.RxGroupListName));
    }

    [Fact]
    public void Built_plug_encodes_and_round_trips_through_codec()
    {
        var plug = BuildWith(gmrsTx: true).Codeplug;
        var codec = Dm32uvCodec.Instance;
        var image = codec.Encode(plug);
        var decoded = codec.Decode(image);
        Assert.Equal(plug.Channels.Count, decoded.Channels.Count);
        Assert.Equal(plug.Zones.Count, decoded.Zones.Count);
        var cmp = codec.Compare(image, codec.Encode(decoded));
        Assert.True(cmp.Equal, string.Join("\n", cmp.Differences));
    }

    [Fact]
    public void Frequency_style_uses_khz_call_template()
    {
        var plug = BuildWith(gmrsTx: false, style: ChannelNameStyle.Frequency).Codeplug;
        Assert.NotNull(plug.FindChannel("145115 W0UPS"));
        Assert.NotNull(plug.FindChannel("775 Colorado"));
    }

    [Fact]
    public void Callsign_style_is_default_drops_khz_and_tg()
    {
        var plug = BuildWith(gmrsTx: false).Codeplug;
        Assert.NotNull(plug.FindChannel("W0UPS"));                 // analog: bare callsign
        Assert.NotNull(plug.FindChannel("N0DMR Colorado"));        // digital: call + talkgroup
        Assert.NotNull(plug.FindChannel("N0DMR 310815"));          // pseudo-TG: "TG" stripped
        Assert.Null(plug.FindChannel("N0DMR TG310815"));
        Assert.Equal(ChannelNameStyle.Callsign, new BuildProfile().NameStyle);
    }

    [Fact]
    public void Callsign_style_collisions_disambiguate_with_khz()
    {
        var repeaters = SampleRepeaters();
        repeaters.Add(new Repeater
        {
            Callsign = "W0UPS", Output = Frequency.FromMHz(447.700m), Input = Frequency.FromMHz(442.700m),
            Mode = RepeaterMode.Fm, City = "Fort Collins", Lat = 40.57, Lon = -105.09, DistanceKm = 6,
        });
        var builder = new CodeplugBuilder(Caps, new GeneralSettings { RadioId = 1, Callsign = "T" });
        var plug = builder.Build(repeaters, BuildProfile.ColoradoDefault(), new GmrsPolicy(false, null)).Codeplug;
        Assert.NotNull(plug.FindChannel("W0UPS"));
        Assert.NotNull(plug.FindChannel("W0UPS 700"));
        Assert.Empty(CodeplugValidator.Validate(plug, Caps));
    }

    // --------------------------------------------------------- talkgroups that share a name

    /// <summary>
    /// The profile that caused this. `Parrot` on both 9990 and 4000 gave every DMR repeater a
    /// pair of channels that are identical on the display and key different talkgroups, and
    /// the build reported it as thirty-two duplicate channels and one duplicate contact — none
    /// of which named the profile, the talkgroups, or anything to change.
    /// </summary>
    [Fact]
    public void Two_talkgroups_with_one_name_are_reported_against_the_profile()
    {
        var profile = BuildProfile.ColoradoDefault();
        profile.Talkgroups.Add(new ProfileTalkgroup { Name = "parrot ", Id = 4000, Slot = 2 });

        var problem = Assert.Single(profile.TalkgroupProblems());
        Assert.Contains("4000", problem);
        Assert.Contains("9990", problem);       // the one already in the profile
        Assert.Contains("Parrot", problem, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_repeated_id_and_a_nameless_talkgroup_are_reported_too()
    {
        var profile = new BuildProfile
        {
            Talkgroups =
            [
                new ProfileTalkgroup { Name = "Colorado", Id = 3108 },
                new ProfileTalkgroup { Name = "Colorado statewide", Id = 3108 },
                new ProfileTalkgroup { Name = "  ", Id = 3171 },
            ],
        };
        var problems = profile.TalkgroupProblems();
        Assert.Contains(problems, p => p.Contains("3108") && p.Contains("listed 2 times"));
        Assert.Contains(problems, p => p.Contains("3171") && p.Contains("no name"));
    }

    /// <summary>The shipped profile has to be clean, or the check is theatre.</summary>
    [Fact]
    public void The_built_in_profile_has_no_talkgroup_problems() =>
        Assert.Empty(BuildProfile.ColoradoDefault().TalkgroupProblems());

    /// <summary>
    /// Distinct in the file and identical once cut to the radio's width. That is the radio's
    /// shape rather than the operator's mistake, so it is disambiguated rather than refused —
    /// and the group list has to point at the name the contact actually got.
    /// </summary>
    [Fact]
    public void Names_that_collide_only_after_truncation_are_disambiguated_not_refused()
    {
        var profile = BuildProfile.ColoradoDefault();
        profile.Talkgroups.Clear();
        profile.Talkgroups.Add(new ProfileTalkgroup { Name = "North Colorado 1", Id = 31711, Slot = 1 });
        profile.Talkgroups.Add(new ProfileTalkgroup { Name = "North Colorado 2", Id = 31712, Slot = 1 });
        Assert.Empty(profile.TalkgroupProblems());          // the file is fine

        var uv5r = Plugmatic.Radios.Uv5r.Format.Uv5rCodec.Instance.Capabilities;   // 7-character names
        var result = new CodeplugBuilder(uv5r with { SupportsDigital = true, MaxNameLength = 7 },
                                         new GeneralSettings { RadioId = 1, Callsign = "T" })
            .Build([], profile, new GmrsPolicy(false, null));

        var names = result.Codeplug.Contacts.Select(c => c.Name).ToList();
        Assert.Equal(names.Count, names.Distinct().Count());
        Assert.Contains(result.Notes, n => n.Contains("31712"));
        // Every group-list member must be a contact that exists.
        foreach (var member in result.Codeplug.RxGroupLists.Single().ContactNames)
            Assert.Contains(member, names);
    }

    // ------------------------------------------------- inputs the radio or the source cannot use

    private static BuildResult BuildOnly(params Repeater[] repeaters) =>
        new CodeplugBuilder(Caps, new GeneralSettings { RadioId = 1, Callsign = "T" })
            .Build(repeaters, BuildProfile.ColoradoDefault(), new GmrsPolicy(false, null));

    private static Repeater Rep(string callsign, decimal outMHz, decimal inMHz,
                                RepeaterMode mode = RepeaterMode.Fm,
                                string? problem = null, string? note = null) => new()
    {
        Callsign = callsign, Output = Frequency.FromMHz(outMHz), Input = Frequency.FromMHz(inMHz),
        Mode = mode, InputProblem = problem, InputNote = note,
        City = "Fort Collins", Lat = 40.57, Lon = -105.09, DistanceKm = 5,
    };

    /// <summary>
    /// Two skips that look the same in the output and are nothing alike: one is the source's
    /// fault and one is the radio's shape. Telling the operator "bad source offset?" about a
    /// perfectly good 33 cm pair sends them hunting a bug that is not there.
    /// </summary>
    [Fact]
    public void A_broken_input_and_an_out_of_band_one_are_reported_as_different_things()
    {
        var broken = BuildOnly(Rep("W1VAN", 146.200m, 121.200m,
            problem: "the source's offset '-25.000' puts the input outside the 2 m band"));
        var note = Assert.Single(broken.Notes, n => n.StartsWith("W1VAN"));
        Assert.Contains("-25.000", note);
        Assert.DoesNotContain("transmit bands", note);
        Assert.Null(broken.Codeplug.FindChannel("W1VAN"));

        // A 33 cm repeater on a dual-band radio: correct data, no transmitter.
        var outOfBand = BuildOnly(Rep("W0SKY", 927.975m, 902.0375m));
        var note2 = Assert.Single(outOfBand.Notes, n => n.StartsWith("W0SKY"));
        Assert.Contains(Caps.TxBandSummary, note2);
        Assert.Contains("source is fine", note2);
        Assert.Null(outOfBand.Codeplug.FindChannel("W0SKY"));
    }

    /// <summary>
    /// The notes are for the operator, not a tally of the builder's loops: a machine carrying
    /// FM and DMR walks the skip path twice and is worth saying once.
    /// </summary>
    [Fact]
    public void A_repeater_that_does_two_modes_is_skipped_once_and_said_once()
    {
        var result = BuildOnly(Rep("N0SZ", 445.0125m, 450.0125m, RepeaterMode.FmAndDmr,
            problem: "the source's offset '+5.000' puts the input outside the 70 cm band"));
        Assert.Single(result.Notes, n => n.StartsWith("N0SZ"));
    }

    /// <summary>
    /// A rescued offset is programmed — that is the point of rescuing it — and still said out
    /// loud, because plugmatic moved a transmit frequency the source had wrong.
    /// </summary>
    [Fact]
    public void A_reinterpreted_offset_is_programmed_and_reported()
    {
        var result = BuildOnly(Rep("W1VAN", 147.165m, 147.765m,
            note: "the source's offset '+600' is kHz, not MHz; read as +0.600 MHz"));

        var ch = Assert.IsType<AnalogChannel>(result.Codeplug.FindChannel("W1VAN"));
        Assert.Equal(Frequency.FromMHz(147.765m), ch.TxFrequency);
        var note = Assert.Single(result.Notes, n => n.StartsWith("W1VAN"));
        Assert.Contains("kHz", note);
        Assert.Contains("147.765000", note);
    }

    [Fact]
    public void Scan_lists_generated_per_zone_and_referenced()
    {
        var plug = BuildWith(gmrsTx: false).Codeplug;
        Assert.Equal(plug.Zones.Count, plug.ScanLists.Count);
        foreach (var sl in plug.ScanLists)
        {
            Assert.True(sl.Name.Length <= 11, sl.Name);
            Assert.Equal(ScanList.CurrentChannelMarker, sl.ChannelNames[0]);
            Assert.True(sl.ChannelNames.Count <= Caps.MaxChannelsPerScanList);
        }
        // Every channel that lives in a zone points at that zone's scan list.
        var zone = plug.Zones.First(z => z.Name == "NOAA WX");
        var list = plug.ScanLists.Single(s => s.Name == "NOAA WX");
        foreach (var chName in zone.ChannelNames)
            Assert.Equal(list.Name, plug.FindChannel(chName)!.ScanListName);
        Assert.Empty(CodeplugValidator.Validate(plug, Caps));
    }

    /// <summary>
    /// The stock DM-32UV's 31 lists of 16 were a limit a build was shaped around. A radio
    /// that scans the zone it is in has neither number, and the build must not describe it
    /// as one whose lists plugmatic has yet to model.
    /// </summary>
    [Fact]
    public void A_radio_that_scans_its_zones_gets_no_scan_lists_and_is_told_so()
    {
        var caps = Plugmatic.Radios.Dm32uvRf.Format.Dm32uvRfCodec.Instance.Capabilities;
        var result = new CodeplugBuilder(caps, new GeneralSettings { RadioId = 3217632, Callsign = "T" })
            .Build(SampleRepeaters(), BuildProfile.ColoradoDefault(), new GmrsPolicy(false, null));

        Assert.Empty(result.Codeplug.ScanLists);
        Assert.All(result.Codeplug.Channels, ch => Assert.Null(ch.ScanListName));
        Assert.Single(result.Notes, n => n.Contains("scans the zone you are in", StringComparison.Ordinal));
        Assert.DoesNotContain(result.Notes, n => n.Contains("does not model", StringComparison.Ordinal));
        Assert.Empty(CodeplugValidator.Validate(result.Codeplug, caps));
    }

    [Fact]
    public void A_town_too_big_for_a_stock_zone_is_one_zone_on_radiofoundry()
    {
        // Same town, the two radios' real limits: 64 a zone on Baofeng's firmware, 80 on
        // RadioFoundry. Sized to land between them, as Denver does from Fort Collins (79).
        var town = CrowdedTown(repeaters: 10);
        var settings = new GeneralSettings { RadioId = 3217632, Callsign = "T" };
        var rf = Plugmatic.Radios.Dm32uvRf.Format.Dm32uvRfCodec.Instance.Capabilities;

        var stock = new CodeplugBuilder(Caps, settings)
            .Build(town, BuildProfile.ColoradoDefault(), new GmrsPolicy(false, null)).Codeplug;
        var foundry = new CodeplugBuilder(rf, settings)
            .Build(town, BuildProfile.ColoradoDefault(), new GmrsPolicy(false, null)).Codeplug;

        static List<Zone> Fort(Codeplug plug) =>
            [.. plug.Zones.Where(z => z.Name.StartsWith("Fort", StringComparison.Ordinal))];
        int channels = Fort(foundry).Sum(z => z.ChannelNames.Count);
        Assert.InRange(channels, Caps.MaxChannelsPerZone + 1, rf.MaxChannelsPerZone);

        Assert.True(Fort(stock).Count >= 2, "expected the stock radio's 64-channel zones to split the town");
        Assert.Equal("Fort Collins", Assert.Single(Fort(foundry)).Name);
    }

    // ------------------------------------------------------------ profile radius

    private static BuildProfile LoadProfileText(string yaml)
    {
        var path = Path.Combine(Path.GetTempPath(), $"plugmatic-profile-{Guid.NewGuid():N}.yaml");
        File.WriteAllText(path, yaml);
        try { return BuildProfile.Load(path); }
        finally { File.Delete(path); }
    }

    [Fact]
    public void A_profiles_radius_is_in_kilometres_and_defaults_to_a_hundred()
    {
        Assert.Equal(100, new BuildProfile().RadiusKm);
        Assert.Equal(100, LoadProfileText("name: bare\n").RadiusKm);
        Assert.Equal(64.5, LoadProfileText("name: near\nradiusKm: 64.5\n").RadiusKm);
    }

    /// <summary>
    /// The profile loader ignores keys it does not know. Without this an old profile's
    /// `radiusMi: 25` would be dropped in silence and the build run at 100 km.
    /// </summary>
    [Fact]
    public void A_profile_still_in_miles_is_refused_with_the_line_to_write_instead()
    {
        var e = Assert.Throws<FormatException>(() => LoadProfileText("name: old\nradiusMi: 60\n"));
        Assert.Contains("radiusMi: 60", e.Message);
        Assert.Contains("radiusKm: 97", e.Message);
        Assert.Throws<FormatException>(() => LoadProfileText("name: none\nradiusKm: 0\n"));
    }

    [Fact]
    public void Blank_callsign_defaults_to_the_dmr_id_digits()
    {
        var builder = new CodeplugBuilder(Caps, new GeneralSettings { RadioId = 3217632, Callsign = "" });
        var plug = builder.Build(SampleRepeaters(), BuildProfile.ColoradoDefault(),
            new GmrsPolicy(false, null)).Codeplug;
        Assert.Equal("3217632", plug.Settings.Callsign);
    }

    [Fact]
    public void Without_dmr_id_every_dmr_channel_is_rx_only()
    {
        var result = BuildWith(gmrsTx: false, dmrId: 0);
        var dmr = result.Codeplug.Channels.OfType<DigitalChannel>().ToList();
        Assert.NotEmpty(dmr);
        Assert.All(dmr, c => Assert.Equal(TxPermit.Inhibited, c.TxPermit));
        Assert.Contains(result.Notes, n => n.Contains("dmr.id"));
        Assert.Empty(CodeplugValidator.Validate(result.Codeplug, Caps));
    }

    [Fact]
    public void Validator_rejects_dmr_tx_without_radio_id()
    {
        var plug = BuildWith(gmrsTx: false).Codeplug;
        plug.Settings.RadioId = 0;   // TX-enabled DMR channels but no ID
        var errors = CodeplugValidator.Validate(plug, Caps);
        Assert.Contains(errors, e => e.Contains("dmr.id"));
    }

    [Fact]
    public void Encode_without_radio_id_leaves_radio_id_block_untouched()
    {
        // The ladder-step-6 regression: a plug without an ID must never zero the radio's own.
        var codec = Dm32uvCodec.Instance;
        var baseImage = codec.Encode(CodecRoundTripTests.SampleIr());   // has ID 3121234 'W0XYZ'
        var idBlockBefore = baseImage.AsSpan(0x67000, 0x1000).ToArray();

        var newPlug = BuildWith(gmrsTx: false, dmrId: 0).Codeplug;
        var written = codec.Encode(newPlug, baseImage);
        Assert.Equal(idBlockBefore, written.AsSpan(0x67000, 0x1000).ToArray());
        Assert.Equal(3121234u, codec.Decode(written).Settings.RadioId);
    }
    // ------------------------------------------------------------ rx tone policy

    /// <summary>
    /// Two analog repeaters: one publishes a downlink tone that differs from its uplink,
    /// one publishes none at all — the two cases the policy has to tell apart.
    /// </summary>
    private static List<Repeater> ToneRepeaters() =>
    [
        new Repeater
        {
            Callsign = "W0DIFF", Output = Frequency.FromMHz(145.130m), Input = Frequency.FromMHz(144.530m),
            Mode = RepeaterMode.Fm,
            UplinkTone = SelectiveCall.Ctcss(88.5m),
            DownlinkTone = SelectiveCall.Ctcss(123.0m),
            City = "Boulder", Lat = 40.0, Lon = -105.27, DistanceKm = 20,
        },
        new Repeater
        {
            Callsign = "W0NONE", Output = Frequency.FromMHz(145.150m), Input = Frequency.FromMHz(144.550m),
            Mode = RepeaterMode.Fm,
            UplinkTone = SelectiveCall.Ctcss(100.0m),
            City = "Boulder", Lat = 40.0, Lon = -105.27, DistanceKm = 21,
        },
    ];

    private static Codeplug BuildTones(RxTonePolicy policy)
    {
        var builder = new CodeplugBuilder(Caps, new GeneralSettings { RadioId = 3217632, Callsign = "TEST" });
        var profile = BuildProfile.ColoradoDefault();
        profile.RxTone = policy;
        return builder.Build(ToneRepeaters(), profile, new GmrsPolicy(false, null)).Codeplug;
    }

    private static AnalogChannel Analog(Codeplug plug, string callsign) =>
        plug.Channels.OfType<AnalogChannel>().First(c => c.Name.StartsWith(callsign, StringComparison.Ordinal));

    [Fact]
    public void Rx_tone_defaults_to_carrier_squelch()
    {
        Assert.Equal(RxTonePolicy.None, BuildProfile.ColoradoDefault().RxTone);

        var plug = BuildTones(RxTonePolicy.None);
        Assert.Equal(SelectiveCall.None, Analog(plug, "W0DIFF").RxTone);
        Assert.Equal(SelectiveCall.None, Analog(plug, "W0NONE").RxTone);
        Assert.Equal(SelectiveCall.Ctcss(88.5m), Analog(plug, "W0DIFF").TxTone);   // TX unaffected
    }

    [Fact]
    public void Rx_tone_downlink_uses_the_published_downlink_never_the_uplink()
    {
        var plug = BuildTones(RxTonePolicy.Downlink);

        // The distinction that matters: this repeater's downlink differs from its uplink.
        Assert.Equal(SelectiveCall.Ctcss(123.0m), Analog(plug, "W0DIFF").RxTone);
        Assert.Equal(SelectiveCall.Ctcss(88.5m), Analog(plug, "W0DIFF").TxTone);

        // No published downlink: carrier squelch, rather than guessing the uplink and
        // leaving the channel deaf.
        Assert.Equal(SelectiveCall.None, Analog(plug, "W0NONE").RxTone);
        Assert.Equal(SelectiveCall.Ctcss(100.0m), Analog(plug, "W0NONE").TxTone);
    }

    // ------------------------------------------------------------ zone splitting

    /// <summary>Two repeaters in one town, each with enough talkgroups to force a split.</summary>
    private static List<Repeater> CrowdedTown(int repeaters = 2)
    {
        var list = new List<Repeater>();
        foreach (var (call, mhz) in Enumerable.Range(0, repeaters)
                     .Select(i => ($"W0{(char)('A' + i)}{(char)('A' + i)}{(char)('A' + i)}", 448.100m + 0.1m * i)))
            list.Add(new Repeater
            {
                Callsign = call, Output = Frequency.FromMHz(mhz),
                Input = Frequency.FromMHz(mhz - 5m), Mode = RepeaterMode.Dmr, ColorCode = 1,
                City = "Fort Collins", Lat = 40.57, Lon = -105.09, DistanceKm = 5,
            });
        return list;
    }

    private static Codeplug BuildCrowded(int maxPerZone) => BuildCrowdedResult(maxPerZone).Codeplug;

    private static BuildResult BuildCrowdedResult(int maxPerZone)
    {
        var caps = Caps with { MaxChannelsPerZone = maxPerZone };
        var builder = new CodeplugBuilder(caps, new GeneralSettings { RadioId = 3217632, Callsign = "T" });
        return builder.Build(CrowdedTown(), BuildProfile.ColoradoDefault(), new GmrsPolicy(false, null));
    }

    /// <summary>
    /// A split leaves a valid plug with a zone list nobody asked for. It used to be one note
    /// among dozens about skipped repeaters; it is a warning now, and says by how much the
    /// town overshot, because that is what tells the operator which knob to turn.
    /// </summary>
    [Fact]
    public void A_split_zone_is_a_warning_that_says_how_far_over_it_was()
    {
        var result = BuildCrowdedResult(maxPerZone: 10);
        int channels = result.Codeplug.Zones
            .Where(z => z.Name.StartsWith("Fort", StringComparison.Ordinal)).Sum(z => z.ChannelNames.Count);

        // (At ten a zone the fixed GMRS zone splits as well; this is about the town.)
        var warning = Assert.Single(result.Warnings, w => w.Contains("'Fort Collins'", StringComparison.Ordinal));
        Assert.Contains($"zone 'Fort Collins' has {channels} channels, {channels - 10} more than the 10", warning);
        Assert.Contains("W0AAA", warning);
        Assert.Contains("W0BBB", warning);
        Assert.Contains("maxTalkgroupsPerRepeater", warning);
        Assert.DoesNotContain(result.Notes, n => n.Contains("split by repeater", StringComparison.Ordinal));
    }

    [Fact]
    public void A_build_in_which_every_zone_fits_warns_of_nothing()
    {
        Assert.Empty(BuildCrowdedResult(maxPerZone: 64).Warnings);
    }

    [Fact]
    public void Towns_combined_to_fit_the_radios_zone_count_are_a_warning_too()
    {
        var towns = new[] { "Akron", "Boulder", "Denver", "Golden", "Lyons", "Vail" }
            .Select((city, i) => new Repeater
            {
                Callsign = $"W0{(char)('A' + i)}Z", Output = Frequency.FromMHz(448.100m + 0.1m * i),
                Input = Frequency.FromMHz(443.100m + 0.1m * i), Mode = RepeaterMode.Dmr, ColorCode = 1,
                City = city, Lat = 40.57, Lon = -105.09, DistanceKm = 5 + i,
            }).ToList();
        var settings = new GeneralSettings { RadioId = 3217632, Callsign = "T" };
        var roomy = new CodeplugBuilder(Caps, settings)
            .Build(towns, BuildProfile.ColoradoDefault(), new GmrsPolicy(false, null));
        Assert.Empty(roomy.Warnings);

        // Two zones fewer than the plug wants: some towns have to share.
        var tight = Caps with { MaxZones = roomy.Codeplug.Zones.Count - 2 };
        var result = new CodeplugBuilder(tight, settings)
            .Build(towns, BuildProfile.ColoradoDefault(), new GmrsPolicy(false, null));

        Assert.Equal(tight.MaxZones, result.Codeplug.Zones.Count);
        var warning = Assert.Single(result.Warnings);
        Assert.Contains($"this radio holds {tight.MaxZones} zones; 6 place zones were combined into 4", warning);
        Assert.Empty(CodeplugValidator.Validate(result.Codeplug, tight));
    }

    /// <summary>
    /// A wide radius reaches the second user of a frequency pair. Where the radio could not
    /// tell the two apart, the far one shares the near one's channel; where only the color
    /// code differs they are two channels, and the build must not call them duplicates.
    /// </summary>
    [Fact]
    public void Co_channel_repeaters_share_a_channel_only_when_the_radio_could_not_tell_them_apart()
    {
        static Repeater Dmr(string call, string city, int colorCode, double km) => new()
        {
            Callsign = call, Output = Frequency.FromMHz(446.7625m), Input = Frequency.FromMHz(441.7625m),
            Mode = RepeaterMode.Dmr, ColorCode = colorCode, City = city, Lat = 40.57, Lon = -105.09, DistanceKm = km,
        };
        var repeaters = new List<Repeater>
        {
            Dmr("W0NEAR", "Fort Collins", 8, 5),
            Dmr("K7FAR", "Fairplay", 7, 167),        // same pair, another color code: its own channels
            Dmr("N0TWIN", "Fairplay", 7, 180),       // the same machine under a second callsign
            Rep("KE0SJ", 447.625m, 442.625m), Rep("KD0MDP", 447.625m, 442.625m),
        };
        repeaters[3].City = "Lochbuie"; repeaters[4].City = "Falcon";
        repeaters[3].UplinkTone = repeaters[4].UplinkTone = SelectiveCall.Ctcss(100.0m);

        var result = new CodeplugBuilder(Caps, new GeneralSettings { RadioId = 3217632, Callsign = "T" })
            .Build(repeaters, BuildProfile.ColoradoDefault(), new GmrsPolicy(false, null));
        var plug = result.Codeplug;

        Assert.Empty(CodeplugValidator.Validate(plug, Caps));
        Assert.Contains(plug.Channels, c => c.Name.StartsWith("W0NEAR", StringComparison.Ordinal));
        Assert.Contains(plug.Channels, c => c.Name.StartsWith("K7FAR", StringComparison.Ordinal));
        Assert.DoesNotContain(plug.Channels, c => c.Name.StartsWith("N0TWIN", StringComparison.Ordinal));
        Assert.DoesNotContain(plug.Channels, c => c.Name.StartsWith("KD0MDP", StringComparison.Ordinal));

        // The far town still has a zone, and what it lists is the channel that exists.
        Assert.Contains("KE0SJ", plug.Zones.Single(z => z.Name == "Falcon").ChannelNames);
        Assert.Single(result.Notes, n => n.StartsWith("N0TWIN", StringComparison.Ordinal) && n.Contains("K7FAR"));
        Assert.Single(result.Notes, n => n.StartsWith("KD0MDP", StringComparison.Ordinal) && n.Contains("KE0SJ"));
    }

    [Fact]
    public void A_town_that_fits_stays_one_zone()
    {
        var plug = BuildCrowded(maxPerZone: 64);
        Assert.Single(plug.Zones, z => z.Name.StartsWith("Fort", StringComparison.Ordinal));
    }

    [Fact]
    public void An_over_large_zone_splits_by_repeater_and_never_cuts_one_across_zones()
    {
        // Small enough that one repeater's talkgroups fit but two do not.
        var plug = BuildCrowded(maxPerZone: 10);
        var parts = plug.Zones.Where(z => z.Name.StartsWith("Fort", StringComparison.Ordinal)).ToList();
        Assert.True(parts.Count >= 2, "expected the town to split");

        foreach (var part in parts)
            Assert.True(part.ChannelNames.Count <= 10, $"{part.Name} exceeds the zone limit");

        // Every channel of a given repeater lands in exactly one part.
        foreach (var call in new[] { "W0AAA", "W0BBB" })
        {
            Assert.Single(parts, p => p.ChannelNames.Any(n => n.StartsWith(call, StringComparison.Ordinal)));
        }

        // Parts are named for the repeater they start at, sharing one prefix so they sort
        // together, and each name fits the radio's 16-character field.
        Assert.All(parts, p => Assert.True(p.Name.Length <= 16, p.Name));
        Assert.Contains(parts, p => p.Name.EndsWith("W0AAA", StringComparison.Ordinal));
        Assert.Contains(parts, p => p.Name.EndsWith("W0BBB", StringComparison.Ordinal));
        var prefixes = parts.Select(p => p.Name[..p.Name.LastIndexOf(' ')]).Distinct();
        Assert.Single(prefixes);
    }

}
