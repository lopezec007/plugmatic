using Plugmatic.Core.Model;
using Plugmatic.Radios.Uv5r.Format;

namespace Plugmatic.Tests;

/// <summary>
/// Codec facts from docs/formats/uv5r-format.md, checked against the radio's own image where
/// one is archived. The round-trip test is the important one: the codec rewrites only the
/// channel tables, so encoding what it decoded must reproduce the image exactly — including
/// the settings and power-on messages it does not model.
/// </summary>
public class Uv5rCodecTests
{
    private static readonly Plugmatic.Radios.IRadioCodec Codec = Uv5rCodec.Instance;

    /// <summary>A real image from this radio, when one has been archived.</summary>
    internal static byte[]? RadioImage()
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                               "Plugmatic", "radios", "uv5r");
        if (!Directory.Exists(dir)) return null;
        var f = Directory.EnumerateFiles(dir, "*.bin", SearchOption.AllDirectories)
            .Where(p => new FileInfo(p).Length == Layout.ImageSize)
            .OrderBy(p => p).FirstOrDefault();
        return f is null ? null : File.ReadAllBytes(f);
    }

    [Fact]
    public void Round_trip_of_the_real_radio_image_is_byte_exact()
    {
        if (RadioImage() is not { } image) return;          // skipped where no image is archived
        var back = Codec.Encode(Codec.Decode(image), image);
        var cmp = Codec.Compare(image, back);
        Assert.True(cmp.Equal, "round trip changed:\n  " + string.Join("\n  ", cmp.Differences.Take(20)));
    }

    [Fact]
    public void The_real_image_decodes_to_analog_channels_with_sane_frequencies()
    {
        if (RadioImage() is not { } image) return;
        var ir = Codec.Decode(image);
        Assert.NotEmpty(ir.Channels);
        Assert.All(ir.Channels, c => Assert.IsType<AnalogChannel>(c));
        Assert.All(ir.Channels, c => Assert.True(
            c.RxFrequency.Hz is > 100_000_000 and < 600_000_000, $"{c.Name} {c.RxFrequency}"));
        Assert.Empty(ir.Zones);
        Assert.Empty(ir.Contacts);
    }

    [Fact]
    public void Editing_one_channel_name_rewrites_only_that_name()
    {
        if (RadioImage() is not { } image) return;
        var ir = Codec.Decode(image);
        ir.Channels[0].Name = "ZZTOP";

        var written = Codec.Encode(ir, image);
        var cmp = Codec.Compare(image, written);
        Assert.Single(cmp.Differences);
        Assert.StartsWith("0x1000", cmp.Differences[0]);     // the name table, nothing else
    }

    [Theory]
    [InlineData(462.5625, new byte[] { 0x50, 0x62, 0x25, 0x46 })]
    [InlineData(162.4000, new byte[] { 0x00, 0x00, 0x24, 0x16 })]
    [InlineData(145.8250, new byte[] { 0x00, 0x25, 0x58, 0x14 })]
    public void Bcd_frequencies_are_least_significant_byte_first(double mhz, byte[] expected)
    {
        var buf = new byte[4];
        Uv5rCodec.EncodeBcdFrequency(buf, Frequency.FromMHz((decimal)mhz));
        Assert.Equal(expected, buf);
        Assert.Equal(Frequency.FromMHz((decimal)mhz).Hz, Uv5rCodec.DecodeBcdFrequency(buf).Hz);
    }

    [Fact]
    public void Power_and_bandwidth_map_to_the_bits_the_radio_uses()
    {
        if (RadioImage() is not { } image) return;
        var ir = Codec.Decode(image);

        // The regulatory split this radio's own plug follows: 467 MHz FRS interstitials are
        // low power and narrow, the 462 MHz channels are not. [format §2.2]
        var frs = ir.Channels.OfType<AnalogChannel>()
            .Where(c => c.RxFrequency.Hz is > 467_000_000 and < 468_000_000).ToList();
        Assert.NotEmpty(frs);
        Assert.All(frs, c => Assert.Equal(PowerLevel.Low, c.Power));
        Assert.All(frs, c => Assert.False(c.WideBandwidth));

        var gmrs = ir.Channels.OfType<AnalogChannel>()
            .Where(c => c.RxFrequency.Hz is > 462_000_000 and < 463_000_000).ToList();
        Assert.NotEmpty(gmrs);
        Assert.All(gmrs, c => Assert.Equal(PowerLevel.High, c.Power));
        Assert.All(gmrs, c => Assert.True(c.WideBandwidth));
    }

    [Fact]
    public void Encoding_without_a_base_image_is_refused()
    {
        var e = Assert.Throws<Uv5rFormatException>(() => Codec.Encode(new Codeplug()));
        Assert.Contains("base image", e.Message);
    }

    /// <summary>
    /// Receive-only is an all-0xFF TX field: verified by setting two channels to duplex=off in
    /// CHIRP and diffing the image. This is the safety-critical one — NOAA and the 467 MHz
    /// interstitials are built receive-only, and encoding them as transmit-capable would put a
    /// transmit-enabled channel on a weather frequency. [format §2.3]
    /// </summary>
    [Fact]
    public void Receive_only_is_an_all_FF_tx_field_and_round_trips()
    {
        if (RadioImage() is not { } image) return;
        var ir = Codec.Decode(image);
        var target = (AnalogChannel)ir.Channels[0];
        target.TxPermit = TxPermit.Inhibited;

        var written = Codec.Encode(ir, image);
        int at = Layout.ChannelOffset(target.MemoryIndex!.Value);
        Assert.Equal(new byte[] { 0xFF, 0xFF, 0xFF, 0xFF }, written[(at + 4)..(at + 8)]);
        Assert.Equal(image[at..(at + 4)], written[at..(at + 4)]);       // RX untouched

        var back = (AnalogChannel)Codec.Decode(written).Channels[0];
        Assert.Equal(TxPermit.Inhibited, back.TxPermit);
    }

    [Fact]
    public void A_transmit_capable_channel_keeps_a_real_tx_frequency()
    {
        if (RadioImage() is not { } image) return;
        var ir = Codec.Decode(image);
        var tx = ir.Channels.OfType<AnalogChannel>().First(c => c.TxPermit == TxPermit.Allowed);
        int at = Layout.ChannelOffset(tx.MemoryIndex!.Value);
        var written = Codec.Encode(ir, image);
        Assert.NotEqual(new byte[] { 0xFF, 0xFF, 0xFF, 0xFF }, written[(at + 4)..(at + 8)]);
    }

    [Fact]
    public void A_digital_channel_is_refused()
    {
        if (RadioImage() is not { } image) return;
        var ir = Codec.Decode(image);
        ir.Channels[0] = new DigitalChannel
        {
            Name = "DMR", RxFrequency = Frequency.FromMHz(446.0m), TxFrequency = Frequency.FromMHz(446.0m),
        };
        Assert.Throws<Uv5rFormatException>(() => Codec.Encode(ir, image));
    }
}
