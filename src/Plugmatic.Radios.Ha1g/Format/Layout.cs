namespace Plugmatic.Radios.Ha1g.Format;

/// <summary>
/// One numbered section of the radio's codeplug, and where it lands in the packed image.
/// [ha1g-protocol.md §4.3]
/// </summary>
/// <param name="Command">The `cmd` byte that reads this section.</param>
/// <param name="Name">Human-readable name, used in errors and the transfer log.</param>
/// <param name="Length">Total bytes, summed over the section's blocks.</param>
/// <param name="Modelled">
/// False when plugmatic carries the section forward verbatim rather than representing it.
/// </param>
/// <param name="WriteLength">
/// Bytes the vendor tool sends when writing this section, or 0 when it never writes it.
/// Usually equal to <paramref name="Length"/>; two sections are written *longer* than they
/// read, with the surplus zero-filled. [ha1g-protocol.md §5.2]
/// </param>
public readonly record struct Section(
    byte Command, string Name, int Length, bool Modelled, int WriteLength = 0)
{
    public bool IsWritable => WriteLength > 0;
}

/// <summary>
/// The HA1G codeplug layout, per docs/formats/ha1g-format.md.
///
/// Unlike the other radios here, this codeplug is **not a flat address space**. It is ten
/// numbered sections, each read as a run of 1 KiB blocks, and plugmatic's image is those
/// sections concatenated in command order with no header and no metadata. Deliberately not
/// CHIRP's `.img` container, which orders them differently and appends a base64 trailer.
/// [format §1]
/// </summary>
public static class Layout
{
    /// <summary>Block payload size for a section read — fixed in the capture. [protocol §4.2]</summary>
    public const int BlockSize = 1024;

    /// <summary>
    /// Sections in read order, which is also packed-image order. Lengths are what this
    /// firmware reported; <see cref="Protocol.Ha1gProtocol"/> checks the radio against them
    /// rather than assuming, so a different firmware fails loudly instead of producing a
    /// differently-shaped image. [protocol §4.3]
    /// </summary>
    public static readonly IReadOnlyList<Section> Sections =
    [
        new(0x02, "rcdb",       14,    Modelled: false),
        new(0x03, "identity",   68,    Modelled: false),
        new(0x04, "version",    10,    Modelled: false),
        new(0x06, "settings",   100,   Modelled: false, WriteLength: 100),
        new(0x07, "zones",      2338,  Modelled: true,  WriteLength: 3202),
        new(0x08, "channels",   43136, Modelled: true,  WriteLength: 43136),
        new(0x0B, "scanlists",  3618,  Modelled: false),
        new(0x0C, "unknown0C",  68,    Modelled: false, WriteLength: 68),
        new(0x0D, "emergency",  258,   Modelled: false, WriteLength: 0),
        new(0x0F, "systems",    770,   Modelled: false, WriteLength: 842),
    ];

    /// <summary>
    /// Read before writing anything, exactly as the vendor tool does. Whether the radio
    /// requires it is unknown; reproducing the captured sequence costs one frame.
    /// [ha1g-protocol.md §5.1]
    /// </summary>
    public const byte VersionCommand = 0x04;

    public static readonly int ImageSize = Sections.Sum(s => s.Length);

    private static readonly int[] SectionOffsets = BuildOffsets();

    private static int[] BuildOffsets()
    {
        var offs = new int[Sections.Count];
        for (int i = 0, at = 0; i < Sections.Count; i++) { offs[i] = at; at += Sections[i].Length; }
        return offs;
    }

    /// <summary>Packed-image offset of a section, by its command byte.</summary>
    public static int OffsetOf(byte command)
    {
        for (int i = 0; i < Sections.Count; i++)
            if (Sections[i].Command == command) return SectionOffsets[i];
        throw new ArgumentOutOfRangeException(nameof(command), $"No section 0x{command:X2}.");
    }

    public static Section SectionOf(byte command)
    {
        foreach (var s in Sections) if (s.Command == command) return s;
        throw new ArgumentOutOfRangeException(nameof(command), $"No section 0x{command:X2}.");
    }

    // ---------------------------------------------------------------- channels [format §3]

    public const byte ChannelsCommand = 0x08;

    /// <summary>Record slots in the channel section — 3 VFOs plus 1024 memories.</summary>
    public const int ChannelSlots = 1027;
    public const int ChannelRecordSize = 40;

    /// <summary>
    /// Records 0-2 are VFO A/B/C, not memories. Memory <c>n</c> (as the radio's display
    /// numbers it, from 1) is record <c>n + 2</c>. [format §3.2]
    /// </summary>
    public const int FirstMemoryRecord = 3;

    /// <summary>count:u16 then one u16 record index per allocated channel. [format §3.1]</summary>
    public const int ChannelIndexTable = 0x0002;
    public static readonly int ChannelRecords = ChannelIndexTable + 2 * ChannelSlots;   // 0x0808

    public static int ChannelOffset(int record) =>
        OffsetOf(ChannelsCommand) + ChannelRecords + record * ChannelRecordSize;

    public static int ChannelIndexOffset(int nth) =>
        OffsetOf(ChannelsCommand) + ChannelIndexTable + nth * 2;

    // ---------------------------------------------------------------- record fields [format §3.3]

    public const int ChName = 0x00, ChNameLength = 14;
    public const int ChFlags = 0x0F;
    public const int ChRxFrequency = 0x10;
    public const int ChTxFrequency = 0x14;
    public const int ChRxTone = 0x18;
    public const int ChTxTone = 0x1B;

    /// <summary>Wide (25 kHz) when set, narrow (12.5 kHz) when clear. [format §3.4]</summary>
    public const byte FlagWide = 0x02;
    /// <summary>High power when set, low when clear. [format §3.4]</summary>
    public const byte FlagHighPower = 0x08;

    // ---------------------------------------------------------------- zones [format §4]

    public const byte ZonesCommand = 0x07;
    public const int ZoneSlots = 16;
    public const int ZoneRecordSize = 144;
    public const int ZoneIndexTable = 0x0002;
    public static readonly int ZoneRecords = ZoneIndexTable + 2 * ZoneSlots;            // 0x0022
    public const int MaxZoneMembers = 64;

    public const int ZnName = 0x00, ZnNameLength = 14;
    public const int ZnCount = 0x0E;
    public const int ZnMembers = 0x10;

    public static int ZoneOffset(int record) =>
        OffsetOf(ZonesCommand) + ZoneRecords + record * ZoneRecordSize;

    public static int ZoneIndexOffset(int nth) =>
        OffsetOf(ZonesCommand) + ZoneIndexTable + nth * 2;

    /// <summary>Marks an unused entry in either index table. [format §3.1]</summary>
    public const ushort NoIndex = 0xFFFF;
}
