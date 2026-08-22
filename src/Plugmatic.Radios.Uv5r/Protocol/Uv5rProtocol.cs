namespace Plugmatic.Radios.Uv5r.Protocol;

public sealed class Uv5rProtocolException(string message) : Exception(message);

/// <summary>
/// Placeholder serial protocol for the Baofeng UV-5RA.
///
/// Nothing is implemented because nothing could be verified: on 2026-08-22 this radio
/// stayed silent through every published UV-5R-family handshake, across five baud rates and
/// all four DTR/RTS combinations — 40 combinations, no byte ever returned — on a cable that
/// had been talking to a DM-32UV minutes earlier. Until it answers, there is no hardware to
/// verify a protocol against, and this project does not implement one from memory.
/// [uv5r-protocol.md §1]
/// </summary>
public sealed class Uv5rProtocol : IRadioProtocol
{
    private const string NotYet =
        "The UV-5RA serial protocol is not implemented — the radio has not yet answered a " +
        "handshake, so there is nothing to verify against. See docs/formats/uv5r-protocol.md " +
        "for what was tried. `plugmatic build --radio uv5r` needs no radio and works today.";

    public Task<RadioIdentity> IdentifyAsync(ISerialLink link, CancellationToken ct) =>
        throw new Uv5rProtocolException(NotYet);

    public Task<byte[]> ReadImageAsync(ISerialLink link, IProgress<TransferProgress>? progress, CancellationToken ct) =>
        throw new Uv5rProtocolException(NotYet);

    public Task WriteImageAsync(ISerialLink link, ReadOnlyMemory<byte> image, ReadOnlyMemory<byte>? baseline,
                                IProgress<TransferProgress>? progress, CancellationToken ct) =>
        throw new Uv5rProtocolException(NotYet);

    public Task EndSessionAsync(ISerialLink link, CancellationToken ct) => Task.CompletedTask;
}
