using Plugmatic.Core.Model;
using Plugmatic.Radios.Ha1g;
using Plugmatic.Radios.Ha1g.Format;
using Plugmatic.Radios.Ha1g.Protocol;

namespace Plugmatic.Tests;

/// <summary>
/// Things true of the HA1G alone. The shared conformance suite already covers power steps,
/// receive-only survival, memory positions, idempotence and semantic preservation, and none
/// of that is restated here. [docs/radio-conformance.md]
///
/// The frame fixtures are verbatim bytes from the 2026-08-23 capture of the wire between
/// CHIRP and this radio, so these tests execute ha1g-protocol.md rather than paraphrasing it.
/// </summary>
public class Ha1gProtocolTests
{
    // The host's opening frame, exactly as it went out. [protocol §4.1]
    private const string HelloTx =
        "5244545001000000000000002F000000000001004841314720000000000000000000000000000000" +
        "000000000000000000000000000000000000000000F0BAFF";

    // The radio's reply. [protocol §4.1]
    private const string HelloRx =
        "524454500100000000000000260000010000010048413147202D3030303030303030303030303030" +
        "30303030302D5043422D30318323FF";

    // "read block 0 of section 0x08". [protocol §4.2]
    private const string ReadRequest = "52445450010000000000000008000802000001000000E2F8FF";

    // [protocol §4.4]
    private const string Teardown = "52445450010000000000000007006F00000001000008B7FF";

    private static byte[] Hex(string s) => Convert.FromHexString(s);

    [Theory]
    [InlineData(HelloTx)]
    [InlineData(HelloRx)]
    [InlineData(ReadRequest)]
    [InlineData(Teardown)]
    public void Captured_frames_carry_the_crc_we_compute(string hex)
    {
        var frame = Hex(hex);
        int length = frame[12] | frame[13] << 8;
        int end = 14 + length;

        Assert.Equal(end + 3, frame.Length);
        Assert.Equal(0xFF, frame[^1]);
        // CRC-16/ARC over magic..payload, stored little-endian. Fitted against all 118
        // captured frames; nothing else in the catalogue matches. [protocol §2]
        ushort stored = (ushort)(frame[end] | frame[end + 1] << 8);
        Assert.Equal(stored, Ha1gProtocol.Crc16Arc(frame.AsSpan(0, end)));
    }

    [Fact]
    public void The_hello_we_build_is_the_hello_that_was_captured()
    {
        // cmd 0x00, op 0x00, index 0, count 1, then "HA1G " NUL-padded to 41 bytes.
        var payload = new byte[6 + 41];
        payload[4] = 1;
        "HA1G "u8.CopyTo(payload.AsSpan(6));

        Assert.Equal(Hex(HelloTx), Ha1gProtocol.BuildFrame(payload));
    }

    [Fact]
    public void A_read_request_names_its_block_in_the_payload_not_the_header()
    {
        // The asymmetry that is easy to get backwards: a request's index/count fields are its
        // own (0 and 1) and the wanted block number travels in the data. [protocol §4.2]
        var payload = new byte[8];
        payload[0] = 0x08;
        payload[1] = 0x02;
        payload[4] = 1;                      // count = 1
        payload[6] = 0;                      // block 0
        Assert.Equal(Hex(ReadRequest), Ha1gProtocol.BuildFrame(payload));
    }

    [Fact]
    public void Only_the_sections_the_vendor_tool_writes_are_writable()
    {
        // Five of the ten sections are never sent. Three of those are the radio's own
        // identity and version, which it reads and leaves alone. Sending a section the
        // vendor tool never sends is the move that destroyed a codeplug twice on the
        // AnyTone. [protocol §5]
        var writable = Layout.Sections.Where(s => s.IsWritable).Select(s => s.Command).ToArray();
        Assert.Equal<byte[]>([0x06, 0x07, 0x08, 0x0C, 0x0F], writable);

        // Two sections go out longer than they come back, zero-filled. [protocol §5.2]
        Assert.Equal(3202, Layout.SectionOf(0x07).WriteLength);
        Assert.Equal(842, Layout.SectionOf(0x0F).WriteLength);
        foreach (var s in Layout.Sections.Where(s => s.IsWritable))
            Assert.True(s.WriteLength >= s.Length,
                $"section 0x{s.Command:X2} would be written shorter than it reads");
    }

    [Fact]
    public void The_write_path_is_open_and_the_anchors_that_earned_it_are_present()
    {
        // `SupportsWrite` flipped once the ladder was finished, not once the protocol worked.
        // The gate that held it longest was the safety one: a receive-only channel confirmed
        // by PTT, because NOAA must never transmit and the encoding had rested on a single
        // differential until then. [ha1g-format.md §7]
        Assert.True(Ha1gRadio.Instance.SupportsWrite);

        var anchors = Ha1gRadio.Instance.Codec.Anchors;
        foreach (var table in new[] { "CTCSS", "DCS", "TX permission" })
            Assert.True(anchors.Count(a => a.Table == table) >= 2,
                $"{table} should have two anchors before this radio writes; it has " +
                anchors.Count(a => a.Table == table));
    }

    [Fact]
    public void A_write_warns_about_the_unlock_it_cannot_restore()
    {
        // The amateur unlock is a boot key sequence, not a codeplug field. A `--plug` write
        // preserves whatever state the radio was in, because settings are passthrough over a
        // fresh pre-write backup — but restoring an *old* image reverts to that image's lock
        // state, and the symptom is every channel correct and transmit silently gone. That
        // cost a long detour once. [ha1g-format.md §5.1]
        var note = Ha1gRadio.Instance.PostWriteNote;
        Assert.False(string.IsNullOrWhiteSpace(note));
        Assert.Contains("--image", note!, StringComparison.Ordinal);
        Assert.Contains("PTT", note!, StringComparison.Ordinal);
    }

    [Fact]
    public void The_radio_wants_both_control_lines_asserted()
    {
        // With RTS low — the default every other radio here wants — this radio answers the
        // hello with complete silence. Found the hard way. [protocol §1]
        Assert.True(Ha1gRadio.Instance.DtrOnOpen);
        Assert.True(Ha1gRadio.Instance.RtsOnOpen);
        Assert.Equal(115200, Ha1gRadio.Instance.BaudRate);
    }

    [Fact]
    public void The_section_table_sums_to_the_image_size()
    {
        Assert.Equal(50380, Layout.ImageSize);
        Assert.Equal(Layout.ImageSize, Layout.Sections.Sum(s => s.Length));
        // Both modelled sections' arithmetic closes exactly on their observed length, which
        // is what fixes the record counts. [format §3, §4]
        Assert.Equal(43136, Layout.ChannelRecords + Layout.ChannelSlots * Layout.ChannelRecordSize);
        Assert.Equal(2338, Layout.ZoneRecords + Layout.ZoneSlots * Layout.ZoneRecordSize);
    }
}

/// <summary>Tone words and the record layout, per ha1g-format.md §3.</summary>
public class Ha1gToneTests
{
    /// <summary>
    /// Every value the format doc claims, including the two that came off the radio's own
    /// factory codeplug rather than from a differential.
    ///
    /// These are *not* hardware anchors — nobody has read them off the display — and they must
    /// not be mistaken for them. They pin the codec to the documented encoding, which is a
    /// different and weaker claim. [format §7]
    /// </summary>
    [Theory]
    [InlineData(0x0000, "none")]
    [InlineData(0x43E8, "100.0")]      // diff: CTCSS 100.0
    [InlineData(0x429E, "67.0")]       // diff: bottom of the CTCSS table
    [InlineData(0x49ED, "254.1")]      // diff: top of the CTCSS table
    [InlineData(0x8013, "D023N")]      // diff: bottom of the DCS table
    [InlineData(0x81EC, "D754N")]      // diff: top of the DCS table
    [InlineData(0x80B3, "D263N")]      // factory data, channel RU-HIGH
    [InlineData(0x8125, "D445N")]      // factory data, channel RU-LOW
    [InlineData(0xC0B3, "D263I")]      // diff: polarity is bit 14, not bit 9
    public void Tone_words_decode_as_documented(int word, string expected)
    {
        Assert.Equal(expected, ToneCodec.Decode((ushort)word).ToString());
    }

    [Theory]
    [InlineData(0x43E8)]
    [InlineData(0x8013)]
    [InlineData(0x81EC)]
    [InlineData(0xC0B3)]
    public void Tone_words_round_trip(int word)
    {
        Assert.Equal((ushort)word, ToneCodec.Encode(ToneCodec.Decode((ushort)word)));
    }

    [Fact]
    public void Polarity_is_bit_14_and_changes_nothing_else()
    {
        // The DM-32 keeps this flag at bit 9, and the value there was once a guess that
        // inverted every DCS channel's meaning. Inverting must move exactly one bit.
        ushort normal = ToneCodec.Encode(SelectiveCall.Dcs(0xB3, inverted: false));
        ushort inverted = ToneCodec.Encode(SelectiveCall.Dcs(0xB3, inverted: true));
        Assert.Equal(0x4000, normal ^ inverted);
    }

    [Fact]
    public void Ctcss_and_dcs_are_told_apart_by_the_top_two_bits()
    {
        // A DCS code and a CTCSS tone can hold the same low bits; only the type field
        // separates them, which is the failure the UV-5R hit from the other direction.
        Assert.Equal(ToneKind.Ctcss, ToneCodec.Decode(0x4013).Kind);
        Assert.Equal(ToneKind.Dcs, ToneCodec.Decode(0x8013).Kind);
    }
}

/// <summary>
/// Codec behaviour that is specific to this radio's format: allocation by index table, the
/// VFO offset, and the normalisations a real image goes through.
/// </summary>
public class Ha1gCodecTests
{
    private static byte[]? RealImage() => Conformance.RealImage(Ha1gRadio.Instance);

    [Fact]
    public void Allocation_comes_from_the_index_table_not_from_populated_records()
    {
        if (RealImage() is not { } image) return;   // needs a real read; see ConformanceCoverage

        var plug = Ha1gCodec.Instance.Decode(image);

        // The unit this was written against had 35 allocated records — 3 VFOs and 32
        // memories — and 18 further records still holding complete, plausible-looking
        // channels the radio had deleted. Walking records instead of the table reads 50.
        // [format §3.1]
        Assert.Equal(32, plug.Channels.Count);
        Assert.DoesNotContain(plug.Channels, c => c.Name.StartsWith("Channel-", StringComparison.Ordinal));
        Assert.DoesNotContain(plug.Channels, c => c.Name.StartsWith("VFO-", StringComparison.Ordinal));
    }

    [Fact]
    public void Memory_one_is_record_three_because_the_first_three_are_vfos()
    {
        if (RealImage() is not { } image) return;   // needs a real read; see ConformanceCoverage

        var plug = Ha1gCodec.Instance.Decode(image);
        var first = plug.Channels[0];
        Assert.Equal("GMRS-01", first.Name);
        Assert.Equal(Layout.FirstMemoryRecord, first.MemoryIndex);      // record 3, memory 1
        Assert.Equal(462_562_500ul, first.RxFrequency.Hz);
    }

    [Fact]
    public void The_two_toned_channels_decode_to_the_codes_chirp_also_reads()
    {
        if (RealImage() is not { } image) return;   // needs a real read; see ConformanceCoverage

        var plug = Ha1gCodec.Instance.Decode(image);
        var high = Assert.IsType<AnalogChannel>(plug.FindChannel("RU-HIGH"));
        var low = Assert.IsType<AnalogChannel>(plug.FindChannel("RU-LOW"));

        // A second decoder reading the same bytes the same way. Still not a display reading —
        // that debt is recorded in ha1g-format.md §7.
        Assert.Equal("D263N", high.TxTone.ToString());
        Assert.Equal("D263N", high.RxTone.ToString());
        Assert.Equal("D445N", low.TxTone.ToString());
        Assert.Equal("D445N", low.RxTone.ToString());
    }

    [Fact]
    public void Bandwidth_and_power_follow_the_gmrs_channel_classes()
    {
        if (RealImage() is not { } image) return;   // needs a real read; see ConformanceCoverage

        var plug = Ha1gCodec.Instance.Decode(image);
        // The 467 MHz interstitials are the narrow, low-power ones; the 462 MHz channels are
        // wide and full power. Not evidence about the bits, but it would be a loud coincidence.
        foreach (var name in new[] { "GMRS-08", "GMRS-09", "GMRS-14" })
        {
            var ch = Assert.IsType<AnalogChannel>(plug.FindChannel(name));
            Assert.False(ch.WideBandwidth);
            Assert.Equal(PowerLevel.Low, ch.Power);
        }
        foreach (var name in new[] { "GMRS-01", "GMRS-15", "GMRS-22" })
        {
            var ch = Assert.IsType<AnalogChannel>(plug.FindChannel(name));
            Assert.True(ch.WideBandwidth);
            Assert.Equal(PowerLevel.High, ch.Power);
        }
    }

    [Fact]
    public void Repeater_channels_keep_their_split_and_zones_keep_their_members()
    {
        if (RealImage() is not { } image) return;   // needs a real read; see ConformanceCoverage

        var plug = Ha1gCodec.Instance.Decode(image);
        var rpt = Assert.IsType<AnalogChannel>(plug.FindChannel("RPT-01"));
        Assert.Equal(462_550_000ul, rpt.RxFrequency.Hz);
        Assert.Equal(467_550_000ul, rpt.TxFrequency.Hz);

        // Zone members are record indices, not display channel numbers, and the "RU" zone is
        // the cheapest place on this radio to check that. [format §4]
        var ru = plug.Zones.Single(z => z.Name == "RU");
        Assert.Equal(["RU-HIGH", "RU-LOW"], ru.ChannelNames);
    }

    [Fact]
    public void Re_encoding_a_real_image_normalises_only_padding_and_a_broken_zone_count()
    {
        if (RealImage() is not { } image) return;   // needs a real read; see ConformanceCoverage

        var plug = Ha1gCodec.Instance.Decode(image);
        var again = Ha1gCodec.Instance.Encode(plug, image);

        // Two normalisations, both deliberate:
        //  - names: the radio ships both space- and NUL-padded, one had to be picked, NUL won;
        //  - zone member lists: see the repair asserted below.
        // Nothing else may move.
        for (int i = 0; i < image.Length; i++)
        {
            if (image[i] == again[i]) continue;
            if (InNameField(i))
            {
                Assert.Equal(0x20, image[i]);
                Assert.Equal(0x00, again[i]);
                continue;
            }
            Assert.True(InZoneMemberList(i),
                $"offset 0x{i:X5} changed ({image[i]:X2} -> {again[i]:X2}) and is neither name " +
                "padding nor a zone member list");
        }
    }

    [Fact]
    public void A_zone_whose_count_overruns_its_real_members_is_repaired()
    {
        if (RealImage() is not { } image) return;

        // This radio's own factory codeplug is wrong here: zone "5W 20kHz" declares 18
        // members, and only the first 15 are channel records. The last three are leftover
        // text — the bytes spell "-1neZo" — sitting in the member array from some earlier
        // codeplug. Writing that count back would leave the zone selector pointing at
        // records that do not exist, which is the AnyTone's "No Valid Chan!" failure.
        int zone0 = Layout.ZoneOffset(0);
        Assert.Equal(18, image[zone0 + Layout.ZnCount] | image[zone0 + Layout.ZnCount + 1] << 8);

        var plug = Ha1gCodec.Instance.Decode(image);
        var wide = plug.Zones.Single(z => z.Name == "5W 20kHz");
        Assert.Equal(15, wide.ChannelNames.Count);
        Assert.Equal("GMRS-01", wide.ChannelNames[0]);
        Assert.Equal("GMRS-22", wide.ChannelNames[^1]);

        var again = Ha1gCodec.Instance.Encode(plug, image);
        Assert.Equal(15, again[zone0 + Layout.ZnCount] | again[zone0 + Layout.ZnCount + 1] << 8);
    }

    /// <summary>True when a packed-image offset lands in a channel or zone name field.</summary>
    private static bool InNameField(int offset)
    {
        int channels = offset - Layout.OffsetOf(Layout.ChannelsCommand) - Layout.ChannelRecords;
        if (channels >= 0 && channels < Layout.ChannelSlots * Layout.ChannelRecordSize)
            return channels % Layout.ChannelRecordSize < Layout.ChNameLength;

        int zones = offset - Layout.OffsetOf(Layout.ZonesCommand) - Layout.ZoneRecords;
        if (zones >= 0 && zones < Layout.ZoneSlots * Layout.ZoneRecordSize)
            return zones % Layout.ZoneRecordSize < Layout.ZnNameLength;

        return false;
    }

    /// <summary>True when the offset is a zone's member count or one of its member slots.</summary>
    private static bool InZoneMemberList(int offset)
    {
        int zones = offset - Layout.OffsetOf(Layout.ZonesCommand) - Layout.ZoneRecords;
        if (zones < 0 || zones >= Layout.ZoneSlots * Layout.ZoneRecordSize) return false;
        return zones % Layout.ZoneRecordSize >= Layout.ZnCount;
    }

    [Fact]
    public void Encoding_is_idempotent_once_the_padding_has_settled()
    {
        if (RealImage() is not { } image) return;   // needs a real read; see ConformanceCoverage

        var once = Ha1gCodec.Instance.Encode(Ha1gCodec.Instance.Decode(image), image);
        var twice = Ha1gCodec.Instance.Encode(Ha1gCodec.Instance.Decode(once), once);
        Assert.Equal(once, twice);
    }

    [Fact]
    public void Encoding_without_a_base_image_is_refused()
    {
        // Eight of the ten sections are settings this codec does not model; building from
        // nothing would blank the operator's scan lists, alarm text and general settings.
        var error = Assert.Throws<Ha1gFormatException>(() => Ha1gCodec.Instance.Encode(new Codeplug()));
        Assert.Contains("base image", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_generated_channel_gets_the_radios_defaults_not_zeros()
    {
        if (RealImage() is not { } image) return;   // needs a real read; see ConformanceCoverage

        var plug = new Codeplug();
        plug.Channels.Add(new AnalogChannel
        {
            Name = "TESTCHAN",
            RxFrequency = Frequency.FromMHz(146.520m),
            TxFrequency = Frequency.FromMHz(146.520m),
            SquelchLevel = 3,
        });
        var encoded = Ha1gCodec.Instance.Encode(plug, image);
        var rec = encoded.AsSpan(Layout.ChannelOffset(Layout.FirstMemoryRecord), Layout.ChannelRecordSize);

        // Zero is a bad default for three of these: it would mean a five-second transmit
        // timer and bind the channel to alarm system 0 and DTMF system 0. [format §3.7]
        Assert.Equal(0x24, rec[0x1D] & 0x3F);       // time-out timer 180 s
        Assert.Equal(0xFF, rec[0x21]);              // no alarm system
        Assert.Equal(0x0F, rec[0x22]);              // no DTMF system
        Assert.Equal(3, rec[0x1A]);                 // squelch as asked, not "always open"
    }

    [Fact]
    public void A_receive_only_channel_is_state_three_of_the_permission_field()
    {
        if (RealImage() is not { } image) return;   // needs a real read; see ConformanceCoverage

        var plug = new Codeplug();
        plug.Channels.Add(new AnalogChannel
        {
            Name = "WX1",
            RxFrequency = Frequency.FromMHz(162.550m),
            TxFrequency = Frequency.FromMHz(162.550m),
            TxPermit = TxPermit.Inhibited,
        });
        var encoded = Ha1gCodec.Instance.Encode(plug, image);
        var rec = encoded.AsSpan(Layout.ChannelOffset(Layout.FirstMemoryRecord), Layout.ChannelRecordSize);

        // NOAA and the 467 interstitials depend on this being right (I4, D9). [format §3.6]
        Assert.Equal(3, rec[0x1D] >> 6);
        var back = Ha1gCodec.Instance.Decode(encoded).FindChannel("WX1");
        Assert.Equal(TxPermit.Inhibited, back!.TxPermit);
    }
}
