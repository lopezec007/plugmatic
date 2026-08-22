using Plugmatic.Core.Build;
using Plugmatic.Core.Model;
using Plugmatic.Core.Validation;
using Plugmatic.Radios.Uv5r.Format;

namespace Plugmatic.Tests;

/// <summary>
/// Building for an analog-only, zone-less, 128-channel radio. The UV-5RA is the first radio
/// here with none of the DMR machinery and a 7-character name field, so it exercises the
/// builder's per-radio limits rather than the 16-character DMR assumptions baked in before.
/// </summary>
public class Uv5rBuildTests
{
    private static readonly RadioCapabilities Caps = Uv5rCodec.Instance.Capabilities;

    private static List<Repeater> Repeaters(int count)
    {
        var list = new List<Repeater>();
        for (int i = 0; i < count; i++)
            list.Add(new Repeater
            {
                Callsign = $"W0X{i:D3}",
                Output = Frequency.FromMHz(145.000m + i * 0.005m),
                Input = Frequency.FromMHz(144.400m + i * 0.005m),
                Mode = i % 2 == 0 ? RepeaterMode.Fm : RepeaterMode.Dmr,
                ColorCode = 1, DmrId = (uint)(310000 + i),
                City = "Fort Collins", Lat = 40.57, Lon = -105.09, DistanceKm = i,
            });
        return list;
    }

    private static BuildResult Build(int repeaters, bool gmrsTx = false, RadioCapabilities? caps = null)
    {
        var builder = new CodeplugBuilder(caps ?? Caps,
                                          new GeneralSettings { RadioId = 3217632, Callsign = "KF0UAA" });
        return builder.Build(Repeaters(repeaters), BuildProfile.ColoradoDefault(),
                             new GmrsPolicy(gmrsTx, gmrsTx ? "2026-08-22T00:00:00Z" : null));
    }

    [Fact]
    public void The_radio_declares_itself_analog_only_and_zone_less()
    {
        Assert.False(Caps.SupportsDigital);
        Assert.False(Caps.HasZones);
        Assert.Equal(128, Caps.MaxChannels);
        Assert.Equal(7, Caps.MaxNameLength);
    }

    [Fact]
    public void An_analog_only_radio_gets_no_digital_channels_contacts_or_group_lists()
    {
        var plug = Build(repeaters: 20).Codeplug;
        Assert.Empty(plug.Channels.OfType<DigitalChannel>());
        Assert.Empty(plug.Contacts);
        Assert.Empty(plug.RxGroupLists);
    }

    [Fact]
    public void A_zone_less_radio_gets_no_zones_or_scan_lists()
    {
        var plug = Build(repeaters: 20).Codeplug;
        Assert.Empty(plug.Zones);
        Assert.Empty(plug.ScanLists);
    }

    [Fact]
    public void The_generated_plug_validates_clean()
    {
        Assert.Empty(CodeplugValidator.Validate(Build(repeaters: 40).Codeplug, Caps));
    }

    [Fact]
    public void Every_name_fits_the_radios_field()
    {
        var plug = Build(repeaters: 40).Codeplug;
        Assert.All(plug.Channels, c => Assert.True(c.Name.Length <= Caps.MaxNameLength, c.Name));
        Assert.Equal(plug.Channels.Count, plug.Channels.Select(c => c.Name).Distinct().Count());
    }

    /// <summary>
    /// The point of the reservation: "the standard frequencies are in there" must not depend
    /// on how many repeaters happen to be in range. With far more repeaters than the radio
    /// can hold, GMRS and NOAA still land and the channel count stays legal.
    /// </summary>
    [Fact]
    public void Gmrs_and_noaa_survive_a_repeater_flood()
    {
        var plug = Build(repeaters: 400).Codeplug;

        Assert.True(plug.Channels.Count <= Caps.MaxChannels,
                    $"{plug.Channels.Count} channels exceed the radio's {Caps.MaxChannels}");
        Assert.Empty(CodeplugValidator.Validate(plug, Caps));

        for (int n = 1; n <= 22; n++)
            Assert.Contains(plug.Channels, c => c.Name == $"GMRS {n}");
        for (int n = 1; n <= 7; n++)
            Assert.Contains(plug.Channels, c => c.Name == $"WX{n}");
    }

    [Fact]
    public void Noaa_stays_receive_only_and_the_467_gmrs_interstitials_do_too()
    {
        var plug = Build(repeaters: 10, gmrsTx: true).Codeplug;   // even with the ack

        foreach (var wx in plug.Channels.Where(c => c.Name.StartsWith("WX", StringComparison.Ordinal)))
            Assert.Equal(TxPermit.Inhibited, wx.TxPermit);

        // GMRS 8-14 are the 467 MHz FRS interstitials: RX-only whatever the acknowledgment says.
        for (int n = 8; n <= 14; n++)
            Assert.Equal(TxPermit.Inhibited,
                         plug.Channels.Single(c => c.Name == $"GMRS {n}").TxPermit);
        Assert.Equal(TxPermit.Allowed, plug.Channels.Single(c => c.Name == "GMRS 1").TxPermit);
    }

    [Fact]
    public void Read_and_write_refuse_clearly_while_the_protocol_is_unverified()
    {
        var radio = Plugmatic.Radios.Uv5r.Uv5rRadio.Instance;
        Assert.False(radio.SupportsWrite);
        var e = Assert.Throws<Uv5rFormatException>(() => radio.Codec.Decode(new byte[16]));
        Assert.Contains("not implemented", e.Message);
    }
}
