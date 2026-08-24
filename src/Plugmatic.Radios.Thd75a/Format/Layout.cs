namespace Plugmatic.Radios.Thd75a.Format;

/// <summary>
/// The TH-D75A codeplug layout, per docs/formats/thd75a-format.md.
///
/// A flat 500,480-byte address space, transferred as 1,955 blocks of 256 bytes. Unlike the
/// HA1G there are no named sections; unlike the AnyTone there are no banks and no mirrors.
/// </summary>
public static class Layout
{
    /// <summary>Transfer block size, fixed in the capture. [protocol §4]</summary>
    public const int BlockSize = 256;

    /// <summary>0x07A300. 1,955 blocks of 256 bytes. [protocol §4.1]</summary>
    public const int ImageSize = 1955 * BlockSize;

    /// <summary>Memories 0-999. The radio's display numbers them from 000, and so does this.</summary>
    public const int MaxChannels = 1000;

    /// <summary>Memory groups 0-29, plus a fixed "Weather" group the operator cannot reassign.</summary>
    public const int MaxGroups = 30;

    // ---- channel records ----------------------------------------------------

    public const int ChannelBase = 0x4000;
    public const int ChannelRecordSize = 40;

    /// <summary>
    /// Records **do not straddle a 256-byte page**: six 40-byte records fill 240 bytes and the
    /// remaining 16 are padding.
    ///
    /// Worth stating loudly because assuming a flat array is the natural mistake and it is not
    /// obviously wrong — the first six memories land exactly where a flat stride of 40 would
    /// put them, and only memory 6 onwards diverges. A decoder built on that assumption reads
    /// plausible-looking rubbish from the middle of the previous record's callsign fields
    /// rather than failing. [format §3.1]
    /// </summary>
    public const int RecordsPerPage = 6;

    public static int ChannelOffset(int index) =>
        ChannelBase + index / RecordsPerPage * BlockSize + index % RecordsPerPage * ChannelRecordSize;

    // ---- per-memory band / group table --------------------------------------

    /// <summary>
    /// Four bytes per memory: `[0]` band index (0xFF when the memory is empty), `[1]` zero,
    /// `[2]` group index 0-29, `[3]` 0xFF. Located by an offline differential — changing one
    /// memory's group moved exactly one byte. [format §3.3]
    /// </summary>
    public const int MemoryFlagsBase = 0x2000;
    public const int MemoryFlagsSize = 4;

    public static int MemoryFlagsOffset(int index) => MemoryFlagsBase + index * MemoryFlagsSize;

    /// <summary>Band index byte, which doubles as the in-use marker.</summary>
    public const int FlagsBandOffset = 0;
    public const int FlagsGroupOffset = 2;

    /// <summary>Band byte of an unused memory. The whole record is 0xFF-filled too.</summary>
    public const byte BandEmpty = 0xFF;

    // ---- names --------------------------------------------------------------

    /// <summary>16 bytes per memory, NUL-padded, flat — 16 divides the page size, so no padding.</summary>
    public const int NameBase = 0x10000;
    public const int NameLength = 16;

    public static int NameOffset(int index) => NameBase + index * NameLength;

    /// <summary>Group names: 16 bytes each, 30 of them, then a fixed "Weather" entry.</summary>
    public const int GroupNameBase = 0x14800;

    public static int GroupNameOffset(int group) => GroupNameBase + group * NameLength;

    // ---- channel record field offsets ---------------------------------------

    public const int RecRxFrequency = 0;    // u32 LE, Hz
    public const int RecOffset = 4;         // u32 LE, Hz — magnitude only; direction is in RecFlags
    public const int RecSteps = 8;          // high nibble: tuning step; low nibble: split step
    public const int RecMode = 9;           // high nibble: modulation; low nibble unmodelled
    public const int RecFlags = 10;         // tone-mode bits | duplex direction
    public const int RecTxTone = 11;        // CTCSS index, transmit
    public const int RecRxTone = 12;        // CTCSS index, receive
    public const int RecDcs = 13;           // DCS index
    public const int RecCross = 14;         // high nibble: cross-mode; low nibble constant 0xC
    public const int RecUrCall = 15;        // 8 bytes
    public const int RecRpt1Call = 23;      // 8 bytes
    public const int RecRpt2Call = 31;      // 8 bytes
    public const int CallsignLength = 8;

    // ---- rec[10] bits -------------------------------------------------------

    public const byte ToneTx = 0x80;        // CTCSS sent
    public const byte ToneSquelch = 0x40;   // CTCSS receive squelch
    public const byte ToneDcs = 0x20;       // DCS both ways
    public const byte ToneCross = 0x10;     // cross mode; RecCross says which
    public const byte DuplexMask = 0x03;    // 0 simplex, 1 "+", 2 "-"

    // ---- rec[9] modulation --------------------------------------------------

    /// <summary>
    /// Modulation index, in the high nibble of <see cref="RecMode"/>. The order is the radio's
    /// own and is confirmed against its `ME` reports for every occupied memory in the factory
    /// read: FM 0, DV 1, AM 2, LSB 3, USB 4, CW 5, NFM 6. [format §4.2]
    /// </summary>
    public const int ModeFm = 0;
    public const int ModeDv = 1;
    public const int ModeAm = 2;
    public const int ModeLsb = 3;
    public const int ModeUsb = 4;
    public const int ModeCw = 5;
    public const int ModeNfm = 6;
}
