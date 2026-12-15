using Plugmatic.Core.Model;
using Plugmatic.Core.Validation;
using Plugmatic.Radios;
using Plugmatic.Radios.Dm32uvRf;
using Plugmatic.Radios.Dm32uvRf.Format;
using Plugmatic.Radios.Dm32uvRf.Protocol;

namespace Plugmatic.Tests;

/// <summary>
/// The DM-32UV on RadioFoundry firmware. What is true of every radio is in the conformance
/// suite; these are the things true of this one alone — its wire protocol, where its image
/// lives in the data flash, and the byte-level facts of the open-firmware layout.
/// </summary>
public class Dm32uvRfProtocolTests
{
    private static Dm32uvRfProtocol Protocol() =>
        new() { OpenSettleMs = 0, ReplyTimeoutMs = 50, CommitTimeoutMs = 50, DrainQuietMs = 1 };

    private static byte[] SampleImage() =>
        Dm32uvRfCodec.Instance.Encode(Conformance.SamplePlug(Dm32uvRfCodec.Instance.Capabilities));

    /// <summary>A radio holding the sample plug, with recognisable bytes everywhere a write must not reach.</summary>
    private static FakeRadioFoundry LoadedRadio(byte[]? image = null)
    {
        var radio = new FakeRadioFoundry();
        radio.LoadImage(image ?? SampleImage());
        radio.Poke(0x001000, Stock);                  // the stock codeplug and calibration area
        radio.Poke(0x710000, Own);                    // decoded calibration copy, settings, journal
        return radio;
    }

    private static readonly byte[] Stock = [.. Enumerable.Repeat((byte)0x5C, 0x2000)];
    private static readonly byte[] Own = [.. Enumerable.Repeat((byte)0xA7, 0x10000)];

    private static void AssertNothingElseTouched(FakeRadioFoundry radio)
    {
        Assert.Equal(Stock, radio.Peek(0x001000, Stock.Length));
        Assert.Equal(Own, radio.Peek(0x710000, Own.Length));
        Assert.All(radio.PreparedSectors, s => Assert.True(
            s is >= 0x700 and < 0x710 or >= 0x720 and < 0xF00, $"sector 0x{s:X} is outside the image"));
        Assert.DoesNotContain(0x70Eu, radio.PreparedSectors);     // the settings area [protocol §6.1]
        Assert.Equal(0, radio.Reboots);
    }

    [Fact]
    public async Task Identify_reports_the_board_name_and_the_firmware_build()
    {
        var radio = LoadedRadio();
        var id = await Protocol().IdentifyAsync(radio, default);

        Assert.Equal("DM-32UV", id.Model);
        Assert.Contains(Dm32uvRfRadio.Instance.IdentifiesAs, m => m == id.Model);
        Assert.Contains("59fa5a15", id.FirmwareVersion);
        Assert.Contains("radio type 6", id.FirmwareVersion);
        Assert.Equal("20261215010035", id.BuildDate);
        Assert.Equal(0x700000u, id.CodeplugMemoryStart);
        Assert.Equal(46 * 2, id.RawIdentifyHex.Length);
    }

    [Fact]
    public async Task Identify_names_a_release_when_the_build_has_one()
    {
        // Only a build made from a release tag carries a name; every build carries its commit.
        var development = await Protocol().IdentifyAsync(LoadedRadio(), default);
        Assert.StartsWith("RadioFoundry 59fa5a15", development.FirmwareVersion);

        var tagged = new FakeRadioFoundry { Release = "v26.11" };
        tagged.LoadImage(SampleImage());
        var release = await Protocol().IdentifyAsync(tagged, default);
        Assert.StartsWith("RadioFoundry v26.11 (59fa5a15)", release.FirmwareVersion);
    }

    [Fact]
    public async Task A_reply_that_names_no_board_identifies_nothing()
    {
        var radio = new FakeRadioFoundry { Board = null };
        await Assert.ThrowsAsync<Dm32uvRfProtocolException>(() => Protocol().IdentifyAsync(radio, default));
        Assert.DoesNotContain(radio.Requests, r => r.StartsWith('R') || r.StartsWith('X'));
    }

    [Fact]
    public async Task Another_board_is_reported_as_itself_and_asked_nothing_more()
    {
        // The model gate in RadioSession turns it away; the protocol must not go probing a
        // radio it was not written for on the way there.
        var radio = new FakeRadioFoundry { Board = "DM-1701" };
        var id = await Protocol().IdentifyAsync(radio, default);

        Assert.Equal("DM-1701", id.Model);
        Assert.DoesNotContain(Dm32uvRfRadio.Instance.IdentifiesAs, m => m == id.Model);
        Assert.DoesNotContain(radio.Requests, r => r.StartsWith("R 1 ") || r.StartsWith("R 2 "));
    }

    [Fact]
    public async Task A_radio_that_does_not_answer_the_debug_link_is_not_identified()
    {
        // Stock firmware, or a RadioFoundry build without the debug link: either way there is
        // no board name, and the radio type alone is shared with unrelated radios.
        var radio = new FakeRadioFoundry { DebugLink = false };
        var protocol = Protocol();
        var e = await Assert.ThrowsAsync<Dm32uvRfProtocolException>(() => protocol.IdentifyAsync(radio, default));

        Assert.Contains("--radio dm32uv", e.Message);
        Assert.DoesNotContain(radio.Requests, r => r.StartsWith('R') || r.StartsWith('X'));

        // And a radio that never spoke CPS is not sent a CPS close on the way out.
        await protocol.EndSessionAsync(radio, default);
        Assert.DoesNotContain(radio.Requests, r => r.StartsWith('C'));
    }

    [Fact]
    public async Task Identify_refuses_a_radio_whose_image_is_not_where_writes_would_go()
    {
        // The offset is the one assumption a write cannot survive being wrong about.
        var radio = new FakeRadioFoundry { EepromBase = 0x800000 };
        radio.LoadImage(SampleImage());
        radio.Poke(0x800080, new byte[0x88]);

        var e = await Assert.ThrowsAsync<Dm32uvRfProtocolException>(() => Protocol().IdentifyAsync(radio, default));
        Assert.Contains("0x700000", e.Message);
        Assert.Empty(radio.PreparedSectors);
    }

    [Fact]
    public async Task A_lost_first_reply_is_asked_for_again()
    {
        var radio = LoadedRadio();
        radio.LoseReplies = 1;
        var id = await Protocol().IdentifyAsync(radio, default);
        Assert.Equal("DM-32UV", id.Model);
    }

    [Fact]
    public async Task Read_returns_the_regions_at_their_image_addresses()
    {
        var image = SampleImage();
        var radio = LoadedRadio(image);
        var protocol = Protocol();
        await protocol.IdentifyAsync(radio, default);
        var read = await protocol.ReadImageAsync(radio, null, default);

        Assert.Equal(Layout.ImageSize, read.Length);
        Assert.Equal(radio.Image(), read);
        Assert.True(Dm32uvRfCodec.Instance.Compare(image, read).Equal);
        // Bytes no region covers are never asked for and stay erased in the file.
        Assert.All(read[0x10000..0x20000], b => Assert.Equal(0xFF, b));
        // Every read is at the data-flash address, 7 MB up. [protocol §5]
        Assert.All(radio.Requests.Where(r => r.StartsWith("R 1 ")),
            r => Assert.True(Convert.ToUInt32(r.Split(' ')[2], 16) >= 0x700000, r));
        Assert.Empty(radio.PreparedSectors);
    }

    [Fact]
    public async Task Read_survives_line_noise_and_a_lost_reply()
    {
        var radio = LoadedRadio();
        var protocol = Protocol();
        await protocol.IdentifyAsync(radio, default);
        radio.NoiseBeforeNextReply = [0xFC, 0xFE];
        var first = await protocol.ReadImageAsync(radio, null, default);
        radio.LoseReplies = 2;
        var second = await protocol.ReadImageAsync(radio, null, default);

        Assert.Equal(radio.Image(), first);
        Assert.Equal(first, second);
    }

    [Fact]
    public async Task Read_gives_up_on_a_radio_that_stays_silent()
    {
        var radio = LoadedRadio();
        var protocol = Protocol();
        await protocol.IdentifyAsync(radio, default);
        radio.LoseReplies = int.MaxValue;
        await Assert.ThrowsAsync<Dm32uvRfProtocolException>(() => protocol.ReadImageAsync(radio, null, default));
    }

    [Fact]
    public async Task Reading_and_writing_require_identify_first()
    {
        var radio = LoadedRadio();
        await Assert.ThrowsAsync<InvalidOperationException>(() => Protocol().ReadImageAsync(radio, null, default));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => Protocol().WriteImageAsync(radio, SampleImage(), null, null, default));
        Assert.Empty(radio.Requests);
    }

    [Fact]
    public async Task Write_sends_only_the_sectors_that_changed()
    {
        var before = SampleImage();
        var radio = LoadedRadio(before);
        var protocol = Protocol();
        await protocol.IdentifyAsync(radio, default);
        var baseline = await protocol.ReadImageAsync(radio, null, default);

        // Rename channel 1: one record, in the sector that holds the start of bank 0.
        var plug = Dm32uvRfCodec.Instance.Decode(baseline);
        plug.Channels[0].Name = "Renamed";
        foreach (var z in plug.Zones)
            for (int i = 0; i < z.ChannelNames.Count; i++)
                if (z.ChannelNames[i] == Dm32uvRfCodec.Instance.Decode(baseline).Channels[0].Name) z.ChannelNames[i] = "Renamed";
        var after = Dm32uvRfCodec.Instance.Encode(plug, baseline);

        await protocol.WriteImageAsync(radio, after, baseline, null, default);

        Assert.Equal([0x703u], radio.CommittedSectors);
        Assert.True(Dm32uvRfCodec.Instance.Compare(after, radio.Image()).Equal);
        Assert.Equal(1, radio.Reloads);                 // closed, so the radio re-reads its codeplug
        AssertNothingElseTouched(radio);
    }

    [Fact]
    public async Task Write_of_an_unchanged_image_sends_nothing()
    {
        var radio = LoadedRadio();
        var protocol = Protocol();
        await protocol.IdentifyAsync(radio, default);
        var baseline = await protocol.ReadImageAsync(radio, null, default);
        await protocol.WriteImageAsync(radio, baseline, baseline, null, default);

        Assert.Empty(radio.PreparedSectors);
        Assert.Equal(0, radio.Reloads);
    }

    [Fact]
    public async Task Write_without_a_baseline_sends_every_region_and_nothing_else()
    {
        var image = SampleImage();
        var radio = LoadedRadio(new Dm32uvRfCodec().Encode(new Codeplug()));
        // Bytes sharing a sector with a region but outside it must survive the sector rewrite.
        radio.Poke(0x700000, [1, 2, 3, 4]);             // below 0x80, same sector as the general settings
        radio.Poke(0x7AEE60, [9, 8, 7, 6]);             // just past the flash codeplug
        var protocol = Protocol();
        await protocol.IdentifyAsync(radio, default);
        await protocol.WriteImageAsync(radio, image, null, null, default);

        Assert.True(Dm32uvRfCodec.Instance.Compare(image, radio.Image()).Equal);
        Assert.Equal([1, 2, 3, 4], radio.Peek(0x700000, 4));
        Assert.Equal([9, 8, 7, 6], radio.Peek(0x7AEE60, 4));
        int sectors = Layout.WriteRegions.Sum(r => (r.End + 0xFFF) / 0x1000 - r.Start / 0x1000);
        Assert.Equal(sectors, radio.CommittedSectors.Count);
        AssertNothingElseTouched(radio);
    }

    [Fact]
    public async Task The_settings_area_is_read_for_the_backup_and_never_written()
    {
        var radio = LoadedRadio();
        byte[] area = [.. "RFKV"u8, 1, 16, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0];
        radio.Poke(0x70E000, area);
        var protocol = Protocol();
        await protocol.IdentifyAsync(radio, default);
        var read = await protocol.ReadImageAsync(radio, null, default);
        Assert.Equal(area, read[0xE000..0xE010]);

        // An image whose settings area differs — a backup from before a setting was changed.
        var other = (byte[])read.Clone();
        other.AsSpan(0xE000, 0x1000).Fill(0xFF);
        await protocol.WriteImageAsync(radio, other, read, null, default);

        Assert.Empty(radio.PreparedSectors);
        Assert.Equal(area, radio.Peek(0x70E000, area.Length));
        Assert.True(Dm32uvRfCodec.Instance.Compare(other, radio.Image()).Equal);
    }

    [Fact]
    public async Task A_sector_spoiled_in_transit_is_written_again()
    {
        var radio = LoadedRadio(new Dm32uvRfCodec().Encode(new Codeplug()));
        var image = SampleImage();
        var protocol = Protocol();
        await protocol.IdentifyAsync(radio, default);
        radio.LoseReplies = 1;                           // the first prepare's acknowledgement
        await protocol.WriteImageAsync(radio, image, null, null, default);

        Assert.True(Dm32uvRfCodec.Instance.Compare(image, radio.Image()).Equal);
        AssertNothingElseTouched(radio);
    }

    [Fact]
    public async Task A_sector_that_reads_back_wrong_is_written_again()
    {
        // Noise inside a data block changes its bytes without any error on the wire, so the
        // acknowledgement alone proves nothing. [protocol §6]
        var radio = LoadedRadio(new Dm32uvRfCodec().Encode(new Codeplug()));
        var image = SampleImage();
        var protocol = Protocol();
        await protocol.IdentifyAsync(radio, default);
        radio.CorruptNextCommit = true;
        await protocol.WriteImageAsync(radio, image, null, null, default);

        Assert.True(Dm32uvRfCodec.Instance.Compare(image, radio.Image()).Equal);
        Assert.Equal(radio.CommittedSectors.Distinct().Count() + 1, radio.CommittedSectors.Count);
    }

    [Fact]
    public async Task A_radio_that_refuses_every_write_is_told_apart_from_a_fault()
    {
        var radio = LoadedRadio(new Dm32uvRfCodec().Encode(new Codeplug()));
        radio.ForeignSettingsRegion = true;
        var before = radio.Image();
        var protocol = Protocol();
        await protocol.IdentifyAsync(radio, default);

        var e = await Assert.ThrowsAsync<Dm32uvRfProtocolException>(
            () => protocol.WriteImageAsync(radio, SampleImage(), null, null, default));
        Assert.Contains("Prepare Radio", e.Message);
        Assert.Empty(radio.CommittedSectors);
        Assert.Equal(before, radio.Image());
    }

    [Fact]
    public async Task The_live_vfo_does_not_fail_a_write()
    {
        // The radio answers reads of VFO A with the VFO as it stands, never the stored bytes.
        var image = SampleImage();
        var radio = LoadedRadio(new Dm32uvRfCodec().Encode(new Codeplug()));
        radio.LiveVfoA = [.. Enumerable.Repeat((byte)0x42, Layout.VfoA.Length)];
        var protocol = Protocol();
        await protocol.IdentifyAsync(radio, default);
        await protocol.WriteImageAsync(radio, image, null, null, default);
        var read = await protocol.ReadImageAsync(radio, null, default);

        Assert.NotEqual(image[Layout.VfoA.Start], read[Layout.VfoA.Start]);
        Assert.True(Dm32uvRfCodec.Instance.Compare(image, read).Equal);
    }

    [Fact]
    public async Task A_wrong_sized_image_is_refused_before_anything_is_sent()
    {
        var radio = LoadedRadio();
        var protocol = Protocol();
        await protocol.IdentifyAsync(radio, default);
        int asked = radio.Requests.Count;
        // A stock-firmware DM-32UV image, for instance: 1 MiB, a different radio entirely.
        await Assert.ThrowsAsync<Dm32uvRfProtocolException>(
            () => protocol.WriteImageAsync(radio, new byte[0x100000], null, null, default));
        Assert.Equal(asked, radio.Requests.Count);
    }

    [Fact]
    public void The_debug_link_checksum_matches_its_published_check_value()
    {
        Assert.Equal(0x29B1, Dm32uvRfProtocol.Crc16("123456789"u8));
    }

    [Fact]
    public void The_radio_definition_writes_and_is_not_mistaken_for_the_stock_radio()
    {
        // Write was off until the hardware ladder was climbed on a real unit; gate 9 passed
        // on 2026-12-15. [protocol §9]
        IRadioDefinition radio = Dm32uvRfRadio.Instance;
        Assert.True(radio.SupportsWrite);
        Assert.Null(radio.WriteBlockedReason);
        Assert.Equal(115200, radio.BaudRate);
        Assert.NotEqual(Plugmatic.Radios.Dm32uv.Dm32uvRadio.Instance.IdentifiesAs, radio.IdentifiesAs);
    }
}

public class Dm32uvRfCodecTests
{
    private static readonly Dm32uvRfCodec Codec = Dm32uvRfCodec.Instance;

    private static byte[] Blank()
    {
        var image = new byte[Layout.ImageSize];
        image.AsSpan().Fill(0xFF);
        return image;
    }

    private static AnalogChannel Fm(string name, decimal mhz) => new()
    {
        Name = name, RxFrequency = Frequency.FromMHz(mhz), TxFrequency = Frequency.FromMHz(mhz),
        Power = PowerLevel.Low, WideBandwidth = false,
    };

    private static Span<byte> ChannelRecord(byte[] image, int slot) =>
        image.AsSpan(Layout.Channel(slot), Layout.ChannelSize);

    [Fact]
    public void The_layout_addresses_are_the_published_ones()
    {
        // [format §3] — file offset is the address RadioFoundry's own tools use.
        Assert.Equal(0x3790, Layout.Channel(0));
        Assert.Equal(0x3790 + 127 * 56, Layout.Channel(127));
        Assert.Equal(0x9B1C0, Layout.Channel(128));
        Assert.Equal(0x9B1B0 + 0x1C10, Layout.BankBitmap(2));
        // The last bank ends exactly where the contacts begin, and the lists end the region.
        Assert.Equal(Layout.Contacts, Layout.Channel(1023) + Layout.ChannelSize);
        Assert.Equal(Layout.GroupListCounts, Layout.Contacts + Layout.MaxContacts * Layout.ContactSize);
        Assert.Equal(Layout.GroupLists + Layout.MaxGroupLists * Layout.GroupListSize, Layout.ReadRegions[^1].End);
        Assert.Equal(0xAEF0, Layout.ZoneDataEnd);
        Assert.DoesNotContain(Layout.SettingsArea, Layout.WriteRegions);
    }

    [Fact]
    public void An_erased_image_decodes_to_nothing()
    {
        // Erased bitmaps mark every slot in use; none of those records is a channel. [format §3]
        var plug = Codec.Decode(Blank());
        Assert.Empty(plug.Channels);
        Assert.Empty(plug.Zones);
        Assert.Empty(plug.Contacts);
        Assert.Empty(plug.RxGroupLists);
        Assert.Equal(0u, plug.Settings.RadioId);
        Assert.Equal("", plug.Settings.Callsign);
    }

    [Fact]
    public void A_channel_record_is_laid_out_as_the_format_says()
    {
        var plug = new Codeplug { Settings = { RadioId = 9992345, Callsign = "W0XYZ" } };
        plug.Channels.Add(new AnalogChannel
        {
            Name = "Rptr", RxFrequency = Frequency.FromMHz(438.5m), TxFrequency = Frequency.FromMHz(433.5m),
            Power = PowerLevel.High, WideBandwidth = true,
            RxTone = SelectiveCall.Ctcss(88.5m), TxTone = SelectiveCall.Dcs(Convert.ToInt32("023", 8), true),
        });
        var image = Codec.Encode(plug);
        var rec = ChannelRecord(image, 0);

        Assert.Equal("Rptr"u8.ToArray(), rec[..4].ToArray());
        Assert.All(rec[4..16].ToArray(), b => Assert.Equal(0xFF, b));                    // 0xFF padding
        Assert.Equal(new byte[] { 0x00, 0x00, 0x85, 0x43 }, rec.Slice(0x10, 4).ToArray());   // 438.50000
        Assert.Equal(new byte[] { 0x00, 0x00, 0x35, 0x43 }, rec.Slice(0x14, 4).ToArray());
        Assert.Equal(0, rec[0x18]);                                                       // FM
        Assert.Equal(8, rec[0x19]);                                                       // 5 W
        Assert.Equal(new byte[] { 0x85, 0x08 }, rec.Slice(0x20, 2).ToArray());           // 88.5 Hz
        Assert.Equal(new byte[] { 0x23, 0xC0 }, rec.Slice(0x22, 2).ToArray());           // D023I
        Assert.Equal(0x02, rec[0x33]);                                                    // 25 kHz, transmits
        Assert.Equal(0x01, image[0x3780]);                                                // in-use bit 0

        Assert.Equal("W0XYZ"u8.ToArray(), image[0xE0..0xE5]);
        Assert.Equal(new byte[] { 0x09, 0x99, 0x23, 0x45 }, image[0xE8..0xEC]);          // ID, big-endian digits
    }

    [Fact]
    public void A_dmr_channel_points_at_its_contact_and_group_list_by_slot()
    {
        var plug = new Codeplug();
        plug.Contacts.Add(new Contact { Name = "Local", DmrId = 2, Type = CallType.Group });
        plug.Contacts.Add(new Contact { Name = "Colorado", DmrId = 3108, Type = CallType.Group });
        plug.Contacts.Add(new Contact { Name = "Parrot", DmrId = 9990, Type = CallType.Private });
        plug.RxGroupLists.Add(new RxGroupList { Name = "RX All", ContactNames = ["Colorado", "Local"] });
        plug.Channels.Add(new DigitalChannel
        {
            Name = "DMR", RxFrequency = Frequency.FromMHz(446.8m), TxFrequency = Frequency.FromMHz(441.8m),
            Power = PowerLevel.Medium, ColorCode = 7, TimeSlot = TimeSlot.TS2,
            TxContactName = "Colorado", RxGroupListName = "RX All",
        });
        var image = Codec.Encode(plug);
        var rec = ChannelRecord(image, 0);

        Assert.Equal(1, rec[0x18]);                                           // DMR
        Assert.Equal(6, rec[0x19]);                                           // 2.5 W
        Assert.Equal(1, rec[0x2B]);                                           // group list 1
        Assert.Equal(7, rec[0x2C]);
        Assert.Equal(new byte[] { 2, 0 }, rec.Slice(0x2E, 2).ToArray());     // contact 2
        Assert.Equal(0x40, rec[0x31]);                                        // timeslot 2

        var colorado = image.AsSpan(Layout.Contacts + Layout.ContactSize, Layout.ContactSize);
        Assert.Equal(new byte[] { 0x00, 0x00, 0x31, 0x08 }, colorado.Slice(0x10, 4).ToArray());
        Assert.Equal(0, colorado[0x14]);                                      // group
        Assert.Equal(new byte[] { 0, 0, 1 }, colorado.Slice(0x15, 3).ToArray());    // no tones, no timeslot override
        Assert.Equal(1, image[Layout.Contacts + 2 * Layout.ContactSize + 0x14]);          // private

        Assert.Equal(3, image[Layout.GroupListCounts]);                       // two members, plus one
        Assert.Equal(new byte[] { 2, 0, 1, 0, 0, 0 },
            image.AsSpan(Layout.GroupLists + 16, 6).ToArray());

        var back = Assert.IsType<DigitalChannel>(Assert.Single(Codec.Decode(image).Channels));
        Assert.Equal("Colorado", back.TxContactName);
        Assert.Equal("RX All", back.RxGroupListName);
        Assert.Equal(7, back.ColorCode);
        Assert.Equal(TimeSlot.TS2, back.TimeSlot);
    }

    [Theory]
    [InlineData(PowerLevel.ExtraLow, 1)]
    [InlineData(PowerLevel.Low, 3)]
    [InlineData(PowerLevel.Medium, 6)]
    [InlineData(PowerLevel.High, 8)]
    [InlineData(PowerLevel.Turbo, 10)]
    public void Each_power_level_has_the_byte_the_firmware_writes_for_it(PowerLevel level, byte wire)
    {
        Assert.Equal(wire, PowerCodec.Encode(level));
        Assert.Equal(level, PowerCodec.Decode(wire));
    }

    [Fact]
    public void The_ten_step_scale_spreads_over_five_levels_as_the_firmware_reads_it()
    {
        // [format §3.2] Two bytes per level, in order.
        PowerLevel[] expected =
        [
            PowerLevel.ExtraLow, PowerLevel.ExtraLow, PowerLevel.Low, PowerLevel.Low, PowerLevel.Medium,
            PowerLevel.Medium, PowerLevel.High, PowerLevel.High, PowerLevel.Turbo, PowerLevel.Turbo,
        ];
        for (byte raw = 1; raw <= 10; raw++) Assert.Equal(expected[raw - 1], PowerCodec.Decode(raw));
        Assert.Equal(PowerLevel.Turbo, PowerCodec.Decode(200));
    }

    [Fact]
    public void Every_declared_power_step_has_a_byte_of_its_own()
    {
        // Decode must be able to tell the levels apart, or a wrong record looks right.
        var steps = Codec.Capabilities.PowerSteps;
        Assert.Equal(5, steps.Count);
        Assert.Equal(steps.Count, steps.Select(s => PowerCodec.Encode(s.Level)).Distinct().Count());
        Assert.All(steps, s => Assert.Equal(s.Level, PowerCodec.Decode(PowerCodec.Encode(s.Level))));
        // The 467 MHz GMRS interstitials are picked by wattage and are 0.5 W.
        Assert.Equal(PowerLevel.ExtraLow, Codec.Capabilities.PowerNearestWatts(0.5m));
    }

    [Fact]
    public void A_channel_left_on_the_radios_default_power_stays_there_until_asked_otherwise()
    {
        // Byte 0 is "whatever the radio's own Default power setting says". It reads as Low,
        // and a restore keeps it; a different level replaces it. [format §3.2]
        var image = Codec.Encode(new Codeplug { Channels = { Fm("Simplex", 146.52m) } });
        ChannelRecord(image, 0)[0x19] = PowerCodec.RadioDefault;

        var plug = Codec.Decode(image);
        Assert.Equal(PowerLevel.Low, plug.Channels[0].Power);
        Assert.Equal(PowerCodec.RadioDefault, ChannelRecord(Codec.Encode(plug, image), 0)[0x19]);

        plug.Channels[0].Power = PowerLevel.High;
        Assert.Equal(8, ChannelRecord(Codec.Encode(plug, image), 0)[0x19]);
    }

    [Fact]
    public void A_generated_channel_never_gets_the_radios_default_power()
    {
        // A generated channel's power is a decision — the GMRS interstitials' 0.5 W above all —
        // and "radio default" would hand it to a menu setting.
        var image = Codec.Encode(Conformance.SamplePlug(Codec.Capabilities));
        for (int slot = 0; slot < Layout.MaxChannels; slot++)
            if ((image[Layout.BankBitmap(slot / 128) + slot % 128 / 8] & 1 << slot % 8) != 0)
                Assert.NotEqual(PowerCodec.RadioDefault, ChannelRecord(image, slot)[0x19]);
    }

    [Fact]
    public void A_receive_only_channel_is_flagged_and_comes_back_receive_only()
    {
        var wx = Fm("WX1", 162.55m);
        wx.TxPermit = TxPermit.Inhibited;
        var image = Codec.Encode(new Codeplug { Channels = { wx, Fm("Simplex", 146.52m) } });

        Assert.Equal(0x04, ChannelRecord(image, 0)[0x33] & 0x04);
        Assert.Equal(0x00, ChannelRecord(image, 1)[0x33] & 0x04);
        var back = Codec.Decode(image);
        Assert.Equal(TxPermit.Inhibited, back.Channels[0].TxPermit);
        Assert.Equal(TxPermit.Allowed, back.Channels[1].TxPermit);
    }

    [Fact]
    public void A_channel_with_no_transmit_frequency_is_stored_receive_only()
    {
        // The record always holds a transmit frequency; the IR's "none" must not turn into a
        // channel that can key up. [format §3.3]
        var ch = Fm("Listen", 155.34m);
        ch.TxFrequency = new Frequency(0);
        var back = Codec.Decode(Codec.Encode(new Codeplug { Channels = { ch } })).Channels[0];

        Assert.Equal(TxPermit.Inhibited, back.TxPermit);
        Assert.Equal(Frequency.FromMHz(155.34m), back.TxFrequency);
    }

    [Fact]
    public void A_new_channel_does_not_inherit_an_erased_slot()
    {
        // An erased slot is 0xFF throughout. Fields this codec does not model must come from
        // the layout's defaults, not from that. [known-traps §2]
        var image = Codec.Encode(new Codeplug { Channels = { Fm("Simplex", 146.52m) } }, Blank());
        var rec = ChannelRecord(image, 0);

        Assert.Equal(0x00, rec[0x1B]);                  // the radio's own time-out
        Assert.Equal(0x00, rec[0x26]);                  // no SFR, no per-channel ID, beeps on
        Assert.Equal(new byte[] { 0x00, 0x16, 0x00 }, rec.Slice(0x27, 3).ToArray());
        Assert.Equal(0x00, rec[0x37]);                  // the radio's default squelch
        Assert.Equal(new byte[] { 0xFF, 0xFF, 0xFF, 0xFF }, rec.Slice(0x20, 4).ToArray());
    }

    [Fact]
    public void Fields_the_codec_does_not_model_survive_a_round_trip()
    {
        var image = Codec.Encode(new Codeplug { Channels = { Fm("Simplex", 146.52m) } });
        var rec = ChannelRecord(image, 0);
        rec[0x1B] = 12;                                 // time-out, 180 s
        rec[0x26] = 0x40;                               // no beep
        rec[0x2A] = 0x40;                               // 1750 Hz tone burst
        rec[0x37] = 9;                                  // squelch level
        rec[0x20] = 0; rec[0x21] = 0;                   // "no tone" written as zero

        var again = Codec.Encode(Codec.Decode(image), image);
        Assert.Equal(image, again);
    }

    [Fact]
    public void A_channel_left_out_of_its_zones_scan_stays_out_and_a_new_one_is_scanned()
    {
        // The zone is the scan list on this radio, and bit 5 of 0x33 is how a channel is left
        // out of it. The IR has no field for it: kept where it was read, clear where it was
        // not, so nothing plugmatic generates goes missing from a scan. [format §3.4]
        var image = Codec.Encode(new Codeplug { Channels = { Fm("Skipped", 146.52m), Fm("Scanned", 446m) } });
        ChannelRecord(image, 0)[0x33] |= 0x30;

        var ir = Codec.Decode(image);
        ir.Channels.Add(Fm("New", 147.42m));
        var again = Codec.Encode(ir, image);

        Assert.Equal(0x30, ChannelRecord(again, 0)[0x33] & 0x30);
        Assert.Equal(0x00, ChannelRecord(again, 1)[0x33] & 0x30);
        Assert.Equal(0x00, ChannelRecord(again, 2)[0x33] & 0x30);
        Assert.True(Codec.Capabilities.ScansWholeZone);
        Assert.Equal(0, Codec.Capabilities.MaxScanLists);
    }

    [Fact]
    public void Every_bank_bitmap_is_written_out_exactly()
    {
        // On an erased radio every bitmap is 0xFF, which marks 1,024 records that are not
        // there. Left alone they are what makes the radio judge a codeplug foreign. [format §3]
        var image = Codec.Encode(new Codeplug { Channels = { Fm("A", 146.52m), Fm("B", 446m) } }, Blank());

        Assert.Equal(0x03, image[Layout.BankBitmap(0)]);
        for (int bank = 0; bank < Layout.BankCount; bank++)
            Assert.All(image.AsSpan(Layout.BankBitmap(bank) + (bank == 0 ? 1 : 0), bank == 0 ? 15 : 16).ToArray(),
                b => Assert.Equal(0, b));
        Assert.All(image.AsSpan(Layout.ZoneBitmap, Layout.ZoneBitmapSize).ToArray(), b => Assert.Equal(0, b));
        Assert.All(image.AsSpan(Layout.GroupListCounts, Layout.MaxGroupLists).ToArray(), b => Assert.Equal(0, b));
    }

    [Fact]
    public void Channels_keep_the_slots_they_were_read_from()
    {
        var plug = new Codeplug { Channels = { Fm("Forty", 146.52m), Fm("Two hundred", 446m) } };
        plug.Channels[0].MemoryIndex = 40;
        plug.Channels[1].MemoryIndex = 200;             // second bank, in the flash half
        plug.Zones.Add(new Zone { Name = "Z", ChannelNames = ["Two hundred", "Forty"] });
        var image = Codec.Encode(plug);

        var back = Codec.Decode(image);
        Assert.Equal([40, 200], back.Channels.Select(c => c.MemoryIndex));
        Assert.Equal(["Two hundred", "Forty"], back.Zones[0].ChannelNames);
        // The zone holds channel numbers, which are one more than the slot.
        Assert.Equal(new byte[] { 201, 0, 41, 0, 0, 0 }, image.AsSpan(Layout.ZoneData + 16, 6).ToArray());

        // A channel added afterwards takes the lowest free slot rather than displacing one.
        back.Channels.Add(Fm("New", 147m));
        var grown = Codec.Decode(Codec.Encode(back, image));
        Assert.Equal([0, 40, 200], grown.Channels.Select(c => c.MemoryIndex));
        Assert.Equal("New", grown.Channels[0].Name);
    }

    [Fact]
    public void Removing_a_contact_repoints_everything_that_referred_to_the_ones_after_it()
    {
        var plug = new Codeplug();
        foreach (var (name, id) in new[] { ("One", 1u), ("Two", 2u), ("Three", 3u) })
            plug.Contacts.Add(new Contact { Name = name, DmrId = id });
        plug.RxGroupLists.Add(new RxGroupList { Name = "L", ContactNames = ["Three"] });
        plug.Channels.Add(new DigitalChannel
        {
            Name = "DMR", RxFrequency = Frequency.FromMHz(446.8m), TxFrequency = Frequency.FromMHz(446.8m),
            TxContactName = "Three", RxGroupListName = "L",
        });
        var image = Codec.Encode(plug);

        var edited = Codec.Decode(image);
        edited.Contacts.RemoveAt(0);
        var after = Codec.Encode(edited, image);
        var back = Codec.Decode(after);

        Assert.Equal(["Two", "Three"], back.Contacts.Select(c => c.Name));
        Assert.Equal("Three", Assert.IsType<DigitalChannel>(back.Channels[0]).TxContactName);
        Assert.Equal(["Three"], back.RxGroupLists[0].ContactNames);
        // The slot the last contact vacated is erased, not left as a ghost.
        Assert.All(after.AsSpan(Layout.Contacts + 2 * Layout.ContactSize, Layout.ContactSize).ToArray(),
            b => Assert.Equal(0xFF, b));
    }

    [Fact]
    public void A_group_list_member_without_a_contact_is_refused_rather_than_dropped()
    {
        // The stock firmware's lists hold DMR IDs; these hold contact slots. A plug carried
        // over with a bare talkgroup in a list has nothing to point at.
        var plug = new Codeplug { RxGroupLists = { new RxGroupList { Name = "L", ContactNames = ["TG310"] } } };
        var e = Assert.Throws<Dm32uvRfFormatException>(() => Codec.Encode(plug));
        Assert.Contains("TG310", e.Message);
    }

    [Fact]
    public void Zones_are_written_in_the_eighty_channel_layout()
    {
        var plug = new Codeplug { Channels = { Fm("A", 146.52m) }, Zones = { new Zone { Name = "Home", ChannelNames = ["A"] } } };
        var image = Codec.Encode(plug, Blank());

        Assert.Equal(0xFF, Blank()[Layout.ZoneLayoutProbe]);
        Assert.Equal(0x00, image[Layout.ZoneLayoutProbe]);          // what the radio tests [format §4]
        Assert.Equal(0x01, image[Layout.ZoneBitmap]);
        Assert.Equal("Home", Assert.Single(Codec.Decode(image).Zones).Name);
    }

    [Fact]
    public void An_image_in_the_sixteen_channel_zone_layout_is_read_and_rewritten_in_the_current_one()
    {
        var image = Codec.Encode(new Codeplug { Channels = { Fm("A", 146.52m), Fm("B", 446m) } }, Blank());
        // Two zones in the older layout: 0x30-byte records, 0xFF-padded names.
        foreach (var (slot, name, number) in new[] { (0, "First", 1), (1, "Second", 2) })
        {
            var rec = image.AsSpan(Layout.ZoneData + slot * Layout.LegacyZoneSize, Layout.LegacyZoneSize);
            rec.Clear();
            NameField.Write(rec[..16], name);
            rec[16] = (byte)number;
        }
        image[Layout.ZoneBitmap] = 0x03;
        Assert.Equal(0xFF, image[Layout.ZoneLayoutProbe]);          // last byte of the second name

        var plug = Codec.Decode(image);
        Assert.Equal(["First", "Second"], plug.Zones.Select(z => z.Name));
        Assert.Equal(["B"], plug.Zones[1].ChannelNames);

        var again = Codec.Decode(Codec.Encode(plug, image));
        Assert.Equal(["First", "Second"], again.Zones.Select(z => z.Name));
        Assert.Equal(["A"], again.Zones[0].ChannelNames);
        Assert.Equal(["B"], again.Zones[1].ChannelNames);
    }

    [Fact]
    public void The_radios_own_id_is_left_alone_when_the_plug_has_none()
    {
        var image = Codec.Encode(new Codeplug { Settings = { RadioId = 3121234, Callsign = "W0XYZ" } });
        var after = Codec.Encode(new Codeplug(), image);
        var back = Codec.Decode(after);

        Assert.Equal(3121234u, back.Settings.RadioId);
        Assert.Equal("W0XYZ", back.Settings.Callsign);
    }

    [Fact]
    public void The_radio_name_holds_eight_characters()
    {
        var image = Codec.Encode(new Codeplug { Settings = { RadioId = 1, Callsign = "VE3ABC/W0X" } });
        Assert.Equal("VE3ABC/W", Codec.Decode(image).Settings.Callsign);
    }

    [Theory]
    [InlineData(0x0000, "none")]
    [InlineData(0xFFFF, "none")]
    [InlineData(0x0885, "88.5")]
    [InlineData(0x2541, "254.1")]
    [InlineData(0x8023, "D023N")]
    [InlineData(0xC023, "D023I")]
    [InlineData(0x8754, "D754N")]
    [InlineData(0x8089, "none")]        // 8 and 9 are not octal digits
    [InlineData(0x0A00, "none")]        // not a decimal digit
    public void Tone_words_decode_as_the_format_says(int word, string expected)
    {
        Assert.Equal(expected, ToneCodec.Decode((ushort)word).ToString());
    }

    [Fact]
    public void Every_standard_tone_survives_encoding()
    {
        foreach (int tenths in ToneStandards.CtcssTenths)
        {
            var tone = new SelectiveCall(ToneKind.Ctcss, tenths, false);
            Assert.Equal(tone, ToneCodec.Decode(ToneCodec.Encode(tone)));
        }
        foreach (int digits in ToneStandards.DcsOctalCodes)
            foreach (bool inverted in new[] { false, true })
            {
                var code = SelectiveCall.Dcs(Convert.ToInt32(digits.ToString(), 8), inverted);
                Assert.Equal(code, ToneCodec.Decode(ToneCodec.Encode(code)));
                // The word's low digits are the code as printed. [format §3.1]
                Assert.Equal(digits.ToString("000"), (ToneCodec.Encode(code) & 0xFFF).ToString("X3"));
            }
    }

    [Fact]
    public void A_generated_plug_encodes_validates_and_decodes_back_to_itself()
    {
        // What conformance checks for radios with `plugmatic write` on, asserted here because
        // this one is still off and would otherwise skip it.
        var caps = Codec.Capabilities;
        var plug = Conformance.SamplePlug(caps);
        Assert.Empty(CodeplugValidator.Validate(plug, caps));

        var image = Codec.Encode(plug);
        Assert.Equal(Codec.ImageSize, image.Length);
        var back = Codec.Decode(image);

        Assert.Equal(plug.Channels.Select(c => c.Name), back.Channels.Select(c => c.Name));
        foreach (var (want, got) in plug.Channels.Zip(back.Channels))
        {
            Assert.Equal(want.GetType(), got.GetType());
            Assert.Equal(want.RxFrequency, got.RxFrequency);
            Assert.Equal(want.TxFrequency, got.TxFrequency);
            Assert.Equal(want.TxPermit, got.TxPermit);
            Assert.Equal(want.Power, got.Power);
            if (want is AnalogChannel a && got is AnalogChannel ga)
            {
                Assert.Equal(a.RxTone, ga.RxTone);
                Assert.Equal(a.TxTone, ga.TxTone);
                Assert.Equal(a.WideBandwidth, ga.WideBandwidth);
            }
            if (want is DigitalChannel d && got is DigitalChannel gd)
            {
                Assert.Equal(d.ColorCode, gd.ColorCode);
                Assert.Equal(d.TimeSlot, gd.TimeSlot);
                Assert.Equal(d.TxContactName, gd.TxContactName);
                Assert.Equal(d.RxGroupListName, gd.RxGroupListName);
            }
        }
        Assert.Equal(plug.Zones.Select(z => (z.Name, string.Join("|", z.ChannelNames))),
                     back.Zones.Select(z => (z.Name, string.Join("|", z.ChannelNames))));
        Assert.Equal(plug.Contacts.Select(c => (c.Name, c.DmrId, c.Type)),
                     back.Contacts.Select(c => (c.Name, c.DmrId, c.Type)));
        Assert.Equal(plug.RxGroupLists.Select(g => (g.Name, string.Join("|", g.ContactNames))),
                     back.RxGroupLists.Select(g => (g.Name, string.Join("|", g.ContactNames))));
        Assert.Equal(plug.Settings.RadioId, back.Settings.RadioId);
        Assert.Empty(back.ScanLists);
    }

    [Fact]
    public void Encoding_settles_after_one_pass()
    {
        var first = Codec.Encode(Conformance.SamplePlug(Codec.Capabilities), Blank());
        var second = Codec.Encode(Codec.Decode(first), first);
        Assert.Equal(first, second);
        // And with no base image the decoded plug still carries the bytes it was read from.
        Assert.True(Codec.Compare(first, Codec.Encode(Codec.Decode(first))).Equal);
    }

    [Fact]
    public void Compare_ignores_what_the_radio_owns_and_nothing_else()
    {
        var a = Codec.Encode(Conformance.SamplePlug(Codec.Capabilities));
        var b = (byte[])a.Clone();
        b[Layout.VfoA.Start + 3] ^= 0xFF;               // the live VFO
        b[Layout.SettingsArea.Start + 9] ^= 0xFF;       // the settings area, never written
        b[0x15000] ^= 0xFF;                             // outside every region
        Assert.True(Codec.Compare(a, b).Equal);

        b[Layout.VfoA.End] ^= 0xFF;                     // VFO B is ordinary stored data
        var diff = Codec.Compare(a, b);
        Assert.False(diff.Equal);
        Assert.Contains($"0x{Layout.VfoA.End:X5}", Assert.Single(diff.Differences));
    }

    [Fact]
    public void An_image_from_the_stock_firmware_is_turned_away_by_name()
    {
        var e = Assert.Throws<Dm32uvRfFormatException>(() => Codec.Decode(new byte[0x100000]));
        Assert.Contains("--radio dm32uv", e.Message);
        Assert.NotEqual(Plugmatic.Radios.Dm32uv.Format.Dm32uvCodec.Instance.ImageSize, Codec.ImageSize);
    }

    [Fact]
    public void Limits_are_enforced_before_anything_is_encoded()
    {
        var plug = new Codeplug { Channels = { Fm("A", 146.52m) } };
        plug.Zones.Add(new Zone { Name = "Big", ChannelNames = [.. Enumerable.Repeat("A", 81)] });
        Assert.Throws<Dm32uvRfFormatException>(() => Codec.Encode(plug));
        Assert.Throws<Dm32uvRfFormatException>(
            () => Codec.Encode(new Codeplug { Channels = { Fm("Seventeen chars!!", 146.52m) } }));
    }
}
