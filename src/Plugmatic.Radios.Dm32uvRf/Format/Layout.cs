namespace Plugmatic.Radios.Dm32uvRf.Format;

/// <summary>One contiguous run of the image, as [Start, End). [dm32uv-rf-format.md §1]</summary>
public readonly record struct Region(string Name, int Start, int End)
{
    public int Length => End - Start;
    public bool Contains(int address) => address >= Start && address < End;
}

/// <summary>
/// The open-firmware codeplug layout RadioFoundry stores on a DM-32UV, per
/// docs/formats/dm32uv-rf-format.md. Every address here is an **image address**: the offset
/// in plugmatic's image file, which is the address RadioFoundry's own tools use for the same
/// byte. The radio keeps the image 7 MB into its data flash, and only the protocol layer adds
/// that offset. [format §1, protocol §5]
/// </summary>
public static class Layout
{
    /// <summary>Flat image: file offset = image address, unread bytes 0xFF. [format §1]</summary>
    public const int ImageSize = 0x120000;
    public const int SectorSize = 0x1000;

    /// <summary>RadioFoundry's keyed settings area. Read for the backup, never written. [format §8]</summary>
    public static readonly Region SettingsArea = new("settings area", 0x0E000, 0x0F000);

    /// <summary>What a read transfers. [format §1]</summary>
    public static readonly IReadOnlyList<Region> ReadRegions =
    [
        new("eeprom image 1", 0x00080, 0x06060),
        new("eeprom image 2", 0x07500, 0x0B000),
        SettingsArea,
        new("custom data", 0x20000, 0x211A0),
        new("flash codeplug", 0x9B000, 0xAEE60),
    ];

    /// <summary>What a write may touch: the read regions less the settings area. [format §1, §8]</summary>
    public static readonly IReadOnlyList<Region> WriteRegions =
        [.. ReadRegions.Where(r => r != SettingsArea)];

    /// <summary>
    /// The live VFO A record. The radio answers reads of it with the VFO as it stands, not
    /// with the stored bytes, so it never compares equal to what was written. [format §7]
    /// </summary>
    public static readonly Region VfoA = new("VFO A", 0x7590, 0x7590 + ChannelSize);

    // ---- general settings [format §2]
    public const int Callsign = 0x00E0;
    public const int CallsignLength = 8;
    public const int RadioId = 0x00E8;

    // ---- channels [format §3]
    public const int MaxChannels = 1024;
    public const int ChannelSize = 56;
    public const int ChannelsPerBank = 128;
    public const int BankBitmapSize = 16;
    public const int BankCount = MaxChannels / ChannelsPerBank;
    private const int Bank0 = 0x3780;
    private const int Bank1 = 0x9B1B0;
    private const int BankStride = BankBitmapSize + ChannelsPerBank * ChannelSize;   // 0x1C10

    /// <summary>Address of a bank's 16-byte in-use bitmap; its records follow directly.</summary>
    public static int BankBitmap(int bank) => bank == 0 ? Bank0 : Bank1 + (bank - 1) * BankStride;

    /// <summary>Address of a channel record by zero-based slot (slot = channel number - 1).</summary>
    public static int Channel(int slot) =>
        BankBitmap(slot / ChannelsPerBank) + BankBitmapSize + slot % ChannelsPerBank * ChannelSize;

    // ---- zones [format §4]
    public const int MaxZones = 68;
    public const int MaxChannelsPerZone = 80;
    public const int ZoneBitmap = 0x8010;
    public const int ZoneBitmapSize = 0x20;
    public const int ZoneData = 0x8030;
    public const int ZoneSize = 0xB0;
    /// <summary>The older 16-channel zone record some images still carry. Read, never written.</summary>
    public const int LegacyZoneSize = 0x30;
    public const int LegacyChannelsPerZone = 16;
    /// <summary>Byte whose value tells the two zone layouts apart. [format §4]</summary>
    public const int ZoneLayoutProbe = 0x806F;
    public const int ZoneDataEnd = ZoneData + MaxZones * ZoneSize;                   // 0xAEF0

    // ---- contacts [format §5]
    public const int MaxContacts = 1024;
    public const int Contacts = 0xA7620;
    public const int ContactSize = 24;

    // ---- RX group lists [format §6]
    public const int MaxGroupLists = 76;
    public const int MaxContactsPerGroupList = 32;
    public const int GroupListCounts = 0xAD620;
    public const int GroupLists = 0xAD6A0;
    public const int GroupListSize = 80;

    public const int NameLength = 16;
}
