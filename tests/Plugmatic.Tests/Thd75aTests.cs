using Plugmatic.Core.Build;
using Plugmatic.Core.Model;
using Plugmatic.Core.Validation;
using Plugmatic.Radios.Thd75a;
using Plugmatic.Radios.Thd75a.Format;

namespace Plugmatic.Tests;

/// <summary>
/// Things true of the TH-D75A alone. The shared conformance suite already covers power-step
/// ordering, name widths, receive-only survival, memory positions and per-radio validation of
/// a generated plug, and none of that is repeated here.
/// </summary>
public class Thd75aTests
{
    private static readonly Thd75aCodec Codec = Thd75aCodec.Instance;

    // ---------------------------------------------------------------- addressing

    /// <summary>
    /// Records are packed six to a 256-byte page with 16 bytes of padding, not laid out as a
    /// flat array of 40-byte records.
    ///
    /// This is the radio's most dangerous piece of geometry, because a flat stride of 40 is
    /// *right for the first six memories* and silently wrong afterwards. A decoder built that
    /// way reads memory 6 from inside memory 5's callsign fields and produces channels that
    /// look like data. Both layouts are pinned here so neither can drift into the other.
    /// </summary>
    [Theory]
    // Memory, expected offset. The first page matches a flat stride; nothing after it does.
    [InlineData(0, 0x4000)]
    [InlineData(1, 0x4028)]
    [InlineData(5, 0x40C8)]     // last record of page 0; a flat stride agrees this far
    [InlineData(6, 0x4100)]     // first of page 1 — a flat stride would say 0x40F0
    [InlineData(23, 0x43C8)]
    [InlineData(43, 0x4728)]
    [InlineData(100, 0x50A0)]
    [InlineData(131, 0x55C8)]
    public void Channel_records_are_page_aligned_six_to_a_page(int index, int expected) =>
        Assert.Equal(expected, Layout.ChannelOffset(index));

    [Fact]
    public void A_record_never_straddles_a_transfer_block()
    {
        for (int i = 0; i < Layout.MaxChannels; i++)
        {
            int start = Layout.ChannelOffset(i);
            int end = start + Layout.ChannelRecordSize - 1;
            Assert.Equal(start / Layout.BlockSize, end / Layout.BlockSize);
        }
    }

    [Fact]
    public void The_image_is_a_whole_number_of_transfer_blocks() =>
        Assert.Equal(0, Layout.ImageSize % Layout.BlockSize);

    // ---------------------------------------------------------------- write plan

    /// <summary>
    /// The write plan must reproduce the vendor tool's frames exactly: 1,680 body frames
    /// totalling 429,588 bytes, opening with 48 bytes at zero.
    ///
    /// These numbers come from a USBPcap capture of MCP-D75 programming this radio and are
    /// asserted rather than described because the plan is a **safety boundary**. The 70,892
    /// bytes it leaves out are regions the vendor tool reads and never writes; writing outside
    /// the list is the move that destroyed an operator's codeplug twice on the AnyTone.
    /// </summary>
    [Fact]
    public void The_write_plan_reproduces_the_captured_frames()
    {
        var frames = Layout.WriteFrames().ToList();
        Assert.Equal(1680, frames.Count);
        Assert.Equal(429588, frames.Sum(f => f.Length));
        Assert.Equal((0x000000, 0x30), frames[0]);
        Assert.Equal((0x000038, 200), frames[1]);
        Assert.Equal((0x000100, 256), frames[2]);
        Assert.Equal((0x07A200, 256), frames[^1]);
    }

    [Fact]
    public void Every_write_frame_lies_inside_a_writable_range()
    {
        foreach (var (address, length) in Layout.WriteFrames())
        {
            Assert.True(Layout.IsWritable(address), $"0x{address:X6} starts outside a writable range");
            Assert.True(Layout.IsWritable(address + length - 1),
                        $"0x{address:X6}+{length} runs past the end of its range");
        }
    }

    /// <summary>
    /// No frame straddles a 256-byte page, which is what the capture shows and what keeps a
    /// frame from spanning two flash pages.
    /// </summary>
    [Fact]
    public void No_write_frame_straddles_a_page()
    {
        foreach (var (address, length) in Layout.WriteFrames())
            Assert.Equal(address / Layout.BlockSize, (address + length - 1) / Layout.BlockSize);
    }

    /// <summary>
    /// The regions the vendor tool never writes, named. The big one at 0x015000 is where this
    /// radio keeps its APRS receive log, battery/status text and recently-used list — the same
    /// region that moved between two reads 25 minutes apart while the radio was in use.
    /// </summary>
    [Theory]
    [InlineData(0x000030)]   // 8 bytes the vendor tool steps around in both directions
    [InlineData(0x0003B4)]
    [InlineData(0x000768)]
    [InlineData(0x015000)]   // 64 KB: APRS log, status text, recently-used list
    [InlineData(0x020000)]
    [InlineData(0x04C000)]
    [InlineData(0x04CF00)]
    [InlineData(0x04E000)]
    [InlineData(0x04FF00)]
    public void Regions_the_vendor_tool_never_writes_stay_unwritable(int address) =>
        Assert.False(Layout.IsWritable(address));

    [Fact]
    public void The_unwritten_regions_total_what_the_capture_showed()
    {
        int writable = 0;
        for (int i = 0; i < Layout.ImageSize; i++) if (Layout.IsWritable(i)) writable++;
        Assert.Equal(429588, writable);
        Assert.Equal(70892, Layout.ImageSize - writable);
    }

    /// <summary>
    /// Re-encoding a real image reproduces it **byte for byte**.
    ///
    /// Stronger than the shared conformance check, which is deliberately semantic because most
    /// codecs here normalise something. This one does not need to: every field it does not
    /// model is carried through untouched, including the two that look like defaults and are
    /// really operator preferences — the per-memory tuning step, and the dormant offset a
    /// simplex memory keeps for the day it is switched back to duplex. Zeroing that offset
    /// decoded identically and passed every semantic check while quietly discarding it.
    /// </summary>
    [Fact]
    public void Re_encoding_a_real_image_is_byte_identical()
    {
        var image = Conformance.RealImage(Thd75aRadio.Instance);
        if (image is null) return;

        var again = Codec.Encode(Codec.Decode(image), image);
        Assert.Equal(image.Length, again.Length);
        int first = -1;
        for (int i = 0; i < image.Length; i++)
            if (image[i] != again[i]) { first = i; break; }
        Assert.True(first < 0,
            first < 0 ? "" : $"re-encode differs at 0x{first:X6}: {image[first]:X2} -> {again[first]:X2}");
    }

    [Fact]
    public void PREFLIGHT_gate9()
    {
        var plugPath = Environment.GetEnvironmentVariable("THD75A_PLUG");
        if (plugPath is null) return;
        var image = File.ReadAllBytes(Environment.GetEnvironmentVariable("THD75A_IMAGE")!);
        var ir = Plugmatic.Core.Model.IrYaml.Deserialize(File.ReadAllText(plugPath));
        var back = Codec.Decode(Codec.Encode(ir, image));

        var lines = new List<string>();
        foreach (var z in ir.Zones)
        {
            var b = back.Zones.FirstOrDefault(x => x.Name == z.Name);
            if (b is null) { lines.Add($"ZONE MISSING {z.Name}"); continue; }
            var only1 = z.ChannelNames.Except(b.ChannelNames).ToList();
            var only2 = b.ChannelNames.Except(z.ChannelNames).ToList();
            if (only1.Count > 0 || only2.Count > 0 || !z.ChannelNames.SequenceEqual(b.ChannelNames))
                lines.Add($"ZONE {z.Name}: n={z.ChannelNames.Count}->{b.ChannelNames.Count} " +
                          $"lost=[{string.Join(",", only1)}] gained=[{string.Join(",", only2)}] " +
                          $"orderOnly={only1.Count == 0 && only2.Count == 0}");
        }
        // Which channels appear in more than one zone in the source IR?
        var multi = ir.Zones.SelectMany(z => z.ChannelNames.Select(c => (c, z.Name)))
            .GroupBy(x => x.c).Where(g => g.Count() > 1)
            .Select(g => $"{g.Key} in [{string.Join(",", g.Select(x => x.Name))}]").ToList();
        lines.Add($"channels in multiple zones: {multi.Count}");
        lines.AddRange(multi.Take(8));
        File.WriteAllLines(Environment.GetEnvironmentVariable("THD75A_OUT")!, lines);
    }

    // ---------------------------------------------------------------- tones

    /// <summary>
    /// CTCSS is a **zero-based index** into the plain 50-tone EIA table, which starts at 67.0
    /// with no leading 62.5. The AnyTone's table has that extra entry and the missing offset
    /// put 71 channels one tone low, so the first and last entries are pinned as well as the
    /// working middle.
    ///
    /// Every pair below was read from the radio's own `ME` report for an occupied memory
    /// alongside a decode of the same bytes.
    /// </summary>
    [Theory]
    [InlineData(0, "67.0")]      // first entry: an off-by-one here is a shifted table
    [InlineData(6, "82.5")]      // memory 042, K0FNL UHF 14/17
    [InlineData(8, "88.5")]
    [InlineData(12, "100.0")]    // memory 023, W0UPS VHF BH
    [InlineData(18, "123.0")]    // memory 037, KB0VJJ receive tone
    [InlineData(20, "131.8")]    // memory 039, W7RF UHF FCSouth
    [InlineData(49, "254.1")]    // last entry: pins the far end of the table
    public void Ctcss_is_a_zero_based_index_into_the_standard_table(int index, string displayed) =>
        Assert.Equal(displayed, ToneCodec.DecodeCtcss(index).ToString());

    /// <summary>
    /// DCS is a **zero-based index** into the 104-code table, not the octal digits.
    ///
    /// This is the UV-5R bug exactly: there, raw 47 was decoded as D047 while the radio showed
    /// D263, and writing D047 would have programmed D263. Both indices below are far enough up
    /// the table that an index cannot be mistaken for the value it points at — 46 is D263 and
    /// 70 is D445, and neither resembles its own index. Taken from memories 130 and 131, whose
    /// stored indices the radio reports as `046` and `070`.
    /// </summary>
    [Theory]
    [InlineData(0, "D023N")]
    [InlineData(46, "D263N")]    // memory 130, GMRS RU-High
    [InlineData(70, "D445N")]    // memory 131, GMRS RU-Low
    [InlineData(103, "D754N")]
    public void Dcs_is_a_zero_based_index_into_the_standard_table(int index, string displayed) =>
        Assert.Equal(displayed, ToneCodec.DecodeDcs(index).ToString());

    [Fact]
    public void An_index_outside_either_table_decodes_to_no_tone()
    {
        Assert.Equal(SelectiveCall.None, ToneCodec.DecodeCtcss(50));
        Assert.Equal(SelectiveCall.None, ToneCodec.DecodeDcs(104));
        Assert.Equal(SelectiveCall.None, ToneCodec.DecodeCtcss(0xFF));
    }

    /// <summary>
    /// An inverted DCS code has no representation in the record, so it is refused rather than
    /// programmed as its normal-polarity twin. The whole DCS byte is an index into a table
    /// that has one entry per code and no polarity dimension.
    /// </summary>
    [Fact]
    public void An_inverted_dcs_code_is_refused_rather_than_programmed_normal()
    {
        Assert.NotNull(ToneCodec.EncodeDcs(SelectiveCall.Parse("D263N")));
        Assert.Null(ToneCodec.EncodeDcs(SelectiveCall.Parse("D263I")));
        Assert.False(Codec.Capabilities.SupportsInvertedDcs);
    }

    [Fact]
    public void A_tone_the_radio_does_not_have_is_refused_rather_than_rounded()
    {
        Assert.Equal(12, ToneCodec.EncodeCtcss(SelectiveCall.Ctcss(100.0m)));
        Assert.Null(ToneCodec.EncodeCtcss(SelectiveCall.Ctcss(101.0m)));
    }

    [Fact]
    public void Every_ctcss_and_dcs_index_round_trips_through_its_table()
    {
        for (int i = 0; i < ToneCodec.CtcssTenths.Length; i++)
            Assert.Equal(i, ToneCodec.EncodeCtcss(ToneCodec.DecodeCtcss(i)));
        for (int i = 0; i < ToneCodec.DcsCodes.Length; i++)
            Assert.Equal(i, ToneCodec.EncodeDcs(ToneCodec.DecodeDcs(i)));
    }

    // ---------------------------------------------------------------- capabilities

    /// <summary>
    /// The first radio here whose transmit power is not part of a channel. Anything that
    /// quietly flipped this back would restore the D9 GMRS power checks on a radio that cannot
    /// honour them, which is worse than not checking: it would report a cap as enforced.
    /// </summary>
    [Fact]
    public void Power_is_not_stored_per_channel()
    {
        Assert.False(Codec.Capabilities.PowerIsPerChannel);
        Assert.NotNull(Thd75aRadio.Instance.PostWriteNote);
        Assert.Contains("per band", Thd75aRadio.Instance.PostWriteNote);
    }

    /// <summary>
    /// The record has no transmit-inhibit field, so I4 stops being something the codeplug can
    /// carry. On a stock radio the hardware still enforces it — 162 MHz is outside 144-148 —
    /// but not on a unit with the extended-transmit modification, which is why the note has to
    /// name NOAA rather than gesture at the general problem.
    /// </summary>
    [Fact]
    public void No_channel_can_be_marked_receive_only()
    {
        Assert.False(Codec.Capabilities.SupportsTransmitInhibit);
        Assert.Contains("receive-only", Thd75aRadio.Instance.PostWriteNote!, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("NOAA", Thd75aRadio.Instance.PostWriteNote!);
    }

    /// <summary>
    /// No NOAA memories and no NOAA zone, because the radio has its own permanent weather
    /// group that cannot transmit. This is what actually closes the hazard the missing
    /// transmit-inhibit field would otherwise create.
    /// </summary>
    [Fact]
    public void No_noaa_channels_are_generated_because_the_radio_has_its_own()
    {
        Assert.True(Codec.Capabilities.HasBuiltInWeatherChannels);

        var plug = Conformance.SamplePlug(Codec.Capabilities);
        Assert.DoesNotContain(plug.Channels,
            c => Plugmatic.Core.Validation.CodeplugValidator.NoaaFrequenciesHz.Contains(c.RxFrequency.Hz));
        Assert.DoesNotContain(plug.Zones,
            z => z.Name == Plugmatic.Core.Validation.CodeplugValidator.NoaaZoneName);
    }

    /// <summary>
    /// The extended-transmit modification is what would have turned the missing inhibit field
    /// from moot into real — it puts 162 MHz inside the transmit range. That is precisely why
    /// the weather channels are left to the radio's own group.
    /// </summary>
    [Fact]
    public void The_extended_transmit_mod_brings_noaa_into_transmit_range()
    {
        var mod = Thd75aRadio.Instance.ExtendedTransmit;
        Assert.NotNull(mod);
        var noaa = Frequency.FromMHz(162.550m);
        Assert.False(Codec.Capabilities.InBand(noaa));                    // stock: cannot
        Assert.True(mod!.TxBands.Any(b => b.Contains(noaa)));             // modified: can
    }

    /// <summary>D-Star and no DMR — the reverse of every other radio in this project.</summary>
    [Fact]
    public void It_does_dstar_and_not_dmr()
    {
        Assert.True(Codec.Capabilities.SupportsDStar);
        Assert.False(Codec.Capabilities.SupportsDigital);
    }

    /// <summary>
    /// GMRS is receive-only on this radio: it hears 462/467 MHz and cannot transmit there.
    /// The other four radios all cover those frequencies, so this is the first time the
    /// distinction between "can receive" and "can transmit" has had teeth.
    /// </summary>
    [Fact]
    public void Gmrs_is_receivable_but_not_transmittable()
    {
        var caps = Codec.Capabilities;
        var gmrs = Frequency.FromMHz(462.5625m);
        Assert.True(caps.CanReceive(gmrs));
        Assert.False(caps.InBand(gmrs));
    }

    [Fact]
    public void It_receives_far_below_its_transmit_bands()
    {
        var caps = Codec.Capabilities;
        Assert.True(caps.CanReceive(Frequency.FromMHz(0.5m)));    // the AM broadcast band
        Assert.True(caps.CanReceive(Frequency.FromMHz(14.286m))); // 20 m
        Assert.False(caps.InBand(Frequency.FromMHz(14.286m)));
    }

    /// <summary>
    /// The `PC` power index runs **high to low**. Ascending order is the natural assumption and
    /// is wrong at both ends simultaneously — asking for the lowest power would transmit at the
    /// highest. Both endpoints are display-anchored; the middle two follow from the ordering.
    /// </summary>
    [Theory]
    [InlineData(0, PowerLevel.High)]        // band A displaying H reported `PC 0,0`
    [InlineData(1, PowerLevel.Medium)]
    [InlineData(2, PowerLevel.Low)]
    [InlineData(3, PowerLevel.ExtraLow)]    // band B displaying EL reported `PC 1,3`
    public void The_power_index_runs_high_to_low(int index, PowerLevel expected) =>
        Assert.Equal(expected, PowerCodec.Decode(index));

    [Fact]
    public void Every_declared_power_step_has_a_wire_index_and_back()
    {
        foreach (var step in Codec.Capabilities.PowerSteps)
        {
            var index = PowerCodec.Encode(step.Level);
            Assert.NotNull(index);
            Assert.Equal(step.Level, PowerCodec.Decode(index!.Value));
        }
        Assert.Null(PowerCodec.Decode(4));
    }

    /// <summary>
    /// The 0.5 W the 467 MHz interstitials are rated for is exactly this radio's Low step, so
    /// the figure the operator is told to dial in by hand is the one the IR asks for.
    /// </summary>
    [Fact]
    public void The_low_step_is_the_467_interstitial_rating() =>
        Assert.Equal(PowerLevel.Low, Codec.Capabilities.PowerNearestWatts(0.5m));

    // ---------------------------------------------------------------- extended transmit

    /// <summary>
    /// The modification is described by the radio but must never be baked into the declared
    /// bands: those are the stock claim, and a stock unit handed a modified unit's plug would
    /// silently refuse to transmit.
    /// </summary>
    [Fact]
    public void The_modification_is_described_but_not_declared_as_capability()
    {
        var mod = Thd75aRadio.Instance.ExtendedTransmit;
        Assert.NotNull(mod);
        Assert.Contains("worldwidedx.com", mod!.Reference);

        var gmrs = Frequency.FromMHz(462.5625m);
        Assert.False(Codec.Capabilities.InBand(gmrs));                        // stock: cannot transmit
        Assert.True(mod.TxBands.Any(b => b.Contains(gmrs)));                  // modified: can
    }

    /// <summary>
    /// I4 is not a band check. NOAA sits at 162 MHz, which the modification brings inside the
    /// transmit range — and it must stay receive-only regardless, because it always is.
    /// </summary>
    [Fact]
    public void Noaa_stays_receive_only_even_when_the_modification_puts_it_in_band()
    {
        var mod = Thd75aRadio.Instance.ExtendedTransmit!;
        var caps = Codec.Capabilities with { TxBands = mod.TxBands };
        var noaa = new Frequency(CodeplugValidator.NoaaFrequenciesHz[0]);
        Assert.True(caps.InBand(noaa));   // the band check now passes...

        var channel = new AnalogChannel
        {
            Name = "NOAA WX1",
            RxFrequency = noaa,
            TxFrequency = noaa,
            TxPermit = TxPermit.Allowed,
        };
        // ...and I4 still refuses it.
        Assert.Contains(CodeplugValidator.FrequencyClassErrors(channel, caps),
                        e => e.Contains("I4"));
    }

    /// <summary>
    /// The caveat is the only place the 0.5 W interstitial limit is stated for this radio, so
    /// it has to name the steps rather than gesture at the problem.
    /// </summary>
    [Fact]
    public void The_modification_caveat_names_the_steps_to_use_by_hand()
    {
        var caveat = Thd75aRadio.Instance.ExtendedTransmit!.Caveat;
        Assert.Contains("0.5 W", caveat);
        Assert.Contains("L (0.5 W)", caveat);
        Assert.Contains("EL (0.05 W)", caveat);
    }

    /// <summary>
    /// The description reaches the builder on an **undeclared** unit, which is the whole
    /// point: that is the build whose GMRS comes out receive-only and whose operator has
    /// somewhere to go. Declaring it is what moves the bands.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_modification_is_described_to_the_builder_either_way(bool declared)
    {
        var mod = Thd75aRadio.Instance.ExtendedTransmit!;
        var caps = Plugmatic.Cli.Commands.Common.WithModification(Codec.Capabilities, mod, declared);
        var gmrs = Frequency.FromMHz(462.5625m);

        Assert.Same(mod, caps.AvailableExtendedTransmit);
        Assert.Equal(declared, caps.InBand(gmrs));
        // Advice is offered only where it would change the answer: once the bands have moved,
        // there is nothing left to suggest.
        Assert.Equal(!declared, caps.ModificationWouldReach(gmrs));
    }

    /// <summary>
    /// A radio that receives GMRS and cannot transmit there is a stock TH-D75A, not a
    /// TH-D75A — so the build note says which, and where the modification is written up.
    /// Without this the operator is told a limit and given no route past it.
    /// </summary>
    [Fact]
    public void The_rx_only_gmrs_note_names_the_modification_and_where_to_read_about_it()
    {
        var mod = Thd75aRadio.Instance.ExtendedTransmit!;
        var caps = Plugmatic.Cli.Commands.Common.WithModification(
            Codec.Capabilities, mod, declared: false);

        var note = Assert.Single(BuildGmrs(caps, txAcknowledged: true).Notes,
                                 n => n.StartsWith("GMRS channels are RX-only"));
        Assert.Contains(mod.Name, note);
        Assert.Contains(mod.Reference, note);
        Assert.Contains("extended-tx enable --radio thd75a", note);
    }

    /// <summary>
    /// And with the modification declared, the channels are actually transmit-enabled — the
    /// note is advice about a thing that works, not a consolation prize.
    /// </summary>
    [Fact]
    public void Declaring_the_modification_makes_gmrs_transmit_enabled()
    {
        var mod = Thd75aRadio.Instance.ExtendedTransmit!;
        var caps = Plugmatic.Cli.Commands.Common.WithModification(
            Codec.Capabilities, mod, declared: true);

        var result = BuildGmrs(caps, txAcknowledged: true);
        var gmrs1 = result.Codeplug.FindChannel("GMRS 1")!;
        Assert.Equal(TxPermit.Allowed, gmrs1.TxPermit);
        Assert.DoesNotContain(result.Notes, n => n.StartsWith("GMRS channels are RX-only"));
    }

    /// <summary>The GMRS half of a build, with no repeaters to get in the way.</summary>
    private static BuildResult BuildGmrs(RadioCapabilities caps, bool txAcknowledged) =>
        new CodeplugBuilder(caps, new GeneralSettings { RadioId = 3121234, Callsign = "W0XYZ" })
            .Build([], BuildProfile.ColoradoDefault(),
                   new GmrsPolicy(txAcknowledged, txAcknowledged ? "2026-08-01T00:00:00Z" : null));

    /// <summary>
    /// The note printed after a write has to carry the same route as the build note, for the
    /// operator who reads one and not the other — this is the HA1G's boot-sequence note in a
    /// different key: a per-unit fact no codeplug can hold, so the note is the only place it
    /// can be said.
    /// </summary>
    [Fact]
    public void The_post_write_note_explains_that_gmrs_transmit_is_a_hardware_modification()
    {
        var note = Thd75aRadio.Instance.PostWriteNote!;
        Assert.Contains("GMRS", note);
        Assert.Contains("R2", note);
        Assert.Contains(Thd75aRadio.Instance.ExtendedTransmit!.Reference, note);
        // Whole and on one line: the operator is meant to paste it.
        Assert.Contains("plugmatic config extended-tx enable --radio thd75a\n", note);
    }

    // ---------------------------------------------------------------- D-Star

    /// <summary>
    /// A D-Star address is a callsign in the first seven characters and a **module letter in
    /// the eighth**. The interior padding is not cosmetic: `W0QEY  B` and `W0QEYB` are not the
    /// same address, and only the first one keys the repeater.
    /// </summary>
    [Theory]
    [InlineData("W0QEY", 'B', "W0QEY  B")]
    [InlineData("K0HRV", 'C', "K0HRV  C")]
    [InlineData("W0QEY", 'G', "W0QEY  G")]
    [InlineData("KE0VUW", 'B', "KE0VUW B")]
    [InlineData("WA1ABCD", 'B', "WA1ABCDB")]   // a full seven leaves no padding
    public void A_dstar_address_pads_the_callsign_and_puts_the_module_eighth(
        string callsign, char module, string expected) =>
        Assert.Equal(expected, DStarChannel.Address(callsign, module));

    /// <summary>
    /// The module letter follows the band, so it is derived from the repeater's output rather
    /// than supplied. A channel naming the right repeater with the wrong letter looks correct
    /// everywhere and keys nothing.
    /// </summary>
    [Theory]
    [InlineData(145.385, 'C')]
    [InlineData(446.8125, 'B')]
    [InlineData(1287.9125, 'A')]
    public void The_dstar_module_letter_comes_from_the_band(double outputMHz, char expected)
    {
        var r = new Repeater
        {
            Callsign = "W0QEY",
            Output = Frequency.FromMHz((decimal)outputMHz),
            Input = Frequency.FromMHz((decimal)outputMHz - 5m),
        };
        Assert.Equal(expected, r.DStarModule);
    }

    [Fact]
    public void A_band_with_no_dstar_module_letter_yields_null()
    {
        var r = new Repeater
        {
            Callsign = "W0TX",
            Output = Frequency.FromMHz(53.09m),      // 6 m: D-Star assigns it no letter
            Input = Frequency.FromMHz(52.09m),
        };
        Assert.Null(r.DStarModule);
    }

    // ---------------------------------------------------------------- image-backed

    /// <summary>
    /// Decode against a real image read off this radio, when the machine has one. A synthetic
    /// fixture cannot carry the erased slots, the odd factory values or the unmodelled bytes
    /// that this asserts on.
    /// </summary>
    [Fact]
    public void A_real_image_decodes_into_channels_zones_and_no_dmr()
    {
        var image = Conformance.RealImage(Thd75aRadio.Instance);
        if (image is null) return;   // no radio on this machine; ConformanceCoverage says so

        var plug = Codec.Decode(image);
        Assert.NotEmpty(plug.Channels);
        Assert.Empty(plug.Channels.OfType<DigitalChannel>());

        // The radio numbers memories from 000 and the codec keeps that numbering, gaps and
        // all: this operator's plug runs 0-43 and then 100-131.
        Assert.All(plug.Channels, c => Assert.NotNull(c.MemoryIndex));
        Assert.Equal(plug.Channels.Select(c => c.MemoryIndex).OrderBy(i => i),
                     plug.Channels.Select(c => c.MemoryIndex));

        // Zones come from the radio's memory groups, and only groups with members appear.
        Assert.All(plug.Zones, z => Assert.NotEmpty(z.ChannelNames));
    }

    /// <summary>
    /// Tone squelch sends the tone as well as gating on it. This is the bug the first
    /// cross-check against the radio's own reports caught: thirteen repeater channels decoded
    /// with no transmit tone, which is a plug that lists correctly and opens no repeater.
    /// </summary>
    [Fact]
    public void A_tone_squelch_channel_transmits_its_tone_as_well_as_receiving_it()
    {
        var image = Conformance.RealImage(Thd75aRadio.Instance);
        if (image is null) return;

        // Stated as an implication rather than an equality, because a cross-tone channel
        // legitimately carries two different tones — this operator's image has one, on
        // KB0VJJ. What must never happen is a receive tone with nothing to transmit.
        var withRxTone = Codec.Decode(image).Channels.OfType<AnalogChannel>()
            .Where(c => c.RxTone.Kind != ToneKind.None)
            .ToList();
        if (withRxTone.Count == 0) return;   // an image with no toned channel proves nothing

        Assert.All(withRxTone, c => Assert.NotEqual(ToneKind.None, c.TxTone.Kind));
    }
}
