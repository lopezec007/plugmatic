using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using Plugmatic.Core.Model;

namespace Plugmatic.Radios.Dm32uvRf.Format;

public sealed class Dm32uvRfFormatException(string message) : Exception(message);

/// <summary>
/// Channel frequency: the frequency in 10 Hz units written as eight decimal digits, stored as
/// a little-endian 32-bit word. 438.500 MHz is `00 00 85 43`. [format §3]
/// </summary>
public static class FrequencyField
{
    public static bool TryRead(ReadOnlySpan<byte> field, out Frequency frequency)
    {
        frequency = default;
        if (!Bcd.TryDecode(BinaryPrimitives.ReadUInt32LittleEndian(field), out uint tens) || tens == 0)
            return false;
        frequency = new Frequency(tens * 10UL);
        return true;
    }

    public static void Write(Span<byte> field, Frequency frequency)
    {
        ulong tens = frequency.Hz / 10;
        if (frequency.Hz % 10 != 0 || tens is 0 or > 99_999_999)
            throw new Dm32uvRfFormatException($"Frequency {frequency} MHz cannot be stored: the record holds 10 Hz steps below 1 GHz.");
        BinaryPrimitives.WriteUInt32LittleEndian(field, Bcd.Encode((uint)tens));
    }
}

/// <summary>
/// A DMR ID or talkgroup: eight decimal digits stored **big-endian**, the opposite byte order
/// from a frequency. ID 9992345 is `09 99 23 45`. [format §2, §5]
/// </summary>
public static class DmrIdField
{
    public static bool TryRead(ReadOnlySpan<byte> field, out uint id) =>
        Bcd.TryDecode(BinaryPrimitives.ReadUInt32BigEndian(field), out id);

    public static void Write(Span<byte> field, uint id)
    {
        if (id > 99_999_999)
            throw new Dm32uvRfFormatException($"DMR ID {id} has more than eight digits.");
        BinaryPrimitives.WriteUInt32BigEndian(field, Bcd.Encode(id));
    }
}

internal static class Bcd
{
    public static bool TryDecode(uint word, out uint value)
    {
        value = 0;
        for (int digit = 7; digit >= 0; digit--)
        {
            uint nibble = (word >> (digit * 4)) & 0xF;
            if (nibble > 9) return false;
            value = value * 10 + nibble;
        }
        return true;
    }

    public static uint Encode(uint value)
    {
        uint word = 0;
        for (int digit = 0; digit < 8; digit++, value /= 10)
            word |= value % 10 << (digit * 4);
        return word;
    }
}

/// <summary>
/// Tone word, little-endian. 0xFFFF and 0 both mean none. CTCSS is the tone in tenths of a
/// hertz as decimal digits (88.5 Hz is 0x0885). DCS sets bit 15, and bit 14 when inverted,
/// with the code's three octal digits written as hex digits (D023N is 0x8023, D023I 0xC023).
/// [format §3.1]
/// </summary>
public static class ToneCodec
{
    public const ushort None = 0xFFFF;

    public static SelectiveCall Decode(ushort word)
    {
        if (word is None or 0) return SelectiveCall.None;
        int d2 = (word >> 8) & 0xF, d1 = (word >> 4) & 0xF, d0 = word & 0xF;
        if ((word & 0x8000) != 0)
        {
            // Anything that is not three octal digits is not a code this layout defines.
            if (((word >> 12) & 0x3) != 0 || d2 > 7 || d1 > 7 || d0 > 7) return SelectiveCall.None;
            return SelectiveCall.Dcs(d2 << 6 | d1 << 3 | d0, (word & 0x4000) != 0);
        }
        int d3 = (word >> 12) & 0xF;
        // Bits 14-15 are the DCS flags, so a CTCSS word's leading digit cannot pass 3.
        if (d3 > 3 || d2 > 9 || d1 > 9 || d0 > 9) return SelectiveCall.None;
        return new SelectiveCall(ToneKind.Ctcss, d3 * 1000 + d2 * 100 + d1 * 10 + d0, false);
    }

    public static ushort Encode(SelectiveCall tone)
    {
        switch (tone.Kind)
        {
            case ToneKind.Ctcss:
                if (tone.Value is <= 0 or > 3999)
                    throw new Dm32uvRfFormatException($"CTCSS {tone} Hz cannot be stored in the tone word.");
                return (ushort)(tone.Value / 1000 << 12 | tone.Value / 100 % 10 << 8
                                | tone.Value / 10 % 10 << 4 | tone.Value % 10);
            case ToneKind.Dcs:
                if (tone.Value is < 0 or > 0x1FF)
                    throw new Dm32uvRfFormatException($"DCS code {tone} is not three octal digits.");
                return (ushort)(0x8000 | (tone.Inverted ? 0x4000 : 0)
                                | (tone.Value >> 6 & 7) << 8 | (tone.Value >> 3 & 7) << 4 | tone.Value & 7);
            default:
                return None;
        }
    }
}

/// <summary>
/// Name field: the text, then 0xFF padding, one byte a character. Read as Latin-1 so a name
/// another tool wrote comes back byte for byte. [format §9]
/// </summary>
public static class NameField
{
    public static string Read(ReadOnlySpan<byte> field)
    {
        int end = 0;
        while (end < field.Length && field[end] != 0xFF && field[end] != 0x00) end++;
        return Encoding.Latin1.GetString(field[..end]);
    }

    public static void Write(Span<byte> field, string value)
    {
        if (value.Length > field.Length)
            throw new Dm32uvRfFormatException($"Name '{value}' is {value.Length} characters; the field holds {field.Length}.");
        field.Fill(0xFF);
        for (int i = 0; i < value.Length; i++)
        {
            // 0xFF ends a field and 0x00 is read as its end, so neither can be part of a name.
            if (value[i] is < (char)0x20 or > (char)0xFE)
                throw new Dm32uvRfFormatException($"Name '{value}' has a character this radio's name field cannot hold.");
            field[i] = (byte)value[i];
        }
    }

    /// <summary>Rewrite only when the text differs, so another tool's padding style survives.</summary>
    public static void WriteIfChanged(Span<byte> field, string value)
    {
        if (Read(field) != value) Write(field, value);
    }
}

/// <summary>
/// The channel power byte. 0 means "the radio's own default power", a setting kept outside the
/// codeplug. 1-10 is a ten-step scale which this firmware spreads over the DM-32UV's five
/// levels. [format §3.2]
/// </summary>
public static class PowerCodec
{
    /// <summary>The radio's default power: a menu setting, 1 W as shipped. [format §3.2]</summary>
    public const byte RadioDefault = 0;

    public static PowerLevel Decode(byte raw)
    {
        if (raw == RadioDefault) return PowerLevel.Low;
        int step = Math.Min(raw - 1, 9);
        return ((step * 4 + 4) / 9) switch
        {
            0 => PowerLevel.ExtraLow,
            1 => PowerLevel.Low,
            2 => PowerLevel.Medium,
            3 => PowerLevel.High,
            _ => PowerLevel.Turbo,
        };
    }

    /// <summary>The byte this firmware itself writes for each of its five levels.</summary>
    public static byte Encode(PowerLevel level) => level switch
    {
        PowerLevel.ExtraLow => 1,
        PowerLevel.Low => 3,
        PowerLevel.Medium => 6,
        PowerLevel.High => 8,
        PowerLevel.Turbo => 10,
        _ => throw new Dm32uvRfFormatException($"No power byte for {level}."),
    };

    /// <summary>A wattage as the radio's power menu writes it: "500 mW", "2.5 W".</summary>
    public static string MenuName(decimal watts) =>
        watts < 1m
            ? string.Create(CultureInfo.InvariantCulture, $"{watts * 1000m:0} mW")
            : string.Create(CultureInfo.InvariantCulture, $"{watts:0.#} W");
}

/// <summary>
/// Channel records this codec encoded, as they were written to the radio and read back from
/// it on 2026-12-15 (run `20261215_155436`), kept for the hardware anchors. They are test
/// channels plugmatic made up; nothing of the operator's is in them. [format §10]
/// </summary>
internal static class AnchorRecords
{
    public static ReadOnlySpan<byte> Ctcss885Wide => Convert.FromHexString(
        "504d20433838352057494445ffffffff00506514005065140001000000000000" +
        "001085080000000016000000000000000000000200000000");

    public static ReadOnlySpan<byte> Dcs023Normal => Convert.FromHexString(
        "504d20443032334effffffffffffffff00656514006565140001000000000000" +
        "ffff23800000000016000000000000000000000000000000");

    public static ReadOnlySpan<byte> Dcs023Inverted => Convert.FromHexString(
        "504d204430323349ffffffffffffffff00806514008065140001000000000000" +
        "ffff23c00000000016000000000000000000000000000000");

    public static ReadOnlySpan<byte> RxOnly => Convert.FromHexString(
        "504d2052584f4e4c59ffffffffffffff50626144506261440001000000000000" +
        "ffffffff0000000016000000000000000000000400000000");

    public static ReadOnlySpan<byte> DmrSlot2Cc7 => Convert.FromHexString(
        "504d20444d522054533220434337ffff00756144007561440101000000000000" +
        "ffffffff0000000016000001070001000040000000000000");
}
