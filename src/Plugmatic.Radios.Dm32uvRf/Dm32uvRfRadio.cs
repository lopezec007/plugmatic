using Plugmatic.Radios.Dm32uvRf.Format;
using Plugmatic.Radios.Dm32uvRf.Protocol;

namespace Plugmatic.Radios.Dm32uvRf;

/// <summary>
/// A Baofeng DM-32UV running RadioFoundry (github.com/RadioFoundry/RadioFoundry) instead of
/// Baofeng's firmware. Same hardware and the same cable as <c>dm32uv</c>, and nothing else in
/// common: a different protocol, a different codeplug layout, different limits, five power
/// levels where the stock firmware has three. It is registered as its own radio because every
/// one of those is a fact about what is running on the unit, not about the unit.
///
/// Protocol and layout come from RadioFoundry's published specifications (MIT), read for
/// facts and written up in docs/formats/dm32uv-rf-*.md. No RadioFoundry code is included.
///
/// Proven on one radio, 2026-12-15, running a build of the commit those documents were
/// written from: the bring-up ladder is recorded gate by gate in dm32uv-rf-protocol.md §9
/// and the screen readings in dm32uv-rf-format.md §10. A different RadioFoundry build is a
/// different radio as far as that evidence goes.
/// </summary>
public sealed class Dm32uvRfRadio : IRadioDefinition
{
    public static readonly Dm32uvRfRadio Instance = new();

    public string Model => "dm32uv-rf";
    public string DisplayName => "Baofeng DM-32UV (RadioFoundry firmware)";
    public IRadioCodec Codec => Dm32uvRfCodec.Instance;
    public IRadioProtocol CreateProtocol() => new Dm32uvRfProtocol();

    /// <summary>
    /// The board name RadioFoundry reports over its debug link. The CPS radio type cannot
    /// serve: this radio reports the same type as several unrelated ones. [protocol §3, §4]
    /// </summary>
    public IReadOnlyList<string> IdentifiesAs { get; } = [Dm32uvRfProtocol.ExpectedBoard];

    /// <summary>The same K-plug cables as the stock radio; the USB bridge is in the cable.</summary>
    public IReadOnlyList<string> KnownUsbIds { get; } = ["1a86:7523", "0403:6001", "067b:2303"];

    /// <summary>
    /// On since gate 9 of the hardware ladder, 2026-12-15: a full generated plug — 312
    /// channels across three banks, 41 zones, 41 contacts — written to the radio, verified by
    /// the write flow, and read back identical from a new session. [dm32uv-rf-protocol.md §9]
    /// </summary>
    public bool SupportsWrite => true;
}
