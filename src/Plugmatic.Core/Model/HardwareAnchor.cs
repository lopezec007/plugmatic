namespace Plugmatic.Core.Model;

/// <summary>
/// A fact a human read off the radio's own display, pinned as a test.
///
/// This exists because of a failure mode nothing else in the suite can see. Twice now, an
/// encoder and a decoder have agreed with each other and both been wrong: the AnyTone's
/// CTCSS table was missing its leading 62.5 Hz entry, so 71 channels were programmed one
/// tone low; the UV-5R stores DCS as a one-based index into the standard table rather than
/// as octal digits, so a channel written as D047 came out as D263. Both survived a
/// byte-exact round trip, because a round trip only proves the two directions are inverses —
/// never that either one matches the radio.
///
/// The only evidence that breaks that tie is somebody looking at the screen. An anchor turns
/// that one-off observation into a permanent regression test: it drives the real decode path
/// and asserts the result against what the radio actually showed.
///
/// <see cref="Actual"/> is a delegate rather than a value so the anchor exercises the codec
/// as it stands today, not as it stood when the note was written.
/// </summary>
/// <param name="Table">Which lookup this pins, e.g. "CTCSS". Two anchors per table are
/// required: one cannot tell an offset apart from a scale error.</param>
/// <param name="Raw">The wire value, as the format doc writes it (e.g. "0x0D").</param>
/// <param name="Displayed">Exactly what the radio showed for it.</param>
/// <param name="Actual">Runs the codec's own decode path and renders it the same way.</param>
/// <param name="Verified">When a human confirmed it, and on which unit.</param>
public sealed record HardwareAnchor(
    string Table,
    string Raw,
    string Displayed,
    Func<string> Actual,
    string Verified)
{
    public bool Holds() => Actual() == Displayed;

    public override string ToString() => $"{Table} {Raw} should display as {Displayed}";
}
