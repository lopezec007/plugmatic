namespace Plugmatic.Radios.Uv5r.Format;

/// <summary>One contiguous run of radio memory. [uv5r-protocol.md §4]</summary>
public readonly record struct Region(string Name, ushort Address, int Length)
{
    public int End => Address + Length;      // exclusive
}

/// <summary>
/// The UV-5RA memory map and the packed-image mapping, per docs/formats/uv5r-protocol.md §4.
/// Two regions, packed back to back with no header — the same convention as the other radios
/// here, and deliberately not CHIRP's `.img` container (§4.1).
/// </summary>
public static class Layout
{
    /// <summary>Read payload size — fixed at 0x40 in the capture. [protocol §3]</summary>
    public const int ReadChunk = 0x40;
    /// <summary>Write payload size — fixed at 0x10 in the capture. [protocol §3]</summary>
    public const int WriteChunk = 0x10;

    public static readonly IReadOnlyList<Region> Regions =
    [
        new Region("main", 0x0000, 0x1800),
        new Region("settingsTail", 0x1EC0, 0x0140),
    ];

    /// <summary>
    /// 16-byte holes CHIRP reads but never writes. Plugmatic writes around them too rather
    /// than guess what they hold. [protocol §4]
    /// </summary>
    public static readonly IReadOnlyList<Region> UnwrittenHoles =
    [
        new Region("hole0", 0x0CF0, 0x10),
        new Region("hole1", 0x0DF0, 0x10),
    ];

    public static readonly int ImageSize = Regions.Sum(r => r.Length);

    /// <summary>128 memories, 16-byte records at 0x0000 with names in parallel at 0x1000. [format §2]</summary>
    public const int MaxChannels = 128;
    public const int ChannelRecordSize = 0x10;
    public const ushort ChannelTable = 0x0000;
    public const ushort NameTable = 0x1000;

    public static int ChannelOffset(int index) => OffsetOf((ushort)(ChannelTable + index * ChannelRecordSize));
    public static int NameOffset(int index) => OffsetOf((ushort)(NameTable + index * ChannelRecordSize));

    /// <summary>Radio address for a packed-image offset — the inverse of <see cref="OffsetOf"/>.</summary>
    public static ushort AddressOf(int offset)
    {
        for (int i = 0, at = 0; i < Regions.Count; i++)
        {
            if (offset < at + Regions[i].Length) return (ushort)(Regions[i].Address + (offset - at));
            at += Regions[i].Length;
        }
        throw new ArgumentOutOfRangeException(nameof(offset));
    }

    private static readonly int[] OffsetOfRegion = BuildOffsets();

    private static int[] BuildOffsets()
    {
        var offs = new int[Regions.Count];
        for (int i = 0, at = 0; i < Regions.Count; i++) { offs[i] = at; at += Regions[i].Length; }
        return offs;
    }

    /// <summary>Packed-image offset of a radio address, or -1 when it is outside the map.</summary>
    public static int OffsetOf(ushort address)
    {
        for (int i = 0; i < Regions.Count; i++)
            if (address >= Regions[i].Address && address < Regions[i].End)
                return OffsetOfRegion[i] + (address - Regions[i].Address);
        return -1;
    }

    /// <summary>True when a write of `length` bytes at `address` is inside the map and not in a hole.</summary>
    public static bool IsWritable(ushort address, int length)
    {
        if (OffsetOf(address) < 0) return false;
        if (OffsetOf((ushort)(address + length - 1)) < 0) return false;
        foreach (var hole in UnwrittenHoles)
            if (address < hole.End && hole.Address < address + length) return false;
        return true;
    }
}
