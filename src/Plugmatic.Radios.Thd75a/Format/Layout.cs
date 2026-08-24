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

    // ---- volatile regions ---------------------------------------------------

    /// <summary>
    /// The radio's two live VFO records — band A and band B — in the same 40-byte shape as a
    /// memory. Masked when comparing images, because the radio **rewrites them itself** the
    /// moment a codeplug is written, with no operator action.
    ///
    /// Bounded by evidence rather than by guesswork, which matters: masking is how a real write
    /// failure gets hidden. The extent is exactly two records because the radio says so — `FO 0`
    /// and `FO 1` report these two byte for byte, and `FO 2` onwards answer `N`. What moved in
    /// the first full-plug write was nine bytes across both of them: an offset the radio
    /// cleared, a tuning step and modulation it recomputed, and tone bytes it reset.
    ///
    /// Everything plugmatic models lives elsewhere, so a genuine write failure inside this
    /// window would be a failure to restore tuning state the operator changes with the dial.
    /// [format §2]
    /// </summary>
    public const int VfoBase = 0x000300;
    public const int VfoCount = 2;
    public const int VfoLength = VfoCount * ChannelRecordSize;   // 0x000300 - 0x000350

    public static bool IsVolatile(int address) =>
        address >= VfoBase && address < VfoBase + VfoLength;

    // ---- the write plan -----------------------------------------------------

    /// <summary>
    /// The 6-byte validity header at `0x000000`. Byte 0 reads `0x04` on a good codeplug.
    ///
    /// The vendor tool treats a write as a **transaction** around this: it reads these six
    /// bytes, immediately writes them back with byte 0 forced to <see cref="HeaderInvalid"/>,
    /// writes the whole body, and only then restores the original six bytes and commits. A
    /// write interrupted anywhere in the middle therefore leaves the radio holding a codeplug
    /// it can see is incomplete, rather than a plausible-looking half-written one.
    ///
    /// Reproduced exactly. This is the single most valuable thing in the write capture and it
    /// costs two extra frames. [protocol §7.2]
    /// </summary>
    public const int HeaderOffset = 0x000000;
    public const int HeaderLength = 6;
    public const byte HeaderInvalid = 0xFF;

    /// <summary>
    /// The first body write, which also carries the invalidated header. 48 bytes at zero —
    /// deliberately stopping at `0x30`, because `0x30`-`0x38` is one of the regions the vendor
    /// tool never writes.
    /// </summary>
    public const int HeaderPageLength = 0x30;

    /// <summary>
    /// Address ranges the vendor tool writes, in its order. `[Start, End)`.
    ///
    /// **This list is the safety boundary and is not an optimisation.** The 70,892 bytes it
    /// leaves out — 14.2% of the image — are regions the vendor tool reads and never writes,
    /// and the large one at `0x015000` is exactly where this radio keeps its APRS receive log,
    /// its battery/status text and its recently-used list. Writing outside this list is the
    /// move that destroyed an operator's codeplug twice on the AnyTone; there is no reason to
    /// believe this radio is more forgiving, and every reason not to find out.
    ///
    /// Each run is chunked into frames at 256-byte page boundaries, which is what the capture
    /// shows and which falls out of the addressing anyway. [protocol §7.3]
    /// </summary>
    public static readonly (int Start, int End)[] WritableRanges =
    [
        (0x000000, 0x000030),
        (0x000038, 0x0003B4),
        (0x000400, 0x000768),
        (0x000800, 0x015000),
        (0x024D00, 0x04C000),
        (0x04CD00, 0x04CF00),
        (0x04D400, 0x04E000),
        (0x04E400, 0x04FF00),
        (0x050000, 0x07A300),
    ];

    /// <summary>True where the vendor tool is known to write. Everything else is left alone.</summary>
    public static bool IsWritable(int address)
    {
        foreach (var (start, end) in WritableRanges)
            if (address >= start && address < end) return true;
        return false;
    }

    /// <summary>
    /// The frames a full write sends, in order: address and length, chunked at page
    /// boundaries. Excludes the two header frames, which bracket this sequence.
    /// </summary>
    public static IEnumerable<(int Address, int Length)> WriteFrames()
    {
        foreach (var (start, end) in WritableRanges)
        {
            int at = start;
            while (at < end)
            {
                // Split at the next 256-byte boundary so no frame straddles a page, matching
                // the capture frame for frame.
                int next = Math.Min(end, (at / BlockSize + 1) * BlockSize);
                yield return (at, next - at);
                at = next;
            }
        }
    }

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

    /// <summary>
    /// The low nibble of <see cref="RecMode"/>, which plugmatic does not model as a field but
    /// must produce correctly for a record it creates from nothing.
    ///
    /// Fully determined, and verified against all 76 occupied memories of a real image:
    /// bit 0 is always set, bit 2 marks a sub-30 MHz memory, bit 3 marks narrow FM. Nothing
    /// else was ever seen set.
    /// </summary>
    public static byte ModeLowNibble(ulong rxHz, bool narrowFm) =>
        (byte)(0x01 | (rxHz < 30_000_000 ? 0x04 : 0x00) | (narrowFm ? 0x08 : 0x00));

    /// <summary>
    /// The cross-tone table, in <see cref="RecCross"/>'s high nibble. Cross mode is how this
    /// radio expresses any tone arrangement that is not symmetric — including the common case
    /// of a DCS code sent but not required on receive, which the plain DCS bit cannot do
    /// because it applies both ways.
    ///
    /// Index 3 is **hardware-anchored**: memory 037 carries 88.5 out and 123.0 in, and the
    /// operator confirmed which way round the radio shows them. The other three come from the
    /// same four-entry table and were confirmed by round-tripping a constructed record through
    /// an independent decoder; nobody has yet read one off the display, which is recorded as an
    /// anchor debt. [format §4.6]
    /// </summary>
    public const int CrossDcsToNone = 0;      // DCS out, nothing required in
    public const int CrossToneToDcs = 1;
    public const int CrossDcsToTone = 2;
    public const int CrossToneToTone = 3;

    /// <summary>Constant low nibble of <see cref="RecCross"/> on every record seen.</summary>
    public const byte CrossLowNibble = 0x0C;

    // ---- erased slots -------------------------------------------------------

    /// <summary>
    /// What an unused memory looks like, and it is completely uniform: all 924 empty slots of
    /// a real image are byte-identical. The record is `0xFF` throughout, the name is zeros, and
    /// the flags are `FF 00 <group> FF` — the group survives, which is why clearing a slot
    /// leaves byte 2 alone.
    ///
    /// Worth having exactly right. The AnyTone's worst format bug was a channel written into a
    /// slot that had never held one, inheriting `0xFF` in every unmodelled field — including
    /// whatever drives auto-scan, so selecting a generated channel started scanning.
    /// </summary>
    public const byte ErasedRecordByte = 0xFF;
    public const byte ErasedNameByte = 0x00;

    /// <summary>
    /// Band index, stored beside the group and doubling as the in-use marker. Derived from the
    /// receive frequency and verified against all 76 occupied memories of a real image.
    /// </summary>
    public static byte BandFor(ulong rxHz) => rxHz switch
    {
        < 30_000_000 => 4,
        < 200_000_000 => 0,
        < 300_000_000 => 1,
        _ => 2,
    };

    /// <summary>
    /// Tuning step for a record plugmatic creates. **A default, not a rule** — the field is a
    /// per-memory user preference and the operator's own image agrees with this choice only 25
    /// times in 76, which is exactly what a preference looks like. What matters is that the
    /// chosen step divides the frequency exactly, so the dial lands back on the channel; the
    /// smallest such step is the conservative answer. A record decoded from the radio keeps
    /// whatever the operator chose. [format §4.7]
    /// </summary>
    public static byte TuningStepFor(ulong rxHz)
    {
        // Only the unambiguous steps are candidates; 8.33 kHz is a third of 25 and does not
        // divide anything exactly in integer hertz.
        foreach (var (hz, index) in new (ulong, byte)[] { (5000, 0), (6250, 1), (12500, 5), (25000, 8) })
            if (rxHz % hz == 0) return index;
        return 0;
    }
}
