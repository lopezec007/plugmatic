using Plugmatic.Radios.Uv5r.Format;
using Plugmatic.Radios.Uv5r.Protocol;

namespace Plugmatic.Radios.Uv5r;

/// <summary>
/// Baofeng UV-5RA: 128 analog memories, no zones, no digital mode.
///
/// Protocol and codec are both hardware-verified: a full read reproduces the image CHIRP
/// saved from this radio byte for byte, the codec round-trips that image exactly, and write
/// framing passed ladder step 4 on an unused memory slot.
///
/// `SupportsWrite` is still false, for one specific reason: how this radio represents a
/// receive-only channel is unknown, and the generated plug is full of them — NOAA and the
/// 467 MHz GMRS interstitials. See uv5r-format.md §2.3.
/// </summary>
public sealed class Uv5rRadio : IRadioDefinition
{
    public static readonly Uv5rRadio Instance = new();

    public string Model => "uv5r";
    public string DisplayName => "Baofeng UV-5RA";
    public IRadioCodec Codec => Uv5rCodec.Instance;
    public IRadioProtocol CreateProtocol() => new Uv5rProtocol();

    /// <summary>What <see cref="Protocol.Uv5rProtocol"/> reports after a successful handshake.</summary>
    public IReadOnlyList<string> IdentifiesAs { get; } = ["UV-5R"];

    /// <summary>9600-8-N-1. [uv5r-protocol.md §1]</summary>
    public int BaudRate => 9600;

    /// <summary>
    /// Programming cables for this family are generic USB-serial bridges, and the same IDs
    /// appear on cables for other radios — a match is a hint, never a positive
    /// identification.
    /// </summary>
    public IReadOnlyList<string> KnownUsbIds { get; } = ["1a86:7523", "067b:2303", "0403:6001"];

    public bool SupportsWrite => false;
}
