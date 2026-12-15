using System.Buffers.Binary;
using Plugmatic.Core.Model;

namespace Plugmatic.Radios.Dm32uvRf.Format;

/// <summary>
/// Codec for the codeplug RadioFoundry keeps on a DM-32UV: the open-firmware layout, which has
/// nothing in common with the stock firmware's. Pure functions over byte images; every offset
/// cites docs/formats/dm32uv-rf-format.md ("[format §N]"). No I/O.
/// </summary>
public sealed class Dm32uvRfCodec : IRadioCodec
{
    public static readonly Dm32uvRfCodec Instance = new();

    public int ImageSize => Layout.ImageSize;

    /// <summary>
    /// Read off this radio's screen on 2026-12-15, from eleven channels this codec encoded and
    /// `dev writeback` wrote into zone `PM TEST` (run `20261215_155436`). Each record below is
    /// the 56 bytes that went to the radio and came back from it, and each anchor decodes it
    /// through <see cref="Decode"/>, so what is pinned is the codec's reading of bytes the
    /// radio has shown a person. [format §10]
    ///
    /// The second group is from the bring-up fixture, `profiles/new-radio-tests.yaml`, written
    /// whole by `dev writeplug` the same day (run `20261215_165907`). Every channel in it is
    /// named for what the screen should show, and the operator's report was that all of them
    /// did. That is one statement about 28 channels, not 28 transcriptions, and is recorded
    /// as such. [format §10]
    /// </summary>
    public IReadOnlyList<HardwareAnchor> Anchors =>
    [
        new("CTCSS", "0x0885", "88.5", () => ToneCodec.Decode(0x0885).ToString(),
            "'PM C885 WIDE' transmit tone, zone PM TEST, this unit, 2026-12-15"),
        new("CTCSS", "0x1000", "100.0", () => ToneCodec.Decode(0x1000).ToString(),
            "'PM C885 WIDE' receive tone, zone PM TEST, this unit, 2026-12-15"),

        // Which word is transmit. The channel was written with different tones each way, the
        // only arrangement in which a swapped pair does not round-trip unnoticed.
        new("tone transmit field", "words at 0x22 and 0x20", "88.5/100.0 as TX/RX, wide",
            () =>
            {
                var ch = (AnalogChannel)Shown(AnchorRecords.Ctcss885Wide);
                return $"{ch.TxTone}/{ch.RxTone} as TX/RX, {(ch.WideBandwidth ? "wide" : "narrow")}";
            },
            "'PM C885 WIDE' showed 88.5 for transmit, 100.0 for receive and 25 kHz, this unit, 2026-12-15"),

        new("DCS", "0x8023", "D023N",
            () => ((AnalogChannel)Shown(AnchorRecords.Dcs023Normal)).TxTone.ToString(),
            "'PM D023N' transmit code, no receive code, zone PM TEST, this unit, 2026-12-15"),
        // Polarity: differs from the record above in bit 14 of the tone word and nothing else
        // but its name and frequency.
        new("DCS", "0xC023", "D023I",
            () => ((AnalogChannel)Shown(AnchorRecords.Dcs023Inverted)).TxTone.ToString(),
            "'PM D023I' transmit code, no receive code, zone PM TEST, this unit, 2026-12-15"),

        // The five bytes this codec writes, one channel each, against the level the radio
        // named for it. The scale is the firmware's arithmetic on a level count, which is why
        // it is read rather than trusted. [format §3.2]
        new("power byte", "1, 3, 6, 8, 10", "500 mW, 1 W, 2.5 W, 5 W, 8 W",
            () => string.Join(", ", new byte[] { 1, 3, 6, 8, 10 }.Select(b =>
                PowerCodec.MenuName(Instance.Capabilities.PowerSteps.Single(s => s.Level == PowerCodec.Decode(b)).Watts))),
            "'PM P1', 'PM P3', 'PM P6', 'PM P8', 'PM P10' on 446 MHz, zone PM TEST, this unit, 2026-12-15"),
        // The step list as the radio's own power menu gives it on UHF. On VHF the last entry
        // reads 9 W. The menu's sixth entry, "Radio's", is taken to be byte 0, unread. [format §3.2]
        new("power steps", "channel power menu, UHF", "500 mW, 1 W, 2.5 W, 5 W, 8 W",
            () => string.Join(", ", Instance.Capabilities.PowerSteps.Select(s => PowerCodec.MenuName(s.Watts))),
            "power menu on a 446 MHz channel; the same on VHF but for 9 W at the top, this unit, 2026-12-15"),

        // From the fixture. Both ends of the CTCSS range and a tone of four distinct digits;
        // a DCS code with a 7 in the top digit, in both polarities, and one from mid-table.
        new("CTCSS", "0x0670", "67.0", () => ToneCodec.Decode(0x0670).ToString(),
            "'CTC 67.0 T', zone Test CTCSS, read as labelled, this unit, 2026-12-15"),
        new("CTCSS", "0x2541", "254.1", () => ToneCodec.Decode(0x2541).ToString(),
            "'CTC 254.1 T', zone Test CTCSS, read as labelled, this unit, 2026-12-15"),
        new("CTCSS", "0x1273", "127.3", () => ToneCodec.Decode(0x1273).ToString(),
            "'CTC 127.3 T', zone Test CTCSS, read as labelled, this unit, 2026-12-15"),
        new("DCS", "0x8754", "D754N", () => ToneCodec.Decode(0x8754).ToString(),
            "'DCS 754N T', zone Test DCS, read as labelled, this unit, 2026-12-15"),
        new("DCS", "0xC754", "D754I", () => ToneCodec.Decode(0xC754).ToString(),
            "'DCS 754I T', zone Test DCS, read as labelled, this unit, 2026-12-15"),
        new("DCS", "0x8263", "D263N", () => ToneCodec.Decode(0x8263).ToString(),
            "'DCS 263N T', zone Test DCS, read as labelled, this unit, 2026-12-15"),

        new("receive-only", "0x33 bit 2", "does not key",
            () => Shown(AnchorRecords.RxOnly).TxPermit == TxPermit.Inhibited ? "does not key" : "keys",
            "PTT on 'PM RXONLY' did not transmit, this unit, 2026-12-15"),

        new("DMR channel", "0x2C and 0x31 bit 6", "cc7 TS2",
            () =>
            {
                var ch = (DigitalChannel)Shown(AnchorRecords.DmrSlot2Cc7);
                return $"cc{ch.ColorCode} {ch.TimeSlot}";
            },
            "'PM DMR TS2 CC7' showed timeslot 2, color code 7, contact 'Colorado' and list " +
            "'RX All', this unit, 2026-12-15"),
    ];

    /// <summary>One channel record as <see cref="Decode"/> reads it, in an otherwise erased image.</summary>
    private static Channel Shown(ReadOnlySpan<byte> record)
    {
        var img = new byte[Layout.ImageSize];
        img.AsSpan().Fill(0xFF);
        record.CopyTo(img.AsSpan(Layout.Channel(0), Layout.ChannelSize));
        return Instance.Decode(img).Channels.Single();
    }

    public RadioCapabilities Capabilities { get; } = new(
        Model: "dm32uv-rf",
        MaxChannels: Layout.MaxChannels,
        MaxZones: Layout.MaxZones,
        MaxChannelsPerZone: Layout.MaxChannelsPerZone,
        MaxContacts: Layout.MaxContacts,
        MaxGroupLists: Layout.MaxGroupLists,
        MaxContactsPerGroupList: Layout.MaxContactsPerGroupList,
        // The layout has no scan lists: RadioFoundry scans a zone. [format §0]
        MaxScanLists: 0,
        MaxChannelsPerScanList: 0,
        MaxNameLength: Layout.NameLength,
        TxBands:
        [
            new BandRange(Frequency.FromMHz(136), Frequency.FromMHz(174)),
            new BandRange(Frequency.FromMHz(400), Frequency.FromMHz(480)),
        ])
    {
        MaxListNameLength = Layout.NameLength,
        // A scan is of the current zone, all of it, less the channels whose record says to
        // skip them. [format §3.4]
        ScansWholeZone = true,
        // The five levels the radio's own power menu lists, read off this unit on 2026-12-15
        // and anchored above. The top one reads 8 W on UHF and 9 W on VHF; the UHF figure is
        // declared, because the only rules these wattages are checked against are GMRS ones.
        // Used only to choose between the radio's own steps. [format §3.2]
        PowerSteps =
        [
            new(PowerLevel.ExtraLow, 0.5m), new(PowerLevel.Low, 1m), new(PowerLevel.Medium, 2.5m),
            new(PowerLevel.High, 5m), new(PowerLevel.Turbo, 8m),
        ],
    };

    // ---------------------------------------------------------------- Decode

    public Codeplug Decode(ReadOnlyMemory<byte> imageBytes)
    {
        var img = CheckedImage(imageBytes);
        var ir = new Codeplug();

        // Every sector a read transfers, kept so an encode with no base image still carries
        // the bytes this codec does not model. [format §1]
        foreach (var region in Layout.ReadRegions)
            for (int sector = region.Start / Layout.SectorSize; sector * Layout.SectorSize < region.End; sector++)
                ir.RawBlocks[(uint)(sector * Layout.SectorSize)] =
                    img.AsSpan(sector * Layout.SectorSize, Layout.SectorSize).ToArray();

        ir.Settings.Callsign = NameField.Read(img.AsSpan(Layout.Callsign, Layout.CallsignLength));
        if (DmrIdField.TryRead(img.AsSpan(Layout.RadioId, 4), out uint radioId)) ir.Settings.RadioId = radioId;

        var contactBySlot = DecodeContacts(img, ir);
        var listBySlot = DecodeGroupLists(img, ir, contactBySlot);
        var channelBySlot = DecodeChannels(img, ir, contactBySlot, listBySlot);
        DecodeZones(img, ir, channelBySlot);
        return ir;
    }

    private static byte[] CheckedImage(ReadOnlyMemory<byte> image)
    {
        if (image.Length != Layout.ImageSize)
            throw new Dm32uvRfFormatException(
                $"Not a dm32uv-rf image: {image.Length:N0} bytes, expected {Layout.ImageSize:N0}. " +
                "An image read from this radio on Baofeng's firmware belongs to --radio dm32uv.");
        return image.ToArray();
    }

    /// <summary>A contact slot is empty when its name or its call type is erased. [format §5]</summary>
    private static bool ContactInUse(ReadOnlySpan<byte> rec) =>
        rec[0x00] != 0xFF && rec[0x14] != 0xFF && DmrIdField.TryRead(rec.Slice(0x10, 4), out _);

    private static Dictionary<int, Contact> DecodeContacts(byte[] img, Codeplug ir)
    {
        var bySlot = new Dictionary<int, Contact>();
        for (int slot = 0; slot < Layout.MaxContacts; slot++)
        {
            var rec = img.AsSpan(Layout.Contacts + slot * Layout.ContactSize, Layout.ContactSize);
            if (!ContactInUse(rec)) continue;
            DmrIdField.TryRead(rec.Slice(0x10, 4), out uint id);
            var contact = new Contact
            {
                Name = NameField.Read(rec[..Layout.NameLength]),
                DmrId = id,
                Type = CallTypeFromWire(rec[0x14]),
                RawRecord = rec.ToArray(),
            };
            ir.Contacts.Add(contact);
            bySlot[slot] = contact;
        }
        return bySlot;
    }

    private static CallType CallTypeFromWire(byte raw) => raw switch
    {
        1 => CallType.Private,
        2 => CallType.All,
        _ => CallType.Group,
    };

    private static byte CallTypeWire(CallType type) => type switch
    {
        CallType.Private => 1,
        CallType.All => 2,
        _ => 0,
    };

    /// <summary>
    /// A list is in use when its count byte is neither 0 nor erased; the byte holds the
    /// member count plus one. [format §6]
    /// </summary>
    private static Dictionary<int, RxGroupList> DecodeGroupLists(
        byte[] img, Codeplug ir, Dictionary<int, Contact> contactBySlot)
    {
        var bySlot = new Dictionary<int, RxGroupList>();
        for (int slot = 0; slot < Layout.MaxGroupLists; slot++)
        {
            byte count = img[Layout.GroupListCounts + slot];
            if (count is 0 or 0xFF) continue;
            var rec = img.AsSpan(Layout.GroupLists + slot * Layout.GroupListSize, Layout.GroupListSize);
            var list = new RxGroupList { Name = NameField.Read(rec[..Layout.NameLength]), RawRecord = rec.ToArray() };
            int members = Math.Min(count - 1, Layout.MaxContactsPerGroupList);
            for (int n = 0; n < members; n++)
            {
                int index = BinaryPrimitives.ReadUInt16LittleEndian(rec[(Layout.NameLength + n * 2)..]);
                if (index == 0 || index > Layout.MaxContacts) break;        // the radio stops here too
                if (contactBySlot.TryGetValue(index - 1, out var contact)) list.ContactNames.Add(contact.Name);
            }
            ir.RxGroupLists.Add(list);
            bySlot[slot] = list;
        }
        return bySlot;
    }

    private static bool ChannelBit(byte[] img, int slot) =>
        (img[Layout.BankBitmap(slot / Layout.ChannelsPerBank) + slot % Layout.ChannelsPerBank / 8]
         & 1 << slot % Layout.ChannelsPerBank % 8) != 0;

    private static Dictionary<int, Channel> DecodeChannels(
        byte[] img, Codeplug ir, Dictionary<int, Contact> contactBySlot, Dictionary<int, RxGroupList> listBySlot)
    {
        var bySlot = new Dictionary<int, Channel>();
        for (int slot = 0; slot < Layout.MaxChannels; slot++)
        {
            if (!ChannelBit(img, slot)) continue;
            var rec = img.AsSpan(Layout.Channel(slot), Layout.ChannelSize);
            // An erased bank marks every slot in use; the radio drops a marked record whose
            // frequencies are not valid, and so does this. [format §3]
            if (!FrequencyField.TryRead(rec.Slice(0x10, 4), out var rx)
                || !FrequencyField.TryRead(rec.Slice(0x14, 4), out var tx)) continue;

            Channel ch;
            if (rec[0x18] == 1)
            {
                int contact = BinaryPrimitives.ReadUInt16LittleEndian(rec[0x2E..]);
                ch = new DigitalChannel
                {
                    ColorCode = rec[0x2C] & 0x0F,
                    TimeSlot = (rec[0x31] & 0x40) != 0 ? TimeSlot.TS2 : TimeSlot.TS1,
                    TxContactName = contact > 0 && contactBySlot.TryGetValue(contact - 1, out var c) ? c.Name : null,
                    RxGroupListName = rec[0x2B] > 0 && listBySlot.TryGetValue(rec[0x2B] - 1, out var l) ? l.Name : null,
                };
            }
            else
            {
                ch = new AnalogChannel
                {
                    WideBandwidth = (rec[0x33] & 0x02) != 0,
                    RxTone = ToneCodec.Decode(BinaryPrimitives.ReadUInt16LittleEndian(rec[0x20..])),
                    TxTone = ToneCodec.Decode(BinaryPrimitives.ReadUInt16LittleEndian(rec[0x22..])),
                };
            }
            ch.Name = NameField.Read(rec[..Layout.NameLength]);
            ch.RxFrequency = rx;
            ch.TxFrequency = tx;
            ch.TxPermit = (rec[0x33] & 0x04) != 0 ? TxPermit.Inhibited : TxPermit.Allowed;
            ch.Power = PowerCodec.Decode(rec[0x19]);
            ch.MemoryIndex = slot;
            ch.RawRecord = rec.ToArray();
            ir.Channels.Add(ch);
            bySlot[slot] = ch;
        }
        return bySlot;
    }

    /// <summary>
    /// True for the 80-channel zone record. In the older 16-channel layout this byte is the
    /// last character of the second zone's name; in the current one it is the high byte of a
    /// channel number, which cannot pass 4. [format §4]
    /// </summary>
    private static bool ZonesAreCurrentLayout(byte[] img) => img[Layout.ZoneLayoutProbe] <= 4;

    private static void DecodeZones(byte[] img, Codeplug ir, Dictionary<int, Channel> channelBySlot)
    {
        bool current = ZonesAreCurrentLayout(img);
        int size = current ? Layout.ZoneSize : Layout.LegacyZoneSize;
        int perZone = current ? Layout.MaxChannelsPerZone : Layout.LegacyChannelsPerZone;
        for (int slot = 0; slot < Layout.MaxZones; slot++)
        {
            if ((img[Layout.ZoneBitmap + slot / 8] & 1 << slot % 8) == 0) continue;
            var rec = img.AsSpan(Layout.ZoneData + slot * size, size);
            if (rec[0] == 0xFF) continue;                                    // erased slot, not a zone
            var zone = new Zone { Name = NameField.Read(rec[..Layout.NameLength]), RawRecord = rec.ToArray() };
            for (int n = 0; n < perZone; n++)
            {
                int number = BinaryPrimitives.ReadUInt16LittleEndian(rec[(Layout.NameLength + n * 2)..]);
                if (number is 0 or 0xFFFF) break;
                // A reference to an empty channel is skipped, as the radio skips it.
                if (channelBySlot.TryGetValue(number - 1, out var ch)) zone.ChannelNames.Add(ch.Name);
            }
            ir.Zones.Add(zone);
        }
    }

    // ---------------------------------------------------------------- Encode

    public byte[] Encode(Codeplug ir, ReadOnlyMemory<byte>? baseImage = null)
    {
        GuardLimits(ir);

        byte[] img;
        if (baseImage is { } b)
        {
            img = CheckedImage(b);
        }
        else
        {
            img = new byte[Layout.ImageSize];
            img.AsSpan().Fill(0xFF);
            foreach (var (address, block) in ir.RawBlocks)
                if (block.Length == Layout.SectorSize && address + Layout.SectorSize <= Layout.ImageSize)
                    block.CopyTo(img.AsSpan((int)address));
        }

        EncodeSettings(img, ir);
        var contactSlotByName = EncodeContacts(img, ir);
        var listSlotByName = EncodeGroupLists(img, ir, contactSlotByName);
        var channelSlotByName = EncodeChannels(img, ir, contactSlotByName, listSlotByName);
        EncodeZones(img, ir, channelSlotByName);
        return img;
    }

    private static void GuardLimits(Codeplug ir)
    {
        static void Limit(string what, int have, int max)
        {
            if (have > max) throw new Dm32uvRfFormatException($"{have} {what} > {max}.");
        }
        Limit("channels", ir.Channels.Count, Layout.MaxChannels);
        Limit("contacts", ir.Contacts.Count, Layout.MaxContacts);
        Limit("zones", ir.Zones.Count, Layout.MaxZones);
        Limit("group lists", ir.RxGroupLists.Count, Layout.MaxGroupLists);
        foreach (var zone in ir.Zones)
            Limit($"channels in zone '{zone.Name}'", zone.ChannelNames.Count, Layout.MaxChannelsPerZone);
        foreach (var list in ir.RxGroupLists)
            Limit($"contacts in group list '{list.Name}'", list.ContactNames.Count, Layout.MaxContactsPerGroupList);
    }

    private static void EncodeSettings(byte[] img, Codeplug ir)
    {
        // No ID in the IR: leave the radio's own alone. A zero ID stops DMR transmit. [format §2]
        if (ir.Settings.RadioId != 0) DmrIdField.Write(img.AsSpan(Layout.RadioId, 4), ir.Settings.RadioId);
        if (ir.Settings.Callsign.Length > 0)
        {
            // The radio name is eight characters; a longer callsign keeps its first eight.
            string name = ir.Settings.Callsign.Length > Layout.CallsignLength
                ? ir.Settings.Callsign[..Layout.CallsignLength] : ir.Settings.Callsign;
            NameField.WriteIfChanged(img.AsSpan(Layout.Callsign, Layout.CallsignLength), name);
        }
    }

    /// <summary>
    /// Start a record from the bytes it was decoded from, so fields this codec does not model
    /// survive, or from this layout's defaults when it is new. Never from whatever the slot
    /// held: an erased slot is 0xFF throughout, and a new record must not inherit that.
    /// </summary>
    private static Span<byte> Prepare(Span<byte> slot, byte[]? raw, ReadOnlySpan<byte> fresh)
    {
        if (raw is not null && raw.Length == slot.Length) raw.CopyTo(slot);
        else fresh.CopyTo(slot);
        return slot;
    }

    private static readonly byte[] FreshContact = BuildFreshContact();

    private static byte[] BuildFreshContact()
    {
        var rec = new byte[Layout.ContactSize];
        rec.AsSpan(0, Layout.NameLength).Fill(0xFF);
        rec[0x17] = 0x01;                       // no timeslot override, as the radio's own tools write it [format §5]
        return rec;
    }

    /// <summary>
    /// Contacts are packed into slots 1..N in IR order and every other slot is erased. The
    /// IR refers to a contact by name, so packing loses nothing: the channels and group lists
    /// that point at one are rewritten with its new slot. [format §5]
    /// </summary>
    private static Dictionary<string, int> EncodeContacts(byte[] img, Codeplug ir)
    {
        var slotByName = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int slot = 0; slot < Layout.MaxContacts; slot++)
        {
            var rec = img.AsSpan(Layout.Contacts + slot * Layout.ContactSize, Layout.ContactSize);
            if (slot >= ir.Contacts.Count)
            {
                if (ContactInUse(rec)) rec.Fill(0xFF);
                continue;
            }
            var contact = ir.Contacts[slot];
            Prepare(rec, contact.RawRecord, FreshContact);
            NameField.WriteIfChanged(rec[..Layout.NameLength], contact.Name);
            DmrIdField.Write(rec.Slice(0x10, 4), contact.DmrId);
            if (CallTypeFromWire(rec[0x14]) != contact.Type || rec[0x14] == 0xFF)
                rec[0x14] = CallTypeWire(contact.Type);
            slotByName.TryAdd(contact.Name, slot);
        }
        return slotByName;
    }

    private static Dictionary<string, int> EncodeGroupLists(
        byte[] img, Codeplug ir, Dictionary<string, int> contactSlotByName)
    {
        var slotByName = new Dictionary<string, int>(StringComparer.Ordinal);
        Span<byte> fresh = stackalloc byte[Layout.GroupListSize];
        for (int slot = 0; slot < Layout.MaxGroupLists; slot++)
        {
            if (slot >= ir.RxGroupLists.Count)
            {
                img[Layout.GroupListCounts + slot] = 0;                      // unused [format §6]
                continue;
            }
            var list = ir.RxGroupLists[slot];
            var rec = Prepare(img.AsSpan(Layout.GroupLists + slot * Layout.GroupListSize, Layout.GroupListSize),
                              list.RawRecord, fresh);
            NameField.WriteIfChanged(rec[..Layout.NameLength], list.Name);
            int count = 0;
            foreach (var name in list.ContactNames)
            {
                // A member is a contact slot, so a name with no contact behind it has nowhere to go.
                if (!contactSlotByName.TryGetValue(name, out int contactSlot))
                    throw new Dm32uvRfFormatException(
                        $"Group list '{list.Name}' lists '{name}', which is not a contact. On this radio a " +
                        "group list holds contacts, so every member needs one.");
                BinaryPrimitives.WriteUInt16LittleEndian(rec[(Layout.NameLength + count++ * 2)..], (ushort)(contactSlot + 1));
            }
            for (int n = count; n < Layout.MaxContactsPerGroupList; n++)
                BinaryPrimitives.WriteUInt16LittleEndian(rec[(Layout.NameLength + n * 2)..], 0);
            img[Layout.GroupListCounts + slot] = (byte)(count + 1);
            slotByName.TryAdd(list.Name, slot);
        }
        return slotByName;
    }

    private static readonly byte[] FreshChannel = BuildFreshChannel();

    private static byte[] BuildFreshChannel()
    {
        var rec = new byte[Layout.ChannelSize];
        rec.AsSpan(0, Layout.NameLength).Fill(0xFF);
        rec.AsSpan(0x20, 4).Fill(0xFF);         // no tones [format §3.1]
        rec[0x28] = 0x16;                       // what the layout's own tools write with no per-channel ID [format §3]
        return rec;
    }

    /// <summary>
    /// A channel keeps the slot it was read from; a new one takes the lowest free slot. Every
    /// bank's in-use bitmap is then written out exactly. [format §3]
    /// </summary>
    private static Dictionary<string, int> EncodeChannels(
        byte[] img, Codeplug ir, Dictionary<string, int> contactSlotByName, Dictionary<string, int> listSlotByName)
    {
        var slots = new int[ir.Channels.Count];
        var taken = new HashSet<int>();
        for (int i = 0; i < ir.Channels.Count; i++)
        {
            int wanted = ir.Channels[i].MemoryIndex ?? -1;
            slots[i] = wanted >= 0 && wanted < Layout.MaxChannels && taken.Add(wanted) ? wanted : -1;
        }
        int next = 0;
        for (int i = 0; i < ir.Channels.Count; i++)
        {
            if (slots[i] >= 0) continue;
            while (taken.Contains(next)) next++;
            taken.Add(slots[i] = next);
        }

        for (int bank = 0; bank < Layout.BankCount; bank++)
            img.AsSpan(Layout.BankBitmap(bank), Layout.BankBitmapSize).Clear();

        var slotByName = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < ir.Channels.Count; i++)
        {
            var ch = ir.Channels[i];
            int slot = slots[i];
            var rec = Prepare(img.AsSpan(Layout.Channel(slot), Layout.ChannelSize), ch.RawRecord, FreshChannel);
            EncodeChannelRecord(rec, ch, contactSlotByName, listSlotByName);
            img[Layout.BankBitmap(slot / Layout.ChannelsPerBank) + slot % Layout.ChannelsPerBank / 8]
                |= (byte)(1 << slot % Layout.ChannelsPerBank % 8);
            slotByName.TryAdd(ch.Name, slot);
        }
        return slotByName;
    }

    private static void EncodeChannelRecord(
        Span<byte> rec, Channel ch, Dictionary<string, int> contactSlotByName, Dictionary<string, int> listSlotByName)
    {
        if (ch is not (AnalogChannel or DigitalChannel))
            throw new Dm32uvRfFormatException($"Channel '{ch.Name}': this radio holds FM and DMR channels only.");
        if (ch is AnalogChannel { Mode: not EmissionMode.Fm } other)
            throw new Dm32uvRfFormatException($"Channel '{ch.Name}': {other.Mode} cannot be stored; the record has FM and DMR.");

        NameField.WriteIfChanged(rec[..Layout.NameLength], ch.Name);
        FrequencyField.Write(rec.Slice(0x10, 4), ch.RxFrequency);

        // The record always holds a transmit frequency, so a channel with none is stored on
        // its receive frequency and marked receive-only. [format §3.3]
        bool noTxFrequency = ch.TxFrequency.Hz == 0;
        FrequencyField.Write(rec.Slice(0x14, 4), noTxFrequency ? ch.RxFrequency : ch.TxFrequency);
        SetFlag(rec, 0x33, 0x04, ch.TxPermit == TxPermit.Inhibited || noTxFrequency);

        bool digital = ch is DigitalChannel;
        if ((rec[0x18] == 1) != digital) rec[0x18] = (byte)(digital ? 1 : 0);

        // Kept when it already reads as the level asked for, so "radio default" (0) survives a
        // restore. A new record has no such byte and always gets an explicit level. [format §3.2]
        if (ch.RawRecord is null || PowerCodec.Decode(rec[0x19]) != ch.Power)
            rec[0x19] = PowerCodec.Encode(ch.Power);

        switch (ch)
        {
            case AnalogChannel a:
                SetFlag(rec, 0x33, 0x02, a.WideBandwidth);
                WriteToneIfChanged(rec[0x20..], a.RxTone);
                WriteToneIfChanged(rec[0x22..], a.TxTone);
                break;
            case DigitalChannel d:
                SetFlag(rec, 0x33, 0x02, false);                             // DMR is 12.5 kHz
                WriteToneIfChanged(rec[0x20..], SelectiveCall.None);
                WriteToneIfChanged(rec[0x22..], SelectiveCall.None);
                rec[0x2C] = (byte)(rec[0x2C] & 0xF0 | Math.Clamp(d.ColorCode, 0, 15));
                SetFlag(rec, 0x31, 0x40, d.TimeSlot == TimeSlot.TS2);
                int contact = d.TxContactName is { } tg && contactSlotByName.TryGetValue(tg, out int cs) ? cs + 1 : 0;
                BinaryPrimitives.WriteUInt16LittleEndian(rec[0x2E..], (ushort)contact);
                rec[0x2B] = (byte)(d.RxGroupListName is { } gl && listSlotByName.TryGetValue(gl, out int ls) ? ls + 1 : 0);
                break;
        }
    }

    private static void SetFlag(Span<byte> rec, int offset, byte mask, bool on) =>
        rec[offset] = (byte)(on ? rec[offset] | mask : rec[offset] & ~mask);

    /// <summary>0 and 0xFFFF both read as "no tone"; whichever the record has is left alone.</summary>
    private static void WriteToneIfChanged(Span<byte> field, SelectiveCall tone)
    {
        if (ToneCodec.Decode(BinaryPrimitives.ReadUInt16LittleEndian(field)) != tone)
            BinaryPrimitives.WriteUInt16LittleEndian(field, ToneCodec.Encode(tone));
    }

    /// <summary>
    /// Zones are packed into slots 0..N-1 in IR order, always as 80-channel records. An image
    /// still in the 16-channel layout has its whole zone table erased first, because the two
    /// record sizes do not share slot boundaries. [format §4]
    /// </summary>
    private static void EncodeZones(byte[] img, Codeplug ir, Dictionary<string, int> channelSlotByName)
    {
        bool hadLegacyZones = !ZonesAreCurrentLayout(img)
            && Enumerable.Range(0, Layout.MaxZones).Any(s =>
                (img[Layout.ZoneBitmap + s / 8] & 1 << s % 8) != 0 && img[Layout.ZoneData + s * Layout.LegacyZoneSize] != 0xFF);
        if (hadLegacyZones)
            img.AsSpan(Layout.ZoneData, Layout.ZoneDataEnd - Layout.ZoneData).Fill(0xFF);

        img.AsSpan(Layout.ZoneBitmap, Layout.ZoneBitmapSize).Clear();
        Span<byte> fresh = stackalloc byte[Layout.ZoneSize];
        for (int slot = 0; slot < ir.Zones.Count; slot++)
        {
            var zone = ir.Zones[slot];
            var rec = Prepare(img.AsSpan(Layout.ZoneData + slot * Layout.ZoneSize, Layout.ZoneSize),
                              zone.RawRecord, fresh);
            NameField.WriteIfChanged(rec[..Layout.NameLength], zone.Name);
            int count = 0;
            foreach (var name in zone.ChannelNames)
                if (channelSlotByName.TryGetValue(name, out int channelSlot))
                    BinaryPrimitives.WriteUInt16LittleEndian(rec[(Layout.NameLength + count++ * 2)..], (ushort)(channelSlot + 1));
            // Zeros after the list end it, and are also what marks the 80-channel layout.
            rec[(Layout.NameLength + count * 2)..].Clear();
            img[Layout.ZoneBitmap + slot / 8] |= (byte)(1 << slot % 8);
        }
    }

    // ---------------------------------------------------------------- Compare

    /// <summary>
    /// Compares what a read transfers, less the two things the radio owns: the live VFO A
    /// record and the settings area plugmatic never writes. [format §7, §8]
    /// </summary>
    public ImageComparison Compare(ReadOnlyMemory<byte> aBytes, ReadOnlyMemory<byte> bBytes)
    {
        if (aBytes.Length != Layout.ImageSize || bBytes.Length != Layout.ImageSize)
            return new ImageComparison(false,
                [$"image sizes {aBytes.Length:N0} and {bBytes.Length:N0}; expected {Layout.ImageSize:N0}"]);
        var a = aBytes.Span;
        var b = bBytes.Span;
        var diffs = new List<string>();
        foreach (var region in Layout.WriteRegions)
        {
            int? runStart = null;
            for (int i = region.Start; i <= region.End; i++)
            {
                bool differ = i < region.End && a[i] != b[i] && !Layout.VfoA.Contains(i);
                if (differ) runStart ??= i;
                else if (runStart is { } s)
                {
                    diffs.Add($"0x{s:X5}..0x{i - 1:X5} ({i - s} bytes, {region.Name})");
                    runStart = null;
                }
            }
        }
        return diffs.Count == 0 ? ImageComparison.Same : new ImageComparison(false, diffs);
    }
}
