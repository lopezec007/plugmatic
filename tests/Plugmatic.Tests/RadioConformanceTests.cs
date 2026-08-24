using Plugmatic.Core.Build;
using Plugmatic.Core.Model;
using Plugmatic.Core.Validation;

namespace Plugmatic.Tests;

/// <summary>
/// Checks every registered radio must pass. A new radio inherits the whole suite the moment
/// it is added to <see cref="Plugmatic.Cli.RadioSetup"/> — that is the point: the traps below
/// were each found the hard way on one radio, and none of them should have to be found again.
///
/// Each test names the failure it exists to prevent.
/// </summary>
public class RadioCapabilityConformance
{
    public static TheoryData<string> Radios => Conformance.Radios;

    /// <summary>
    /// A radio that refuses to write has to say why *in its own terms*. The reason used to be
    /// hardcoded into `write`, describing the AnyTone's bank-erase damage — text that went
    /// stale the moment that radio started writing, and that the next read-only radio then
    /// inherited wholesale. An operator sent to the wrong document loses the evening.
    /// </summary>
    /// <summary>
    /// A codec that can read a radio must be able to write back what it read. The image-backed
    /// checks already round-trip a real image through `Encode`/`Decode`, but they never ran the
    /// **validator** over the result — so a capability limit that is merely too narrow sails
    /// through every one of them and only fails when somebody tries to write.
    ///
    /// That happened: the HA1G declared a 13-character name limit as 12, on CHIRP's authority,
    /// and the radio's own factory zone `5W 20kHz Rptr` is 13. Plugmatic could read the radio
    /// and then refused to write back the codeplug it had just read, which is a contradiction
    /// that can only mean the capabilities are wrong. Capability limits are as capable of being
    /// the bug as the byte layout is.
    /// </summary>
    [Theory, MemberData(nameof(Radios))]
    public void A_real_image_decodes_into_something_this_radio_is_allowed_to_hold(string model)
    {
        var radio = Conformance.Radio(model);
        if (!radio.Codec.CanEncode) return;   // decode-only codec; see IRadioCodec.CanEncode
        if (Conformance.RealImage(radio) is not { } image) return;

        var decoded = radio.Codec.Decode(image);
        var caps = radio.Codec.Capabilities;
        var errors = new List<string>();

        // Deliberately only the limits — can this radio *hold* what we just read. Not the
        // policy rules (I4, duplicate detection): those say what plugmatic may **generate**,
        // and an operator's own codeplug is entitled to contain two channels on one frequency
        // or a weather channel somebody set to transmit. Judging existing data by rules meant
        // for generated data produces noise that trains people to ignore the check.
        void Limit(string what, int have, int max)
        {
            if (max > 0 && have > max) errors.Add($"{have} {what} exceed the declared limit {max}");
        }
        Limit("channels", decoded.Channels.Count, caps.MaxChannels);
        Limit("zones", decoded.Zones.Count, caps.MaxZones);
        Limit("contacts", decoded.Contacts.Count, caps.MaxContacts);
        Limit("group lists", decoded.RxGroupLists.Count, caps.MaxGroupLists);
        Limit("scan lists", decoded.ScanLists.Count, caps.MaxScanLists);

        void Width(string what, string name, int max)
        {
            if (name.Length > max)
                errors.Add($"{what} name '{name}' is {name.Length} of a declared {max}");
        }
        foreach (var c in decoded.Channels) Width("channel", c.Name, caps.MaxNameLength);
        foreach (var z in decoded.Zones) Width("zone", z.Name, caps.MaxNameLength);
        foreach (var c in decoded.Contacts) Width("contact", c.Name, caps.MaxNameLength);
        foreach (var g in decoded.RxGroupLists) Width("group list", g.Name, caps.MaxListNameLength);
        foreach (var l in decoded.ScanLists) Width("scan list", l.Name, caps.MaxListNameLength);

        Assert.True(errors.Count == 0,
            $"{model}: the codec read this radio's own codeplug and the capabilities then say it " +
            $"cannot hold it, so plugmatic could not write back what it just read:\n  " +
            string.Join("\n  ", errors));
    }

    [Theory, MemberData(nameof(Radios))]
    public void A_radio_that_cannot_write_explains_itself(string model)
    {
        var radio = Conformance.Radio(model);
        if (radio.SupportsWrite) return;
        Assert.False(string.IsNullOrWhiteSpace(radio.WriteBlockedReason),
            $"{model} has SupportsWrite=false but no WriteBlockedReason, so `plugmatic write " +
            "--radio " + model + "` cannot tell the operator what is actually missing.");
    }

    /// <summary>
    /// A codec that cannot encode must not be offered a write path. The two flags live on
    /// different objects — `IRadioCodec.CanEncode` and `IRadioDefinition.SupportsWrite` — and
    /// nothing but this stops them drifting apart into a radio that would be asked to write
    /// bytes it has no way to produce.
    /// </summary>
    [Theory, MemberData(nameof(Radios))]
    public void A_codec_that_cannot_encode_does_not_claim_to_write(string model)
    {
        var radio = Conformance.Radio(model);
        if (radio.Codec.CanEncode) return;
        Assert.False(radio.SupportsWrite,
            $"{model} declares CanEncode=false but SupportsWrite=true, so `plugmatic write` " +
            "would reach an encoder that throws.");
    }

    [Theory, MemberData(nameof(Radios))]
    public void Capabilities_are_internally_consistent(string model)
    {
        var caps = Conformance.Radio(model).Codec.Capabilities;

        Assert.Equal(model, caps.Model);
        Assert.True(caps.MaxChannels > 0, "a radio with no channels is not a radio");
        Assert.True(caps.MaxNameLength > 0, "channel names have to fit somewhere");
        Assert.NotEmpty(caps.TxBands);
        Assert.NotEmpty(caps.Modes);
        Assert.All(caps.TxBands, b => Assert.True(b.Lower.Hz < b.Upper.Hz, $"inverted band {b}"));
        Assert.All(caps.RxBands, b => Assert.True(b.Lower.Hz < b.Upper.Hz, $"inverted band {b}"));

        // A radio must be able to receive wherever it transmits; the reverse is common and fine.
        Assert.All(caps.TxBands, b =>
        {
            Assert.True(caps.CanReceive(b.Lower), $"transmits at {b.Lower} but does not receive there");
            Assert.True(caps.CanReceive(b.Upper), $"transmits at {b.Upper} but does not receive there");
        });

        if (caps.HasZones) Assert.True(caps.MaxChannelsPerZone > 0);
        if (caps.SupportsDigital) Assert.True(caps.MaxContacts > 0, "DMR needs somewhere to put contacts");
        else Assert.Equal(0, caps.MaxContacts);
    }

    [Theory, MemberData(nameof(Radios))]
    public void Power_steps_are_ordered_low_to_high_in_both_level_and_watts(string model)
    {
        // PowerLevel's ordinal *is* the ordering NearestPower depends on, and PowerNearestWatts
        // reads the wattages. A table out of order silently makes both of them wrong.
        var steps = Conformance.Radio(model).Codec.Capabilities.PowerSteps;
        Assert.NotEmpty(steps);
        Assert.Equal(steps.Select(s => s.Level).Distinct().Count(), steps.Count);
        for (int i = 1; i < steps.Count; i++)
        {
            Assert.True(steps[i].Level > steps[i - 1].Level,
                $"{model}: power steps out of order at {steps[i].Level}");
            Assert.True(steps[i].Watts > steps[i - 1].Watts,
                $"{model}: {steps[i].Level} is not more watts than {steps[i - 1].Level}");
        }
        Assert.All(steps, s => Assert.True(s.Watts > 0, $"{model}: {s.Level} claims {s.Watts} W"));
    }

    [Theory, MemberData(nameof(Radios))]
    public void Power_selection_never_returns_a_step_the_radio_lacks(string model)
    {
        var caps = Conformance.Radio(model).Codec.Capabilities;
        foreach (var wanted in Enum.GetValues<PowerLevel>())
            Assert.Contains(caps.NearestPower(wanted), caps.PowerLevels);
        foreach (var watts in new[] { 0.05m, 0.5m, 1m, 5m, 50m })
            Assert.Contains(caps.PowerNearestWatts(watts), caps.PowerLevels);
    }
}

public class RadioCodecConformance
{
    public static TheoryData<string> Radios => Conformance.Radios;

    [Theory, MemberData(nameof(Radios))]
    public void Every_power_step_survives_a_round_trip(string model)
    {
        // The Turbo bug: decode mapped raw 2 and 3 both to High, so the encoder could not tell
        // an already-Turbo record from a correct one and left 25 channels on Turbo. A level the
        // radio claims to have must come back as itself.
        var radio = Conformance.Radio(model);
        var caps = radio.Codec.Capabilities;
        if (!radio.Codec.CanEncode) return;   // decode-only codec; see IRadioCodec.CanEncode
        // A radio that keeps power per band has nothing per channel to round-trip. Skipping is
        // the honest outcome: asserting here would be checking a field the encoder is right to
        // discard. RadioCapabilities.PowerIsPerChannel carries the evidence.
        if (!caps.PowerIsPerChannel) return;
        if (Conformance.RealImage(radio) is not { } image) return;   // needs a real image; see below

        var plug = radio.Codec.Decode(image);
        var channel = plug.Channels.FirstOrDefault();
        Assert.NotNull(channel);

        foreach (var level in caps.PowerLevels)
        {
            channel!.Power = level;
            var decoded = radio.Codec.Decode(radio.Codec.Encode(plug, image));
            var back = decoded.FindChannel(channel.Name);
            Assert.NotNull(back);
            Assert.Equal(level, back!.Power);
        }
    }

    [Theory, MemberData(nameof(Radios))]
    public void A_receive_only_channel_comes_back_receive_only(string model)
    {
        // I4 and D9 are enforced in the IR, but they only mean anything if the codec can
        // actually express "does not transmit". The UV-5R could not, for three sessions, and
        // refusing to encode was the right answer until the encoding was known.
        var radio = Conformance.Radio(model);
        if (!radio.Codec.CanEncode) return;   // decode-only codec; see IRadioCodec.CanEncode
        if (Conformance.RealImage(radio) is not { } image) return;

        // A radio whose memory record has no transmit-inhibit field cannot pass this and must
        // not be made to look as though it does. The check that replaces it is the one below:
        // a radio declaring it cannot inhibit has to say so where an operator will see it,
        // because I4 then depends on the hardware's band limits rather than on the codeplug.
        if (!radio.Codec.Capabilities.SupportsTransmitInhibit) return;

        var plug = radio.Codec.Decode(image);
        var channel = plug.Channels.FirstOrDefault();
        Assert.NotNull(channel);
        channel!.TxPermit = TxPermit.Inhibited;

        var back = radio.Codec.Decode(radio.Codec.Encode(plug, image)).FindChannel(channel.Name);
        Assert.NotNull(back);
        Assert.Equal(TxPermit.Inhibited, back!.TxPermit);
    }

    /// <summary>
    /// A radio that cannot mark a channel receive-only owes the operator a warning, because
    /// I4 stops being enforceable by the codeplug and starts depending on where the radio can
    /// physically transmit. Silence there would be the same failure as a validator passing a
    /// check it cannot actually make.
    /// </summary>
    [Theory, MemberData(nameof(Radios))]
    public void A_radio_that_cannot_inhibit_transmit_says_so(string model)
    {
        var radio = Conformance.Radio(model);
        if (radio.Codec.Capabilities.SupportsTransmitInhibit) return;
        Assert.False(string.IsNullOrWhiteSpace(radio.PostWriteNote),
            $"{model} cannot mark a channel receive-only and has no PostWriteNote saying so.");
        Assert.Contains("receive-only", radio.PostWriteNote, StringComparison.OrdinalIgnoreCase);
    }

    [Theory, MemberData(nameof(Radios))]
    public void Re_encoding_a_real_image_preserves_every_modelled_field(string model)
    {
        // Ladder step 4 as a unit test, stated semantically rather than byte-wise.
        //
        // Byte-identity is *not* the right invariant: a codec is allowed to normalise what it
        // finds. The DM-32UV rewrites a tone-less channel's 0x0000 to the radio's own 0xFFFF
        // "no tone" sentinel and sets the per-member digital flag its scan lists need; the
        // AnyTone repairs an out-of-range zone selection that would otherwise stop the radio
        // resolving a channel at all. Each of those is deliberate and hardware-verified, and
        // each is asserted byte-for-byte in that radio's own tests, where the knowledge lives.
        //
        // What must hold everywhere is that nothing the IR models changes. Normalising is
        // fine; losing a channel, a tone or a talkgroup is not.
        var radio = Conformance.Radio(model);
        if (!radio.Codec.CanEncode) return;   // decode-only codec; see IRadioCodec.CanEncode
        if (Conformance.RealImage(radio) is not { } image) return;

        var before = radio.Codec.Decode(image);
        var after = radio.Codec.Decode(radio.Codec.Encode(before, image));

        Assert.Equal(Summarise(before), Summarise(after));
    }

    /// <summary>Every modelled field of a plug, as comparable text.</summary>
    private static List<string> Summarise(Codeplug p)
    {
        var lines = new List<string>
        {
            $"settings {p.Settings.RadioId} '{p.Settings.Callsign}'",
        };
        foreach (var c in p.Channels)
        {
            var extra = c switch
            {
                AnalogChannel a => $"fm w={a.WideBandwidth} rx={a.RxTone} tx={a.TxTone} admit={a.Admit} mode={a.Mode}",
                DigitalChannel d => $"dmr cc={d.ColorCode} ts={d.TimeSlot} tg={d.TxContactName} gl={d.RxGroupListName} admit={d.Admit}",
                _ => "?",
            };
            lines.Add($"ch [{c.MemoryIndex}] '{c.Name}' {c.RxFrequency}/{c.TxFrequency} " +
                      $"{c.TxPermit} {c.Power} sq={c.SquelchLevel} sl={c.ScanListName} {extra}");
        }
        foreach (var z in p.Zones) lines.Add($"zone '{z.Name}' hidden={z.Hidden} [{string.Join(",", z.ChannelNames)}]");
        foreach (var t in p.Contacts) lines.Add($"contact '{t.Name}' {t.Type} {t.DmrId}");
        foreach (var g in p.RxGroupLists) lines.Add($"grouplist '{g.Name}' [{string.Join(",", g.ContactNames)}]");
        foreach (var s in p.ScanLists) lines.Add($"scanlist '{s.Name}' [{string.Join(",", s.ChannelNames)}]");
        return lines;
    }

    [Theory, MemberData(nameof(Radios))]
    public void Encoding_is_idempotent(string model)
    {
        // Weaker than byte-exactness on purpose: a codec is allowed to repair invalid data it
        // finds (the AnyTone rewrites out-of-range zone selections). What it may not do is
        // churn — whatever the first pass settles on, the second must leave alone.
        var radio = Conformance.Radio(model);
        if (!radio.Codec.CanEncode) return;   // decode-only codec; see IRadioCodec.CanEncode
        if (Conformance.RealImage(radio) is not { } image) return;

        var first = radio.Codec.Encode(radio.Codec.Decode(image), image);
        var second = radio.Codec.Encode(radio.Codec.Decode(first), first);
        Assert.True(radio.Codec.Compare(first, second).Equal, $"{model}: encoding does not settle");
    }

    [Theory, MemberData(nameof(Radios))]
    public void Memory_positions_are_preserved(string model)
    {
        // The UV-5R numbers channels by position, and the first codec compacted a plug with
        // channels at 40-46 and 50-55 down into 0-12, renumbering every one of them.
        var radio = Conformance.Radio(model);
        if (!radio.Codec.CanEncode) return;   // decode-only codec; see IRadioCodec.CanEncode
        if (Conformance.RealImage(radio) is not { } image) return;

        var before = radio.Codec.Decode(image);
        var after = radio.Codec.Decode(radio.Codec.Encode(before, image));
        Assert.Equal(before.Channels.Select(c => c.Name), after.Channels.Select(c => c.Name));
        Assert.Equal(before.Channels.Select(c => c.MemoryIndex), after.Channels.Select(c => c.MemoryIndex));
    }

    [Theory, MemberData(nameof(Radios))]
    public void A_generated_plug_encodes_and_decodes_back_to_itself(string model)
    {
        // The other direction from the tests above: not "can it restore what was there" but
        // "can it carry what the builder produces".
        var radio = Conformance.Radio(model);
        var caps = radio.Codec.Capabilities;
        if (!radio.SupportsWrite) return;

        var plug = Conformance.SamplePlug(caps);
        Assert.Empty(CodeplugValidator.Validate(plug, caps));

        var image = radio.Codec.Encode(plug, Conformance.RealImage(radio));
        Assert.Equal(radio.Codec.ImageSize, image.Length);

        var back = radio.Codec.Decode(image);
        foreach (var original in plug.Channels)
        {
            var found = back.FindChannel(original.Name);
            Assert.True(found is not null, $"{model}: channel '{original.Name}' did not survive encoding");
            Assert.Equal(original.RxFrequency, found!.RxFrequency);
            Assert.Equal(original.TxFrequency, found.TxFrequency);
            // Both of these are asserted only where the radio's format can actually hold them.
            // The TH-D75A keeps power per band and has no transmit-inhibit field at all, so
            // demanding them here would be demanding that a codec invent storage it does not
            // have — and the honest handling of that gap is the radio's PostWriteNote, which
            // `A_radio_that_cannot_inhibit_transmit_says_so` checks separately.
            if (caps.SupportsTransmitInhibit) Assert.Equal(original.TxPermit, found.TxPermit);
            if (caps.PowerIsPerChannel) Assert.Equal(original.Power, found.Power);
            if (original is AnalogChannel a && found is AnalogChannel fa)
            {
                Assert.Equal(a.TxTone, fa.TxTone);
                Assert.Equal(a.RxTone, fa.RxTone);
                // FM only: "wide" says nothing about an AM or SSB channel, and the builder
                // leaves it off there while a user channel file may set it.
                if (a.Mode == EmissionMode.Fm && fa.Mode == EmissionMode.Fm)
                    Assert.Equal(a.WideBandwidth, fa.WideBandwidth);
            }
            if (original is DigitalChannel d && found is DigitalChannel fd)
            {
                Assert.Equal(d.ColorCode, fd.ColorCode);
                Assert.Equal(d.TimeSlot, fd.TimeSlot);
                Assert.Equal(d.TxContactName, fd.TxContactName);
            }
        }
    }
}

public class RadioBuildConformance
{
    public static TheoryData<string> Radios => Conformance.Radios;

    [Theory, MemberData(nameof(Radios))]
    public void The_builder_produces_a_valid_plug_for_this_radio(string model)
    {
        var caps = Conformance.Radio(model).Codec.Capabilities;
        var plug = Conformance.SamplePlug(caps);
        Assert.NotEmpty(plug.Channels);
        Assert.Empty(CodeplugValidator.Validate(plug, caps));
    }

    [Theory, MemberData(nameof(Radios))]
    public void Nothing_generated_breaks_a_rule_that_follows_from_the_frequency(string model)
    {
        // I4, D9 and the band-plan modulation rules, applied to whatever the builder emits for
        // this particular radio — its own power steps and bands can put it in a different place
        // from every other radio.
        var caps = Conformance.Radio(model).Codec.Capabilities;
        var plug = Conformance.SamplePlug(caps);

        foreach (var ch in plug.Channels)
            Assert.Empty(CodeplugValidator.FrequencyClassErrors(ch, caps));
        foreach (var a in plug.Channels.OfType<AnalogChannel>())
            Assert.Null(BandPlan.ModulationConflict(a.RxFrequency, a.Mode));
    }

    [Theory, MemberData(nameof(Radios))]
    public void Every_generated_name_and_zone_fits_the_display(string model)
    {
        var caps = Conformance.Radio(model).Codec.Capabilities;
        var plug = Conformance.SamplePlug(caps);
        Assert.All(plug.Channels, c => Assert.True(c.Name.Length <= caps.MaxNameLength,
            $"{model}: channel name '{c.Name}' is {c.Name.Length} of {caps.MaxNameLength}"));
        Assert.All(plug.Zones, z => Assert.True(z.Name.Length <= caps.MaxNameLength,
            $"{model}: zone name '{z.Name}' is {z.Name.Length} of {caps.MaxNameLength}"));
    }

    [Theory, MemberData(nameof(Radios))]
    public void The_standard_channels_are_present_for_every_radio_that_can_carry_them(string model)
    {
        // "The standard frequencies are in there" must not depend on the radio.
        var caps = Conformance.Radio(model).Codec.Capabilities;
        var plug = Conformance.SamplePlug(caps);

        Assert.Contains(plug.Channels, c => c.RxFrequency == Frequency.FromMHz(462.5625m));  // GMRS 1

        // NOAA, unless the radio already has weather channels of its own. Where it does, the
        // *absence* is the requirement: those built-in channels cannot transmit, and a
        // generated memory beside them could — see RadioCapabilities.HasBuiltInWeatherChannels.
        if (caps.HasBuiltInWeatherChannels)
            Assert.DoesNotContain(plug.Channels,
                c => CodeplugValidator.NoaaFrequenciesHz.Contains(c.RxFrequency.Hz));
        else
            Assert.Contains(plug.Channels, c => c.RxFrequency == Frequency.FromMHz(162.550m));   // NOAA WX1
        foreach (var f in HamCallingFrequencies.For(caps))
            Assert.Contains(plug.Channels, c => c.RxFrequency == Frequency.FromMHz(f.MHz));
    }
}
