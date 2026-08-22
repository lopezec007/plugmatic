using Plugmatic.Radios.Uv5r.Format;
using Plugmatic.Radios.Uv5r.Protocol;

namespace Plugmatic.Radios.Uv5r;

/// <summary>
/// Baofeng UV-5RA: 128 analog memories, no zones, no digital mode.
///
/// The serial protocol is implemented from USB captures of CHIRP talking to this radio
/// (docs/formats/uv5r-protocol.md). The codec is not: the channel format has not been
/// derived yet, so `read` can fetch an image but not decode it, and `write` stays off.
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
