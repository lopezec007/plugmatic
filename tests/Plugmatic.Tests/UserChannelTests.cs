using Plugmatic.Core.Build;
using Plugmatic.Core.Model;
using Plugmatic.Core.Validation;
using Plugmatic.Radios.D878uv.Format;
using Plugmatic.Radios.Dm32uv.Format;
using Plugmatic.Radios.Uv5r.Format;

namespace Plugmatic.Tests;

/// <summary>Parsing and phase-1 (radio-independent) validation of user channel files.</summary>
public class UserChannelParseTests
{
    private static readonly string[] Known = ["d878uv", "dm32uv", "uv5r"];

    private static UserChannelSet Load(string yaml) => UserChannelSet.LoadText(yaml, Known, "test.yaml");

    private static List<string> Errors(string yaml)
    {
        UserChannelSet.TryLoad([], Known, out _);       // keep the no-file path exercised
        try { UserChannelSet.LoadText(yaml, Known, "test.yaml"); return []; }
        catch (UserChannelException e) { return [.. e.Errors]; }
    }

    private static void AssertError(string yaml, string fragment)
    {
        var errors = Errors(yaml);
        Assert.True(errors.Any(e => e.Contains(fragment, StringComparison.OrdinalIgnoreCase)),
            $"expected an error containing '{fragment}', got:\n  " + string.Join("\n  ", errors));
    }

    private const string Minimal = """
        channels:
          - name: Simplex
            rx: 146.520
            radios: [all]
        """;

    [Fact]
    public void Minimal_channel_parses_with_documented_defaults()
    {
        var c = Load(Minimal).Channels.Single();
        Assert.Equal("Simplex", c.Name);
        Assert.Equal(Frequency.FromMHz(146.520m), c.Rx);
        Assert.Equal(c.Rx, c.Tx);                       // tx defaults to rx
        Assert.True(c.TxEnabled);                       // transmit on by default
        Assert.True(c.WideBandwidth);
        Assert.Equal(3, c.Squelch);
        Assert.Null(c.Power);                           // "whatever this radio calls High"
        Assert.False(c.IsDigital);
        Assert.Equal(SelectiveCall.None, c.RxTone);
        Assert.Equal(SelectiveCall.None, c.TxTone);
    }

    [Fact]
    public void Name_is_required()
        => AssertError("channels: [{ rx: 146.520, radios: [all] }]", "'name' is required");

    [Fact]
    public void Rx_is_required()
        => AssertError("channels: [{ name: Simplex, radios: [all] }]", "'rx' is required");

    [Fact]
    public void Radios_is_required_and_names_what_it_would_accept()
    {
        AssertError("channels: [{ name: Simplex, rx: 146.520 }]", "'radios' is required");
        AssertError("channels: [{ name: Simplex, rx: 146.520 }]", "d878uv, dm32uv, uv5r");
    }

    [Fact]
    public void Unknown_keys_are_rejected_rather_than_ignored()
    {
        // A misspelled key that is quietly dropped leaves a channel that is wrong in a way
        // nothing reports; the profile loader ignores unknown keys, this one must not.
        AssertError("""
            channels:
              - name: Simplex
                frequency: 146.520
                radios: [all]
            """, "frequency");
    }

    [Fact]
    public void Offset_sets_the_transmit_frequency()
    {
        var c = Load("""
            channels:
              - name: Rptr
                rx: 447.775
                offset: -5 MHz
                radios: [all]
            """).Channels.Single();
        Assert.Equal(Frequency.FromMHz(442.775m), c.Tx);
    }

    [Theory]
    [InlineData("-600 kHz", 145.150)]
    [InlineData("-0.600", 145.150)]
    [InlineData("+5", 150.750)]
    [InlineData("-600000 Hz", 145.150)]
    public void Offsets_accept_units_and_signs(string offset, double expectedMHz)
    {
        var c = Load($"""
            channels:
              - name: Rptr
                rx: 145.750
                offset: "{offset}"
                radios: [all]
            """).Channels.Single();
        Assert.Equal(Frequency.FromMHz((decimal)expectedMHz), c.Tx);
    }

    [Fact]
    public void Tx_and_offset_may_both_be_given_when_they_agree()
    {
        var c = Load("""
            channels:
              - name: Rptr
                rx: 447.775
                tx: 442.775
                offset: -5 MHz
                radios: [all]
            """).Channels.Single();
        Assert.Equal(Frequency.FromMHz(442.775m), c.Tx);
    }

    [Fact]
    public void Tx_and_offset_that_disagree_are_an_error_that_shows_both()
    {
        var errors = Errors("""
            channels:
              - name: Rptr
                rx: 447.775
                tx: 442.775
                offset: -600 kHz
                radios: [all]
            """);
        var e = Assert.Single(errors);
        Assert.Contains("disagree", e);
        Assert.Contains("442.775000", e);          // what tx says
        Assert.Contains("447.175000", e);          // what the offset implies
        Assert.Contains("-5", e);                  // the offset that would have been right
    }

    // ---------------------------------------------------------------- tones

    [Fact]
    public void Tone_shorthand_reads_ctcss_and_dcs()
    {
        var c = Load("""
            channels:
              - name: Rptr
                rx: 447.775
                txTone: "100.0"
                rxTone: D023N
                radios: [all]
            """).Channels.Single();
        Assert.Equal(SelectiveCall.Ctcss(100.0m), c.TxTone);
        Assert.Equal(ToneKind.Dcs, c.RxTone.Kind);
        Assert.Equal("D023N", c.RxTone.ToString());
    }

    [Fact]
    public void Tone_block_reads_type_and_value_separately()
    {
        var c = Load("""
            channels:
              - name: Rptr
                rx: 447.775
                tone:
                  tx: { type: ctcss, tone: 103.5 }
                  rx: { type: dcs, tone: "023", polarity: normal }
                radios: [all]
            """).Channels.Single();
        Assert.Equal(SelectiveCall.Ctcss(103.5m), c.TxTone);
        Assert.Equal("D023N", c.RxTone.ToString());
    }

    [Fact]
    public void Ctcss_type_with_a_dcs_value_is_named_as_such()
        => AssertError("""
            channels:
              - name: Rptr
                rx: 447.775
                tone: { tx: { type: ctcss, tone: D023N } }
                radios: [all]
            """, "type is 'ctcss' but 'D023N' is a DCS code");

    [Fact]
    public void Dcs_type_with_a_ctcss_value_is_named_as_such()
        => AssertError("""
            channels:
              - name: Rptr
                rx: 447.775
                tone: { tx: { type: dcs, tone: 100.0 } }
                radios: [all]
            """, "type is 'dcs' but '100.0' is not a DCS code");

    [Fact]
    public void A_tone_that_no_radio_offers_is_rejected_with_the_nearest_one()
        => AssertError("""
            channels:
              - name: Rptr
                rx: 447.775
                txTone: "101.0"
                radios: [all]
            """, "closest is 100.0");

    [Fact]
    public void Dcs_codes_are_octal_so_eight_and_nine_cannot_appear()
        => AssertError("""
            channels:
              - name: Rptr
                rx: 447.775
                tone: { tx: { type: dcs, tone: "089" } }
                radios: [all]
            """, "octal");

    [Fact]
    public void A_dcs_code_outside_the_standard_list_is_rejected()
        => AssertError("""
            channels:
              - name: Rptr
                rx: 447.775
                tone: { tx: { type: dcs, tone: "024" } }
                radios: [all]
            """, "not a standard DCS code");

    [Fact]
    public void Type_without_a_tone_and_tone_without_a_type_are_both_errors()
    {
        AssertError("""
            channels:
              - name: A
                rx: 447.775
                tone: { tx: { type: ctcss } }
                radios: [all]
            """, "without a 'tone'");
        AssertError("""
            channels:
              - name: A
                rx: 447.775
                tone: { tx: { tone: 100.0 } }
                radios: [all]
            """, "without a 'type'");
    }

    [Fact]
    public void Polarity_is_a_dcs_notion_only()
        => AssertError("""
            channels:
              - name: A
                rx: 447.775
                tone: { tx: { type: ctcss, tone: 100.0, polarity: inverted } }
                radios: [all]
            """, "applies only to DCS");

    [Fact]
    public void A_dcs_suffix_contradicting_polarity_is_an_error()
        => AssertError("""
            channels:
              - name: A
                rx: 447.775
                tone: { tx: { type: dcs, tone: D023I, polarity: normal } }
                radios: [all]
            """, "says inverted but polarity says normal");

    [Fact]
    public void The_block_and_the_shorthand_cannot_both_set_one_direction()
        => AssertError("""
            channels:
              - name: A
                rx: 447.775
                txTone: "100.0"
                tone: { tx: { type: ctcss, tone: 103.5 } }
                radios: [all]
            """, "use one");

    [Fact]
    public void Type_none_with_a_value_is_a_contradiction()
        => AssertError("""
            channels:
              - name: A
                rx: 447.775
                tone: { tx: { type: none, tone: 100.0 } }
                radios: [all]
            """, "type is 'none' but a tone");

    // ---------------------------------------------------------------- DMR

    [Fact]
    public void A_complete_dmr_block_parses()
    {
        var c = Load("""
            channels:
              - name: Rptr TG
                rx: 447.325
                offset: -5 MHz
                dmr:
                  colorCode: 3
                  timeSlot: 2
                  talkgroup: { name: Colorado, id: 3108, type: group }
                radios: [d878uv]
            """).Channels.Single();
        Assert.True(c.IsDigital);
        Assert.Equal(3, c.ColorCode);
        Assert.Equal(TimeSlot.TS2, c.TimeSlot);
        Assert.Equal("Colorado", c.TalkgroupName);
        Assert.Equal(3108u, c.TalkgroupId);
        Assert.Equal(CallType.Group, c.TalkgroupType);
    }

    [Theory]
    [InlineData("colorCode", "'dmr.colorCode' is required")]
    [InlineData("timeSlot", "'dmr.timeSlot' is required")]
    public void Every_dmr_field_is_required_once_the_block_exists(string drop, string expected)
    {
        var lines = """
            channels:
              - name: Rptr TG
                rx: 447.325
                dmr:
                  colorCode: 3
                  timeSlot: 2
                  talkgroup: { name: Colorado, id: 3108 }
                radios: [d878uv]
            """.Split('\n').Where(l => !l.TrimStart().StartsWith(drop + ":"));
        AssertError(string.Join("\n", lines), expected);
    }

    [Fact]
    public void A_talkgroup_needs_both_a_name_and_an_id()
    {
        AssertError("""
            channels:
              - name: T
                rx: 447.325
                dmr: { colorCode: 1, timeSlot: 1, talkgroup: { name: Colorado } }
                radios: [d878uv]
            """, "'dmr.talkgroup.id' is required");
        AssertError("""
            channels:
              - name: T
                rx: 447.325
                dmr: { colorCode: 1, timeSlot: 1, talkgroup: { id: 3108 } }
                radios: [d878uv]
            """, "'dmr.talkgroup.name' is required");
    }

    [Fact]
    public void Talkgroup_ids_are_twenty_four_bit()
        => AssertError("""
            channels:
              - name: T
                rx: 447.325
                dmr: { colorCode: 1, timeSlot: 1, talkgroup: { name: Big, id: 99999999 } }
                radios: [d878uv]
            """, "24-bit");

    [Theory]
    [InlineData("colorCode: 16", "outside 0-15")]
    [InlineData("timeSlot: 3", "must be 1 or 2")]
    public void Dmr_fields_are_range_checked(string bad, string expected)
        => AssertError($$"""
            channels:
              - name: T
                rx: 447.325
                dmr: { {{bad}}, colorCode: 1, timeSlot: 1, talkgroup: { name: A, id: 1 } }
                radios: [d878uv]
            """.Replace("{ colorCode: 16, colorCode: 1", "{ colorCode: 16")
               .Replace("{ timeSlot: 3, colorCode: 1, timeSlot: 1", "{ timeSlot: 3, colorCode: 1"),
            expected);

    [Fact]
    public void Analog_tones_do_not_belong_on_a_dmr_channel()
        => AssertError("""
            channels:
              - name: T
                rx: 447.325
                txTone: "100.0"
                dmr: { colorCode: 1, timeSlot: 1, talkgroup: { name: A, id: 1 } }
                radios: [d878uv]
            """, "do not apply to a DMR channel");

    [Fact]
    public void A_dmr_channel_may_be_called_narrow_but_never_wide()
    {
        // DMR is always 12.5 kHz. Saying so is redundant, not wrong, and there is no reason
        // to reject a true statement; "wide" is a false one.
        AssertError("""
            channels:
              - name: T
                rx: 447.325
                bandwidth: wide
                dmr: { colorCode: 1, timeSlot: 1, talkgroup: { name: A, id: 1 } }
                radios: [d878uv]
            """, "DMR is always 12.5 kHz");
        Assert.Empty(Errors("""
            channels:
              - name: T
                rx: 447.325
                bandwidth: narrow
                dmr: { colorCode: 1, timeSlot: 1, talkgroup: { name: A, id: 1 } }
                radios: [d878uv]
            """));
    }

    // ---------------------------------------------------------------- misc fields

    [Theory]
    [InlineData("wide", true)]
    [InlineData("narrow", false)]
    [InlineData("25", true)]
    [InlineData("12.5 kHz", false)]
    public void Bandwidth_accepts_words_and_numbers(string text, bool wide)
    {
        var c = Load($"""
            channels:
              - name: A
                rx: 146.520
                bandwidth: "{text}"
                radios: [all]
            """).Channels.Single();
        Assert.Equal(wide, c.WideBandwidth);
    }

    [Fact]
    public void A_radio_this_build_cannot_program_is_a_warning_not_an_error()
    {
        // The file may legitimately describe a radio you own and plugmatic cannot program
        // yet; those channels wait for support rather than blocking every other radio.
        var set = Load("""
            channels:
              - name: A
                rx: 146.520
                radios: [thd75a]
              - name: B
                rx: 146.540
                radios: [thd75a]
            """);
        Assert.Equal(2, set.Count);
        var w = Assert.Single(set.Warnings);          // once per model, not once per channel
        Assert.Contains("No support for radio 'thd75a' yet", w);
        Assert.Contains("no codec or protocol", w);
        Assert.Contains("2 channel(s)", w);
        Assert.Empty(set.For("uv5r"));
    }

    [Fact]
    public void Duplicate_names_across_the_set_are_rejected()
        => AssertError("""
            channels:
              - name: Same
                rx: 146.520
                radios: [all]
              - name: same
                rx: 146.540
                radios: [all]
            """, "duplicate channel name");

    [Fact]
    public void Squelch_and_power_and_admit_are_range_checked()
    {
        AssertError("""
            channels: [{ name: A, rx: 146.52, squelch: 99, radios: [all] }]
            """, "outside 0-15");
        AssertError("""
            channels: [{ name: A, rx: 146.52, power: enormous, radios: [all] }]
            """, "'power' 'enormous' is not one of");
        AssertError("""
            channels: [{ name: A, rx: 146.52, admit: whenever, radios: [all] }]
            """, "'admit' 'whenever' is not one of");
    }

    [Fact]
    public void A_bad_frequency_is_reported_with_the_text_that_was_typed()
        => AssertError("""
            channels: [{ name: A, rx: one-forty-six, radios: [all] }]
            """, "'one-forty-six' is not a number");
}

/// <summary>Phase 2: the checks whose answer depends on which radio is being programmed.</summary>
public class UserChannelRadioTests
{
    private static readonly string[] Known = ["d878uv", "dm32uv", "uv5r", "wide-rx"];
    private static readonly RadioCapabilities D878 = D878uvCodec.Instance.Capabilities;
    private static readonly RadioCapabilities Dm32 = Dm32uvCodec.Instance.Capabilities;
    private static readonly RadioCapabilities Uv5r = Uv5rCodec.Instance.Capabilities;

    private static UserChannelSet Load(string yaml) => UserChannelSet.LoadText(yaml, Known, "test.yaml");

    private static void AssertError(string yaml, RadioCapabilities caps, string fragment)
    {
        var errors = Load(yaml).Validate(caps).Errors;
        Assert.True(errors.Any(e => e.Contains(fragment, StringComparison.OrdinalIgnoreCase)),
            $"expected an error containing '{fragment}', got:\n  " + string.Join("\n  ", errors));
    }

    private static void AssertWarning(string yaml, RadioCapabilities caps, string fragment)
    {
        var check = Load(yaml).Validate(caps);
        Assert.True(check.Ok, "expected a warning, not an error: " + string.Join("; ", check.Errors));
        Assert.True(check.Warnings.Any(w => w.Contains(fragment, StringComparison.OrdinalIgnoreCase)),
            $"expected a warning containing '{fragment}', got:\n  " + string.Join("\n  ", check.Warnings));
    }

    [Fact]
    public void A_name_too_wide_for_the_display_is_an_error_not_a_truncation()
        => AssertError("""
            channels: [{ name: Home Simplex, rx: 146.52, radios: [all] }]
            """, Uv5r, "add a 'shortName' of at most 7");

    [Fact]
    public void A_short_name_rescues_it_and_only_where_it_is_needed()
    {
        var set = Load("""
            channels: [{ name: Home Simplex, shortName: HOME, rx: 146.52, radios: [all], zone: Z }]
            """);
        Assert.Empty(set.Validate(Uv5r).Errors);
        Assert.Empty(set.Validate(D878).Errors);
        var c = set.Channels.Single();
        Assert.Equal("HOME", c.NameFor(Uv5r.MaxNameLength));           // narrow display
        Assert.Equal("Home Simplex", c.NameFor(D878.MaxNameLength));   // wide one keeps the full name
    }

    // `radios: [all]` means "every radio that can". A radio that cannot is skipped with a
    // warning — that is the entire point of writing `all` instead of a list.
    [Fact]
    public void Out_of_band_on_an_all_radios_channel_is_a_warning_and_a_skip()
    {
        AssertWarning("""
            channels: [{ name: Six Metre, rx: 52.525, radios: [all], zone: Z }]
            """, D878, "outside its range (136-174, 400-480 MHz)");
        Assert.Empty(Load("""
            channels: [{ name: Six Metre, rx: 52.525, radios: [all], zone: Z }]
            """).Buildable(D878));
    }

    // Naming a radio outright means you meant that radio, so one it cannot carry is a
    // mistake in the file rather than a radio that cannot come along.
    [Fact]
    public void Out_of_band_on_an_explicitly_named_radio_is_an_error()
        => AssertError("""
            channels: [{ name: Six Metre, rx: 52.525, radios: [d878uv], zone: Z }]
            """, D878, "this channel names d878uv, but RX 52.525000 MHz is outside its range");

    [Fact]
    public void Out_of_band_transmit_suggests_the_receive_only_escape_hatch()
    {
        // Every radio here receives exactly where it transmits, so reaching this message
        // needs one that listens wider — which is what RxBands exists for.
        var wideRx = D878 with
        {
            Model = "wide-rx",
            RxBands = [new BandRange(Frequency.FromMHz(108m), Frequency.FromMHz(520m))],
        };
        var errors = Load("""
            channels: [{ name: Airband, rx: 121.5, modulation: am, radios: [wide-rx], zone: Z }]
            """).Validate(wideRx).Errors;
        Assert.Contains(errors, e => e.Contains("set 'txEnabled: false'"));

        // ...and with transmit off it is a perfectly good listening channel.
        Assert.Empty(Load("""
            channels: [{ name: Airband, rx: 121.5, modulation: am, txEnabled: false,
                         radios: [wide-rx], zone: Z }]
            """).Validate(wideRx with { Modes = [EmissionMode.Fm, EmissionMode.Am] }).Errors);
    }

    [Fact]
    public void A_receive_only_channel_is_not_held_to_the_transmit_bands()
    {
        // NOAA at 162 MHz is in band, but the principle is the point: a channel that never
        // keys up is judged on where it listens.
        var set = Load("""
            channels: [{ name: WX, rx: 162.55, txEnabled: false, radios: [all], zone: Z }]
            """);
        Assert.Empty(set.Validate(D878).Errors);
    }

    [Fact]
    public void A_power_step_the_radio_lacks_is_clamped_with_a_warning_not_refused()
    {
        // Power is the one incompatibility with a sensible fallback: the operator asked for
        // as much (or as little) as possible, and the nearest step is what they meant.
        AssertWarning("""
            channels: [{ name: A, rx: 146.52, power: turbo, radios: [all], zone: Z }]
            """, Dm32, "has no 'turbo' power step; using 'high'");
        AssertWarning("""
            channels: [{ name: A, rx: 146.52, power: extralow, radios: [all], zone: Z }]
            """, Uv5r, "has no 'extralow' power step; using 'low'");
        // The channel is still built, at the clamped level.
        var ch = UserChannelSet.Materialise(
            Load("""
                channels: [{ name: A, rx: 146.52, power: extralow, radios: [all], zone: Z }]
                """).Channels[0], Uv5r, null);
        Assert.Equal(PowerLevel.Low, ch.Power);

        Assert.Empty(Load("""
            channels: [{ name: A, rx: 146.52, power: turbo, radios: [all], zone: Z }]
            """).Validate(D878).Errors);
    }

    [Fact]
    public void A_dmr_channel_cannot_go_on_an_analog_only_radio()
    {
        AssertWarning("""
            channels:
              - name: TG
                rx: 447.325
                dmr: { colorCode: 1, timeSlot: 1, talkgroup: { name: A, id: 1 } }
                radios: [all]
            """, Uv5r, "analog-only");
        AssertError("""
            channels:
              - name: TG
                rx: 447.325
                dmr: { colorCode: 1, timeSlot: 1, talkgroup: { name: A, id: 1 } }
                radios: [uv5r]
            """, Uv5r, "this channel names uv5r");
    }

    [Fact]
    public void A_zone_is_required_where_zones_are_how_you_reach_a_channel()
    {
        AssertError("""
            channels: [{ name: A, rx: 146.52, radios: [all] }]
            """, D878, "'zone' is required on d878uv");
        // The UV-5R has no zone concept, so it neither needs one nor cares how wide it is.
        Assert.Empty(Load("""
            channels: [{ name: A, rx: 146.52, radios: [all] }]
            """).Validate(Uv5r).Errors);
        Assert.Empty(Load("""
            channels: [{ name: A, rx: 146.52, radios: [all], zone: A Very Long Zone Name }]
            """).Validate(Uv5r).Errors);
    }

    [Fact]
    public void Inverted_dcs_is_refused_where_the_format_cannot_hold_it()
    {
        AssertWarning("""
            channels: [{ name: A, rx: 146.52, txTone: D023I, radios: [all] }]
            """, Uv5r, "no representation for an inverted DCS code");
        Assert.Empty(Load("""
            channels: [{ name: A, rx: 146.52, txTone: D023I, radios: [all], zone: Z }]
            """).Validate(D878).Errors);
    }

    [Fact]
    public void The_gmrs_power_classes_apply_to_hand_written_channels_too()
    {
        // Turbo on a 462 interstitial is a 7 W transmission in a 5 W class.
        AssertError("""
            channels: [{ name: A, rx: 462.5625, power: turbo, radios: [d878uv], zone: Z }]
            """, D878, "D9 violation");
        // ...and a 467 interstitial is capped harder still.
        AssertError("""
            channels: [{ name: A, rx: 467.5625, power: high, radios: [d878uv], zone: Z }]
            """, D878, "D9 violation");
        // NOAA never transmits, whoever wrote the channel.
        AssertError("""
            channels: [{ name: A, rx: 162.55, radios: [d878uv], zone: Z }]
            """, D878, "I4 violation");
    }

    [Fact]
    public void Only_the_channels_targeting_this_radio_are_checked()
    {
        // 12 characters: fits the AnyTone's 16-wide display, not the UV-5R's 7 — and the
        // UV-5R must not complain about a channel that was never addressed to it.
        var set = Load("""
            channels:
              - name: Fort Collins
                rx: 146.52
                radios: [d878uv]
                zone: Z
            """);
        Assert.Empty(set.Validate(Uv5r).Errors);       // not addressed to it
        Assert.Empty(set.Validate(D878).Errors);
        Assert.Empty(set.For("uv5r"));
        Assert.Single(set.For("d878uv"));
    }

    [Fact]
    public void Materialise_clamps_power_and_honours_transmit_enable()
    {
        var set = Load("""
            channels:
              - name: A
                rx: 146.52
                txEnabled: false
                radios: [all]
              - name: B
                rx: 146.54
                radios: [all]
            """);
        var a = UserChannelSet.Materialise(set.Channels[0], Uv5r, null);
        Assert.Equal(TxPermit.Inhibited, a.TxPermit);
        var b = UserChannelSet.Materialise(set.Channels[1], Uv5r, null);
        Assert.Equal(TxPermit.Allowed, b.TxPermit);
        Assert.Equal(PowerLevel.High, b.Power);          // the default, as this radio spells it
    }
}

/// <summary>How user channels merge into a generated plug. [spec §6.3.6]</summary>
public class UserChannelMergeTests
{
    private static readonly string[] Known = ["d878uv", "dm32uv", "uv5r"];
    private static readonly RadioCapabilities Dm32 = Dm32uvCodec.Instance.Capabilities;
    private static readonly RadioCapabilities Uv5r = Uv5rCodec.Instance.Capabilities;

    private static List<Repeater> Repeaters() =>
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
    ];

    private static BuildResult Build(string yaml, RadioCapabilities? caps = null, bool gmrsTx = true)
    {
        caps ??= Dm32;
        var set = UserChannelSet.LoadText(yaml, Known, "test.yaml");
        Assert.Empty(set.Validate(caps).Errors);
        var builder = new CodeplugBuilder(caps, new GeneralSettings { RadioId = 3217632, Callsign = "TEST" });
        return builder.Build(Repeaters(), BuildProfile.ColoradoDefault(),
                             new GmrsPolicy(gmrsTx, "2026-08-01T00:00:00Z"), set);
    }

    [Fact]
    public void A_channel_naming_an_existing_zone_joins_it_rather_than_making_a_second_one()
    {
        // The case that motivated this: a personal GMRS channel with its own tones, wanted in
        // the same GMRS zone as the standard tone-free ones.
        var plug = Build("""
            channels:
              - name: Work 5
                rx: 462.6625
                txTone: D023N
                rxTone: D023N
                radios: [all]
                zone: GMRS
            """).Codeplug;

        var gmrs = Assert.Single(plug.Zones, z => z.Name == "GMRS");
        Assert.Contains("Work 5", gmrs.ChannelNames);
        Assert.Contains("GMRS 1", gmrs.ChannelNames);
        Assert.Contains("GMRS 22", gmrs.ChannelNames);
    }

    [Fact]
    public void Zone_matching_ignores_case_so_gmrs_is_the_GMRS_zone()
    {
        var plug = Build("""
            channels:
              - name: Work 5
                rx: 462.6625
                txTone: D023N
                radios: [all]
                zone: gmrs
            """).Codeplug;

        var gmrs = Assert.Single(plug.Zones, z => z.Name.Equals("GMRS", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("GMRS", gmrs.Name);          // canonical spelling survives
        Assert.Contains("Work 5", gmrs.ChannelNames);
    }

    [Fact]
    public void A_channel_can_join_a_generated_city_zone()
    {
        var plug = Build("""
            channels:
              - name: FC Simplex
                rx: 146.520
                radios: [all]
                zone: Fort Collins
            """).Codeplug;

        var fc = Assert.Single(plug.Zones, z => z.Name == "Fort Collins");
        Assert.Contains("FC Simplex", fc.ChannelNames);
        Assert.Contains("W0UPS", fc.ChannelNames);        // the generated repeater is still there
    }

    [Fact]
    public void A_zone_of_your_own_sorts_ahead_of_GMRS_and_the_towns()
    {
        var plug = Build("""
            channels:
              - name: Family
                rx: 146.550
                radios: [all]
                zone: Personal
            """).Codeplug;

        var order = plug.Zones.Select(z => z.Name).ToList();
        Assert.Equal("Personal", order[0]);
        Assert.Equal("Ham Calling", order[1]);
        Assert.Equal("GMRS", order[2]);
        Assert.True(order.IndexOf("Personal") < order.IndexOf("Fort Collins"));
        Assert.Equal("NOAA WX", order[^1]);
    }

    [Fact]
    public void Your_channels_take_the_first_memory_slots()
    {
        var plug = Build("""
            channels:
              - name: Mine A
                rx: 146.550
                radios: [all]
                zone: Personal
              - name: Mine B
                rx: 146.560
                radios: [all]
                zone: Personal
            """).Codeplug;

        Assert.Equal("Mine A", plug.Channels[0].Name);
        Assert.Equal("Mine B", plug.Channels[1].Name);
    }

    [Fact]
    public void Your_name_wins_a_collision_and_the_standard_channel_says_so()
    {
        var result = Build("""
            channels:
              - name: GMRS 5
                rx: 462.6625
                txTone: D023N
                radios: [all]
                zone: GMRS
            """);
        var plug = result.Codeplug;

        // Exactly one "GMRS 5", and it is the one with the tone on it.
        var mine = Assert.Single(plug.Channels, c => c.Name == "GMRS 5");
        Assert.Equal(SelectiveCall.Parse("D023N"), ((AnalogChannel)mine).TxTone);
        Assert.Contains(result.Notes, n => n.Contains("Standard GMRS 5 not generated"));
    }

    [Fact]
    public void A_dmr_channel_reuses_the_contact_that_already_holds_its_talkgroup_id()
    {
        var result = Build("""
            channels:
              - name: My Colorado
                rx: 447.325
                offset: -5 MHz
                dmr:
                  colorCode: 1
                  timeSlot: 1
                  talkgroup: { name: CO Statewide, id: 3108 }
                radios: [all]
                zone: Personal
            """);
        var plug = result.Codeplug;

        // 3108 is the profile's "Colorado"; a second contact for the same ID would make the
        // radio's caller display depend on which one it found first.
        Assert.Single(plug.Contacts, c => c.DmrId == 3108);
        var ch = (DigitalChannel)plug.Channels.Single(c => c.Name == "My Colorado");
        Assert.Equal("Colorado", ch.TxContactName);
        Assert.Contains(result.Notes, n => n.Contains("already in the contact list as 'Colorado'"));
    }

    [Fact]
    public void A_new_talkgroup_becomes_a_new_contact_under_the_name_you_gave_it()
    {
        var plug = Build("""
            channels:
              - name: Regional
                rx: 447.325
                offset: -5 MHz
                dmr:
                  colorCode: 1
                  timeSlot: 1
                  talkgroup: { name: Rocky Mtn, id: 31088 }
                radios: [all]
                zone: Personal
            """).Codeplug;

        var contact = Assert.Single(plug.Contacts, c => c.DmrId == 31088);
        Assert.Equal("Rocky Mtn", contact.Name);
        Assert.Equal(CallType.Group, contact.Type);
    }

    [Fact]
    public void A_dmr_channel_is_dropped_with_a_note_on_an_analog_only_radio()
    {
        // `radios: [all]` includes the UV-5R; rather than refusing the whole build, the
        // channel it cannot represent is skipped and said out loud.
        var set = UserChannelSet.LoadText("""
            channels:
              - name: TG
                rx: 447.325
                dmr: { colorCode: 1, timeSlot: 1, talkgroup: { name: A, id: 3108 } }
                radios: [all]
              - name: Simplex
                rx: 146.520
                radios: [all]
            """, Known, "test.yaml");
        var builder = new CodeplugBuilder(Uv5r, new GeneralSettings());
        var result = builder.Build(Repeaters(), BuildProfile.ColoradoDefault(),
                                   new GmrsPolicy(true, "2026-08-01T00:00:00Z"), set);

        Assert.DoesNotContain(result.Codeplug.Channels, c => c.Name == "TG");
        Assert.Contains(result.Codeplug.Channels, c => c.Name == "Simplex");
        Assert.Contains(set.Validate(Uv5r).Warnings, w => w.Contains("analog-only"));
        Assert.Empty(result.Codeplug.Contacts);
    }

    [Fact]
    public void A_merged_plug_still_validates_clean()
    {
        var result = Build("""
            channels:
              - name: Work 5
                rx: 462.6625
                txTone: D023N
                radios: [all]
                zone: GMRS
              - name: FC Simplex
                rx: 146.520
                radios: [all]
                zone: Fort Collins
              - name: My Colorado
                rx: 447.325
                offset: -5 MHz
                dmr: { colorCode: 1, timeSlot: 1, talkgroup: { name: CO Statewide, id: 3108 } }
                radios: [all]
                zone: Personal
              - name: Listen Only
                rx: 156.800
                txEnabled: false
                radios: [all]
                zone: Personal
            """);
        Assert.Empty(CodeplugValidator.Validate(result.Codeplug, Dm32));
    }

    [Fact]
    public void A_channel_in_a_zone_picks_up_that_zones_scan_list()
    {
        var plug = Build("""
            channels:
              - name: Work 5
                rx: 462.6625
                txTone: D023N
                radios: [all]
                zone: GMRS
            """).Codeplug;

        var ch = plug.Channels.Single(c => c.Name == "Work 5");
        var gmrsList = plug.ScanLists.Single(s => s.Name.StartsWith("GMRS", StringComparison.Ordinal));
        Assert.Equal(gmrsList.Name, ch.ScanListName);
        Assert.Contains("Work 5", gmrsList.ChannelNames);
    }

    [Fact]
    public void Nothing_changes_when_no_channel_file_is_supplied()
    {
        var builder = new CodeplugBuilder(Dm32, new GeneralSettings { RadioId = 3217632, Callsign = "TEST" });
        var without = builder.Build(Repeaters(), BuildProfile.ColoradoDefault(),
                                    new GmrsPolicy(true, "2026-08-01T00:00:00Z"));
        var withEmpty = builder.Build(Repeaters(), BuildProfile.ColoradoDefault(),
                                      new GmrsPolicy(true, "2026-08-01T00:00:00Z"), UserChannelSet.Empty);

        Assert.Equal(without.Codeplug.Channels.Select(c => c.Name),
                     withEmpty.Codeplug.Channels.Select(c => c.Name));
        Assert.Equal(without.Codeplug.Zones.Select(z => z.Name),
                     withEmpty.Codeplug.Zones.Select(z => z.Name));
    }
}

/// <summary>
/// Ordering. A zoned radio expresses the grouping in its zone list; a radio without zones has
/// only memory position to express it with, so the same order has to appear there.
/// </summary>
public class ChannelOrderingTests
{
    private static readonly string[] Known = ["d878uv", "dm32uv", "uv5r"];
    private static readonly RadioCapabilities Dm32 = Dm32uvCodec.Instance.Capabilities;
    private static readonly RadioCapabilities Uv5r = Uv5rCodec.Instance.Capabilities;

    private static List<Repeater> Repeaters() =>
    [
        new Repeater
        {
            Callsign = "ZZ9TOP", Output = Frequency.FromMHz(145.115m), Input = Frequency.FromMHz(144.515m),
            Mode = RepeaterMode.Fm, City = "Yuma", Lat = 40.57, Lon = -105.09, DistanceKm = 5,
        },
        new Repeater
        {
            Callsign = "AA0AAA", Output = Frequency.FromMHz(146.940m), Input = Frequency.FromMHz(146.340m),
            Mode = RepeaterMode.Fm, City = "Aspen", Lat = 40.4, Lon = -105.07, DistanceKm = 40,
        },
    ];

    private static BuildResult Build(RadioCapabilities caps, string? yaml = null)
    {
        var set = yaml is null ? UserChannelSet.Empty : UserChannelSet.LoadText(yaml, Known, "test.yaml");
        Assert.Empty(set.Validate(caps).Errors);
        var builder = new CodeplugBuilder(caps, new GeneralSettings { RadioId = 3217632, Callsign = "TEST" });
        return builder.Build(Repeaters(), BuildProfile.ColoradoDefault(),
                             new GmrsPolicy(true, "2026-08-01T00:00:00Z"), set);
    }

    private const string TwoZones = """
        channels:
          - name: Mine A
            rx: 146.550
            radios: [all]
            zone: Work
          - name: Mine B
            rx: 146.560
            radios: [all]
            zone: Work
        """;

    [Fact]
    public void On_a_zoned_radio_your_zones_come_first_then_calling_GMRS_towns_NOAA()
    {
        var order = Build(Dm32, TwoZones).Codeplug.Zones.Select(z => z.Name).ToList();

        Assert.Equal("Work", order[0]);
        Assert.Equal("Ham Calling", order[1]);
        Assert.Equal("GMRS", order[2]);
        Assert.Equal("NOAA WX", order[^1]);
        // Towns fill the middle, alphabetically.
        var towns = order[3..^1];
        Assert.Equal(towns.OrderBy(t => t, StringComparer.OrdinalIgnoreCase), towns);
        Assert.Contains("Aspen", towns);
        Assert.Contains("Yuma", towns);
    }

    [Fact]
    public void On_a_zoneless_radio_memory_order_carries_the_same_grouping()
    {
        var plug = Build(Uv5r, TwoZones).Codeplug;
        var names = plug.Channels.Select(c => c.Name).ToList();

        Assert.Empty(plug.Zones);                       // nothing to navigate but the memory list

        // 1. Yours, in file order.
        Assert.Equal("Mine A", names[0]);
        Assert.Equal("Mine B", names[1]);

        // 2. The calling frequencies this radio can reach, low band to high.
        Assert.Equal("2MFM", names[2]);             // 146.520, under its narrow-display name
        Assert.Equal("70CMFM", names[3]);           // 446.000
        Assert.True(names.IndexOf("2MFM") < names.IndexOf("GMRS 1"));

        // 3. GMRS, in service order rather than alphabetical (GMRS 2 before GMRS 10).
        Assert.Equal("GMRS 1", names[4]);
        Assert.Equal("GMRS 2", names[5]);
        Assert.True(names.IndexOf("GMRS 2") < names.IndexOf("GMRS 10"));
        int lastGmrs = names.IndexOf("GMRS 22");

        // 4. Everything else, A-Z — and after every GMRS channel.
        int aa = names.IndexOf("AA0AAA"), zz = names.IndexOf("ZZ9TOP");
        Assert.True(lastGmrs < aa, "generated channels must follow GMRS");
        Assert.True(aa < zz, "generated channels must be alphabetical, not distance-ordered");

        // 5. NOAA last, in service order.
        Assert.Equal(["WX1", "WX2", "WX3", "WX4", "WX5", "WX6", "WX7"], names[^7..]);
    }

    [Fact]
    public void A_zoneless_radio_keeps_your_channels_together_even_when_they_ask_for_GMRS()
    {
        // On a radio with no zone selector, "mine are the low numbers" is the only handle you
        // have on them, so a user channel asking for the GMRS zone still leads the list.
        var plug = Build(Uv5r, """
            channels:
              - name: WORK5
                rx: 462.6625
                txTone: D023N
                radios: [all]
                zone: GMRS
            """).Codeplug;
        var names = plug.Channels.Select(c => c.Name).ToList();

        Assert.Equal("WORK5", names[0]);
        Assert.Equal("2MFM", names[1]);             // the calling block still comes next
        Assert.True(names.IndexOf("WORK5") < names.IndexOf("GMRS 1"));
    }

    [Fact]
    public void Reordering_loses_no_channels_and_creates_no_duplicates()
    {
        var plug = Build(Uv5r, TwoZones).Codeplug;
        var names = plug.Channels.Select(c => c.Name).ToList();
        Assert.Equal(names.Count, names.Distinct(StringComparer.Ordinal).Count());
        Assert.Empty(CodeplugValidator.Validate(plug, Uv5r));
    }

    [Fact]
    public void The_ordering_holds_with_no_user_channels_at_all()
    {
        var names = Build(Uv5r).Codeplug.Channels.Select(c => c.Name).ToList();
        Assert.Equal("2MFM", names[0]);
        Assert.Equal("70CMFM", names[1]);
        Assert.Equal("GMRS 1", names[2]);
        int lastGmrs = names.IndexOf("GMRS 22");
        Assert.True(lastGmrs < names.IndexOf("AA0AAA"));
        Assert.True(names.IndexOf("AA0AAA") < names.IndexOf("ZZ9TOP"));
        Assert.Equal(["WX1", "WX2", "WX3", "WX4", "WX5", "WX6", "WX7"], names[^7..]);
    }
}

/// <summary>The standard calling-frequency table and how each radio takes from it. [spec §6.3.7]</summary>
public class HamCallingTests
{
    private static readonly RadioCapabilities Dm32 = Dm32uvCodec.Instance.Capabilities;
    private static readonly RadioCapabilities Uv5r = Uv5rCodec.Instance.Capabilities;

    /// <summary>A hypothetical all-mode HF/VHF/UHF radio, to prove the table is reachable.</summary>
    private static readonly RadioCapabilities AllMode = Dm32 with
    {
        Model = "allmode",
        TxBands =
        [
            new BandRange(Frequency.FromMHz(1.8m), Frequency.FromMHz(54m)),
            new BandRange(Frequency.FromMHz(144m), Frequency.FromMHz(148m)),
            new BandRange(Frequency.FromMHz(222m), Frequency.FromMHz(225m)),
            new BandRange(Frequency.FromMHz(420m), Frequency.FromMHz(450m)),
            new BandRange(Frequency.FromMHz(902m), Frequency.FromMHz(928m)),
            new BandRange(Frequency.FromMHz(1240m), Frequency.FromMHz(1300m)),
        ],
    }
    with
    {
        Modes = [EmissionMode.Fm, EmissionMode.Am, EmissionMode.Usb, EmissionMode.Lsb, EmissionMode.Cw],
    };

    private static BuildResult Build(RadioCapabilities caps, bool gmrs = true)
    {
        var builder = new CodeplugBuilder(caps, new GeneralSettings { RadioId = 3217632, Callsign = "TEST" });
        var profile = BuildProfile.ColoradoDefault();
        profile.DigitalHam = false;
        profile.Gmrs = gmrs;          // a ham all-mode rig has no business on 462 MHz
        return builder.Build([], profile, new GmrsPolicy(true, "2026-08-01T00:00:00Z"));
    }

    [Fact]
    public void The_table_is_internally_consistent()
    {
        var all = HamCallingFrequencies.All;
        Assert.Equal(all.Length, all.Select(f => f.MHz).Distinct().Count());
        Assert.Equal(all.Length, all.Select(f => f.Name).Distinct().Count());
        Assert.Equal(all.Length, all.Select(f => f.ShortName).Distinct().Count());
        // Names have to survive the narrowest display this project supports.
        Assert.All(all, f => Assert.True(f.ShortName.Length <= 7, $"{f.ShortName} is too wide"));
        Assert.All(all, f => Assert.True(f.Name.Length <= 16, $"{f.Name} is too wide"));
        // Listed low to high, the order a band plan reads in.
        Assert.Equal(all.Select(f => f.MHz).OrderBy(m => m), all.Select(f => f.MHz));
    }

    [Fact]
    public void Every_band_group_the_user_named_is_represented()
    {
        var bands = HamCallingFrequencies.All.Select(f => f.Band).Distinct().ToList();
        // HF, 160m through 10m
        foreach (var b in new[] { "160m", "80m", "60m", "40m", "30m", "20m", "17m", "15m", "12m", "10m" })
            Assert.Contains(b, bands);
        Assert.Contains("6m", bands);       // VHF
        Assert.Contains("2m", bands);
        Assert.Contains("1.25m", bands);
        Assert.Contains("70cm", bands);     // UHF
        Assert.Contains("33cm", bands);
        Assert.Contains("23cm", bands);
    }

    [Fact]
    public void Mode_follows_the_band_plan_rather_than_defaulting_to_FM()
    {
        var byFreq = HamCallingFrequencies.All.ToDictionary(f => f.MHz);
        Assert.Equal(EmissionMode.Lsb, byFreq[3.985m].Mode);    // below 10 MHz phone is LSB
        Assert.Equal(EmissionMode.Usb, byFreq[14.285m].Mode);   // above it, USB
        Assert.Equal(EmissionMode.Cw, byFreq[10.106m].Mode);    // 30m is CW/data only
        Assert.Equal(EmissionMode.Usb, byFreq[144.200m].Mode);  // 2m weak-signal calling
        Assert.Equal(EmissionMode.Fm, byFreq[146.520m].Mode);   // 2m FM calling
    }

    [Fact]
    public void An_FM_only_VHF_UHF_handheld_takes_exactly_the_two_it_can_use()
    {
        var plug = Build(Uv5r).Codeplug;
        var calling = HamCallingFrequencies.For(Uv5r).ToList();

        Assert.Equal([146.520m, 446.000m], calling.Select(f => f.MHz));
        // 144.200 and 432.100 are in band but are USB — programming them as FM would put a
        // wideband FM signal into a weak-signal segment, so they are not generated at all.
        Assert.DoesNotContain(plug.Channels, c => c.RxFrequency == Frequency.FromMHz(144.200m));
        Assert.DoesNotContain(plug.Channels, c => c.RxFrequency == Frequency.FromMHz(432.100m));
        Assert.Contains(plug.Channels, c => c.RxFrequency == Frequency.FromMHz(146.520m));
    }

    [Fact]
    public void An_all_mode_radio_takes_the_whole_table()
    {
        var plug = Build(AllMode, gmrs: false).Codeplug;
        foreach (var f in HamCallingFrequencies.All)
            Assert.Contains(plug.Channels, c => c.RxFrequency == Frequency.FromMHz(f.MHz));

        var zone = plug.Zones.Single(z => z.Name == HamCallingFrequencies.ZoneName);
        Assert.Equal(HamCallingFrequencies.All.Length, zone.ChannelNames.Count);
        Assert.Empty(CodeplugValidator.Validate(plug, AllMode));
    }

    [Fact]
    public void SSB_and_CW_channels_are_not_marked_as_wideband_FM()
    {
        var plug = Build(AllMode, gmrs: false).Codeplug;
        var ssb = (AnalogChannel)plug.Channels.Single(c => c.RxFrequency == Frequency.FromMHz(14.285m));
        Assert.Equal(EmissionMode.Usb, ssb.Mode);
        Assert.False(ssb.WideBandwidth);       // 25 kHz is an FM notion and would be a lie here

        var fm = (AnalogChannel)plug.Channels.Single(c => c.RxFrequency == Frequency.FromMHz(146.520m));
        Assert.Equal(EmissionMode.Fm, fm.Mode);
        Assert.True(fm.WideBandwidth);
    }

    [Fact]
    public void The_calling_channels_go_in_their_own_zone_ahead_of_GMRS()
    {
        var order = Build(Dm32).Codeplug.Zones.Select(z => z.Name).ToList();
        Assert.Equal(HamCallingFrequencies.ZoneName, order[0]);   // no user zones in this build
        Assert.Equal("GMRS", order[1]);
    }

    [Fact]
    public void The_profile_can_turn_them_off()
    {
        var builder = new CodeplugBuilder(Dm32, new GeneralSettings());
        var profile = BuildProfile.ColoradoDefault();
        profile.HamCalling = false;
        var plug = builder.Build([], profile, new GmrsPolicy(true, "2026-08-01T00:00:00Z")).Codeplug;

        Assert.DoesNotContain(plug.Zones, z => z.Name == HamCallingFrequencies.ZoneName);
        Assert.DoesNotContain(plug.Channels, c => c.RxFrequency == Frequency.FromMHz(146.520m));
    }

    [Fact]
    public void The_build_says_how_many_it_could_not_program_and_why()
    {
        var notes = Build(Uv5r).Notes;
        int total = HamCallingFrequencies.All.Length;
        // The counts have to account for the whole table, not just the part that made it.
        Assert.Contains(notes, n => n.Contains($"Ham calling frequencies: 2 of {total} programmed")
                                 && n.Contains($"{total - 2} need a band or mode")
                                 && n.Contains("it does FM on 136-174, 400-520 MHz"));
    }

    [Fact]
    public void Your_own_channel_on_a_calling_frequency_replaces_the_standard_one()
    {
        // 146.520 is both the 2m calling frequency and the first thing anyone puts in a
        // channel file. Under a *different* name it is still the same channel, and two
        // entries the operator cannot tell apart is the wrong answer.
        var set = UserChannelSet.LoadText("""
            channels:
              - name: Home Simplex
                rx: 146.520
                radios: [all]
                zone: Personal
            """, ["dm32uv"], "test.yaml");
        var builder = new CodeplugBuilder(Dm32, new GeneralSettings());
        var result = builder.Build([], BuildProfile.ColoradoDefault(),
                                   new GmrsPolicy(true, "2026-08-01T00:00:00Z"), set);

        Assert.Single(result.Codeplug.Channels, c => c.RxFrequency == Frequency.FromMHz(146.520m));
        Assert.Contains(result.Codeplug.Channels, c => c.Name == "Home Simplex");
        Assert.Contains(result.Notes, n => n.Contains("already has 146.520000 MHz"));
        Assert.Empty(CodeplugValidator.Validate(result.Codeplug, Dm32));
    }

    [Fact]
    public void A_user_channel_may_ask_for_a_mode_and_is_refused_where_the_radio_lacks_it()
    {
        var set = UserChannelSet.LoadText("""
            channels:
              - name: 20m SSB
                rx: 14.285
                modulation: usb
                radios: [dm32uv]
                zone: HF
            """, ["dm32uv"], "test.yaml");
        Assert.Equal(EmissionMode.Usb, set.Channels.Single().Modulation);

        var errors = set.Validate(Dm32).Errors;
        Assert.Contains(errors, e => e.Contains("it has no USB"));
    }
}

/// <summary>Where a user channel and a standard one land on the same frequency.</summary>
public class StandardChannelOverlapTests
{
    private static readonly RadioCapabilities Dm32 = Dm32uvCodec.Instance.Capabilities;

    private static BuildResult Build(string yaml)
    {
        var set = UserChannelSet.LoadText(yaml, ["dm32uv"], "test.yaml");
        Assert.Empty(set.Validate(Dm32).Errors);
        return new CodeplugBuilder(Dm32, new GeneralSettings())
            .Build([], BuildProfile.ColoradoDefault(), new GmrsPolicy(true, "2026-08-01T00:00:00Z"), set);
    }

    [Fact]
    public void Same_frequency_and_same_settings_means_yours_replaces_the_standard_one()
    {
        var result = Build("""
            channels:
              - name: Home Simplex
                rx: 146.520
                radios: [dm32uv]
                zone: Personal
            """);
        Assert.Single(result.Codeplug.Channels, c => c.RxFrequency == Frequency.FromMHz(146.520m));
        Assert.Contains(result.Notes, n => n.Contains("Standard 2m FM Call not generated"));
    }

    [Fact]
    public void Same_frequency_but_a_different_tone_means_two_real_channels_and_a_note()
    {
        // 446.000 with a CTCSS tone and 446.000 without are not the same channel — one opens
        // a tone-squelched group, the other is the national calling frequency. Both are kept.
        var result = Build("""
            channels:
              - name: Club Simplex
                rx: 446.000
                txTone: "100.0"
                radios: [dm32uv]
                zone: Personal
            """);

        var both = result.Codeplug.Channels
            .Where(c => c.RxFrequency == Frequency.FromMHz(446.000m)).ToList();
        Assert.Equal(2, both.Count);
        Assert.Contains(both, c => c.Name == "Club Simplex");
        Assert.Contains(both, c => c.Name == "70cm FM Call");
        Assert.Contains(result.Notes, n =>
            n.Contains("70cm FM Call") && n.Contains("'Club Simplex'") && n.Contains("both are programmed"));
        Assert.Empty(CodeplugValidator.Validate(result.Codeplug, Dm32));
    }
}

/// <summary>Modulation against the frequency, where the rules fix it. [spec §6.3.8]</summary>
public class BandPlanTests
{
    private static readonly string[] Known = ["d878uv", "dm32uv", "uv5r"];

    private static List<string> Errors(string yaml)
    {
        try { UserChannelSet.LoadText(yaml, Known, "test.yaml"); return []; }
        catch (UserChannelException e) { return [.. e.Errors]; }
    }

    [Theory]
    [InlineData(462.5625, "cw", "GMRS/FRS")]      // the user's own example
    [InlineData(467.5625, "usb", "GMRS/FRS")]
    [InlineData(162.550, "am", "the NOAA weather band")]
    [InlineData(156.800, "cw", "marine VHF")]
    [InlineData(151.880, "usb", "MURS")]
    [InlineData(10.125, "usb", "the 30m band")]   // 30m carries no phone at all
    [InlineData(5.3465, "lsb", "the 60m channels")]
    [InlineData(121.500, "fm", "the aviation band")]
    public void A_modulation_the_rules_forbid_here_is_an_error(double mhz, string mod, string service)
    {
        var errors = Errors($$"""
            channels: [{ name: X, rx: {{mhz}}, modulation: {{mod}}, txEnabled: false,
                         radios: [all], zone: Z }]
            """);
        var e = Assert.Single(errors);
        Assert.Contains(service, e);
        Assert.Contains(mod.ToUpperInvariant(), e);
    }

    [Theory]
    [InlineData(462.5625, "fm")]      // GMRS is FM
    [InlineData(162.550, "fm")]       // so is NOAA
    [InlineData(10.125, "cw")]        // 30m CW is exactly right
    [InlineData(5.3465, "usb")]       // 60m is USB
    [InlineData(121.500, "am")]       // aviation is AM
    [InlineData(146.520, "fm")]       // 2m: the rules leave the choice to you
    [InlineData(144.200, "usb")]      // ...including here, where the band plan says SSB
    [InlineData(14.285, "usb")]
    [InlineData(2.500, "am")]         // WWV: outside every allocation this table constrains
    public void What_the_rules_permit_passes(double mhz, string mod)
        => Assert.Empty(Errors($$"""
            channels: [{ name: X, rx: {{mhz}}, modulation: {{mod}}, txEnabled: false,
                         radios: [all], zone: Z }]
            """));

    [Fact]
    public void Nothing_plugmatic_generates_violates_its_own_band_rules()
    {
        // The calling table and the GMRS/NOAA sets have to pass the same check the operator's
        // channels do — an easy thing to get wrong when adding an entry later.
        foreach (var f in HamCallingFrequencies.All)
            Assert.Null(BandPlan.ModulationConflict(Frequency.FromMHz(f.MHz), f.Mode));
        foreach (var hz in CodeplugValidator.NoaaFrequenciesHz
                     .Concat(CodeplugValidator.Gmrs462InterstitialsHz)
                     .Concat(CodeplugValidator.Gmrs467InterstitialsHz))
            Assert.Null(BandPlan.ModulationConflict(new Frequency(hz), EmissionMode.Fm));
    }
}
