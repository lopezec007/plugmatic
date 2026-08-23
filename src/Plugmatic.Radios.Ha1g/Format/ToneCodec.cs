using Plugmatic.Core.Model;

namespace Plugmatic.Radios.Ha1g.Format;

/// <summary>
/// The HA1G tone word: two **big-endian** bytes whose top two bits are a type field.
/// [ha1g-format.md §3.5]
///
/// <code>
///   00xxxxxxxxxxxxxx   no tone (the word is 0x0000)
///   01vvvvvvvvvvvvvv   CTCSS, value = tenths of a hertz
///   10.....vvvvvvvvv   DCS, normal polarity, value = the octal code
///   11.....vvvvvvvvv   DCS, inverted polarity
/// </code>
///
/// Both encodings are arithmetic rather than table lookups, which is the stronger case to be
/// in: a shifted table has per-entry freedom to hide in and a formula does not. That is not
/// the same as being verified — see the anchor debts in format §7.
///
/// Note that polarity is bit 14 here, **not** bit 9 as on the DM-32UV. The DM-32's flag was
/// once written down as 0x8000 on nothing more than "it was the only spare bit", and that
/// guess inverted the meaning of every DCS channel until somebody attacked it deliberately.
/// The value used here comes from a differential that changed polarity alone and moved
/// exactly one byte. [known-traps §1]
/// </summary>
public static class ToneCodec
{
    private const ushort TypeMask = 0xC000;
    private const ushort TypeNone = 0x0000;
    private const ushort TypeCtcss = 0x4000;
    private const ushort TypeDcsNormal = 0x8000;
    private const ushort TypeDcsInverted = 0xC000;

    private const ushort CtcssMask = 0x3FFF;
    private const ushort DcsMask = 0x01FF;

    /// <summary>Highest CTCSS the field can hold, in tenths of a hertz.</summary>
    public const int MaxCtcssTenths = CtcssMask;
    /// <summary>Highest DCS code the field can hold, as an octal number (0o777).</summary>
    public const int MaxDcsCode = DcsMask;

    public static SelectiveCall Decode(ushort word) => (word & TypeMask) switch
    {
        TypeNone => SelectiveCall.None,
        TypeCtcss => new SelectiveCall(ToneKind.Ctcss, word & CtcssMask, false),
        TypeDcsNormal => SelectiveCall.Dcs(word & DcsMask, inverted: false),
        _ => SelectiveCall.Dcs(word & DcsMask, inverted: true),
    };

    public static ushort Encode(SelectiveCall call) => call.Kind switch
    {
        ToneKind.None => 0x0000,
        ToneKind.Ctcss => call.Value is > 0 and <= MaxCtcssTenths
            ? (ushort)(TypeCtcss | call.Value)
            : throw new Ha1gFormatException(
                $"CTCSS {call} is outside the field's range (0.1-{MaxCtcssTenths / 10m:0.0} Hz)."),
        ToneKind.Dcs => call.Value is >= 0 and <= MaxDcsCode
            ? (ushort)((call.Inverted ? TypeDcsInverted : TypeDcsNormal) | call.Value)
            : throw new Ha1gFormatException($"DCS code {call} is outside the field's 9-bit range."),
        _ => 0x0000,
    };

    /// <summary>Read a tone word at `offset`. Big-endian, unlike every other field here.</summary>
    public static SelectiveCall Read(ReadOnlySpan<byte> record, int offset) =>
        Decode((ushort)(record[offset] << 8 | record[offset + 1]));

    public static void Write(Span<byte> record, int offset, SelectiveCall call)
    {
        ushort word = Encode(call);
        record[offset] = (byte)(word >> 8);
        record[offset + 1] = (byte)word;
    }
}
