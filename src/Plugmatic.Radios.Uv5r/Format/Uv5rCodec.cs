using Plugmatic.Core.Model;

namespace Plugmatic.Radios.Uv5r.Format;

public sealed class Uv5rFormatException(string message) : Exception(message);

/// <summary>
/// Baofeng UV-5RA capabilities. Encode/Decode are **not implemented**: the memory layout
/// has not been verified against this radio, and this project does not ship a codec built
/// from unverified facts. `plugmatic build --radio uv5r` works today — it only needs the
/// limits below — and produces a plug that can be reviewed before any of it reaches a
/// radio. [uv5r-format.md]
/// </summary>
public sealed class Uv5rCodec : IRadioCodec
{
    public static readonly Uv5rCodec Instance = new();

    /// <summary>
    /// 128 memories, no zones, no DMR. Bands are the UV-5RA's published TX ranges; NOAA
    /// (162 MHz) is inside the VHF range but is generated receive-only regardless (I4), and
    /// GMRS (462/467 MHz) sits inside the UHF range.
    /// </summary>
    public RadioCapabilities Capabilities { get; } = new(
        Model: "uv5r",
        MaxChannels: 128,
        MaxZones: 0,                       // the radio has no zone concept at all
        MaxChannelsPerZone: 0,
        MaxContacts: 0,                    // analog only
        MaxGroupLists: 0,
        MaxContactsPerGroupList: 0,
        MaxScanLists: 0,
        MaxChannelsPerScanList: 0,
        MaxNameLength: 7,                  // 7-character display names
        TxBands:
        [
            new BandRange(Frequency.FromMHz(136m), Frequency.FromMHz(174m)),
            new BandRange(Frequency.FromMHz(400m), Frequency.FromMHz(520m)),
        ])
    {
        SupportsDigital = false,
    };

    private const string NotYet =
        "The UV-5RA codec is not implemented: its memory layout has not been verified " +
        "against hardware, and this project does not build a codec from unverified facts. " +
        "`plugmatic build --radio uv5r` works and needs no radio. [uv5r-format.md]";

    public byte[] Encode(Codeplug ir, ReadOnlyMemory<byte>? baseImage = null) =>
        throw new Uv5rFormatException(NotYet);

    public Codeplug Decode(ReadOnlyMemory<byte> image) => throw new Uv5rFormatException(NotYet);

    public ImageComparison Compare(ReadOnlyMemory<byte> a, ReadOnlyMemory<byte> b) =>
        throw new Uv5rFormatException(NotYet);
}
