using Plugmatic.Radios.Uv5r.Format;
using Plugmatic.Radios.Uv5r.Protocol;

namespace Plugmatic.Radios.Uv5r;

/// <summary>
/// Baofeng UV-5RA: 128 analog memories, no zones, no digital mode.
///
/// Build-only for now. The codeplug it generates is complete and validated against the
/// radio's real limits, but reading and writing await a radio that answers a handshake —
/// see docs/formats/uv5r-protocol.md.
/// </summary>
public sealed class Uv5rRadio : IRadioDefinition
{
    public static readonly Uv5rRadio Instance = new();

    public string Model => "uv5r";
    public string DisplayName => "Baofeng UV-5RA";
    public IRadioCodec Codec => Uv5rCodec.Instance;
    public IRadioProtocol CreateProtocol() => new Uv5rProtocol();

    /// <summary>Not yet observed — the radio has never completed an identify. [protocol §1]</summary>
    public IReadOnlyList<string> IdentifiesAs { get; } = [];

    /// <summary>
    /// Programming cables for this family are generic USB-serial bridges, and the same IDs
    /// appear on cables for other radios — a match is a hint, never a positive
    /// identification.
    /// </summary>
    public IReadOnlyList<string> KnownUsbIds { get; } = ["1a86:7523", "067b:2303", "0403:6001"];

    public bool SupportsWrite => false;
}
