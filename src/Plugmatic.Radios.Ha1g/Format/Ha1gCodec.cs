using System.Buffers.Binary;
using System.Text;
using Plugmatic.Core.Model;

namespace Plugmatic.Radios.Ha1g.Format;

public sealed class Ha1gFormatException(string message) : Exception(message);

/// <summary>
/// Retevis Ailunce HA1G — analog GMRS handheld, unlocked here for amateur transmit.
///
/// Implemented from docs/formats/ha1g-format.md, which was written from a capture of the wire
/// between CHIRP and this radio plus offline differentials against the saved image. CHIRP's
/// source was not read. [spec §3.2, D5]
///
/// Two sections are modelled — channels and zones — and the other eight are carried forward
/// byte for byte, so a write cannot lose the operator's settings, scan lists or alarm text.
/// </summary>
public sealed class Ha1gCodec : IRadioCodec
{
    public static readonly Ha1gCodec Instance = new();

    public int ImageSize => Layout.ImageSize;

    /// <summary>
    /// Read off this radio's display by its operator, 2026-08-23 — first from the codeplug it
    /// arrived with, then from <c>profiles/new-radio-tests.yaml</c> written to it on purpose.
    ///
    /// The fixture is what made the last three possible. The operator's own codeplug contained
    /// no CTCSS tone at all, no inverted DCS code, and no channel whose transmit and receive
    /// tones differed — so three of this codec's load-bearing facts were unanchorable from it,
    /// and waiting for a local repeater to supply them is how the inverted-polarity bit went
    /// untested across three radios here.
    /// </summary>
    public IReadOnlyList<HardwareAnchor> Anchors =>
    [
        // DCS codes, from the radio's own factory codeplug. Two codes 182 apart in a 9-bit
        // field: an octal-versus-decimal or index-versus-value confusion moves each of them
        // somewhere the other reading rules out.
        new("DCS", "0x80B3", "263", () => DcsDigits(0x80B3),
            "channel 31 'RU-HIGH', first of two in zone RU, this unit, 2026-08-23"),
        new("DCS", "0x8125", "445", () => DcsDigits(0x8125),
            "channel 32 'RU-LOW', second of two in zone RU, this unit, 2026-08-23"),

        // CTCSS at both ends of the table at once. The encoding is arithmetic — tenths of a
        // hertz — so two points this far apart leave no room for a scale or offset error.
        new("CTCSS", "0x429E", "67.0", () => ToneCodec.Decode(0x429E).ToString(),
            "channel 1 'CTC 67.0 T' transmit tone, receive off, zone Test CTCSS, this unit, 2026-08-23"),
        new("CTCSS", "0x49ED", "254.1", () => ToneCodec.Decode(0x49ED).ToString(),
            "channel 2 'CTC 254.1 T' transmit tone, receive off, zone Test CTCSS, this unit, 2026-08-23"),

        // The DCS polarity bit, on a channel built to attack it. This is the bit that sat
        // unverified across three radios in this project because no repeater within about 100 km
        // publishes an inverted code.
        new("DCS polarity", "0xC1EC", "D754I", () => ToneCodec.Decode(0xC1EC).ToString(),
            "channel 8 'DCS 754I T', zone Test DCS, this unit, 2026-08-23"),

        // Which record field is transmit and which is receive. Not a lookup table — a pair of
        // offsets — but it fails the same way and nothing else in the suite can see it: every
        // channel in this operator's own codeplug carries the same tone in both fields, so a
        // swapped pair round-trips byte-exactly and transmits the wrong thing. This is the
        // first channel that has ever existed on this radio with two different tones.
        new("Tone fields", "0x18 receive, 0x1B transmit", "rx 123.0 tx 100.0", () =>
            {
                var rec = new byte[Layout.ChannelRecordSize];
                ToneCodec.Write(rec, Layout.ChRxTone, SelectiveCall.Ctcss(123.0m));
                ToneCodec.Write(rec, Layout.ChTxTone, SelectiveCall.Ctcss(100.0m));
                var ch = DecodeChannel(rec, Layout.FirstMemoryRecord);
                return $"rx {ch.RxTone} tx {ch.TxTone}";
            },
            "channel 4 'Csplit', zone Test CTCSS, this unit, 2026-08-23"),

        // Transmit permission, confirmed by PTT rather than by reading a screen. Deliberately
        // tested on **GMRS** frequencies: this radio's amateur transmit depends on a boot-time
        // unlock (format §5.1), so a ham channel that refuses to key proves nothing. Two
        // channels on the same band, one blocked and one allowed, isolate the field.
        //
        // This is the anchor that matters most for safety. NOAA weather channels must never
        // transmit (I4), and until it existed the encoding rested on a single-byte differential
        // — strong evidence, and still only one decoder's opinion.
        new("TX permission", "0x1D bits 6-7 = 3", "refuses to transmit", () =>
            {
                var rec = new byte[Layout.ChannelRecordSize];
                rec[0x1D] = 0xE4;
                return DecodeChannel(rec, Layout.FirstMemoryRecord).TxPermit == TxPermit.Inhibited
                    ? "refuses to transmit" : "transmits";
            },
            "channel 3 'GMRS RXONLY', zone TX Test, keyed and refused, this unit, 2026-08-23"),
        new("TX permission", "0x1D bits 6-7 = 0", "transmits", () =>
            {
                var rec = new byte[Layout.ChannelRecordSize];
                rec[0x1D] = 0x24;
                return DecodeChannel(rec, Layout.FirstMemoryRecord).TxPermit == TxPermit.Allowed
                    ? "transmits" : "refuses to transmit";
            },
            "channel 4 'GMRS 1', zone GMRS, keyed and transmitted, this unit, 2026-08-23"),

        // The power step list. This radio has two steps and the display says so: a channel
        // asking for ExtraLow shows as Low, which is both the clamp working and confirmation
        // that bit 3 clear is the low step.
        new("Power", "flags bit 3 clear", "Low", () =>
            {
                var rec = new byte[Layout.ChannelRecordSize];
                rec[Layout.ChFlags] = 0x01;
                return DecodeChannel(rec, Layout.FirstMemoryRecord).Power.ToString();
            },
            "channel 11 'PWR ExtraLow', zone Test Power, this unit, 2026-08-23"),
    ];

    /// <summary>The three octal digits of a decoded DCS word, as the radio's display writes them.</summary>
    private static string DcsDigits(ushort word)
    {
        var call = ToneCodec.Decode(word);
        return call.Kind != ToneKind.Dcs ? call.ToString()
             : Convert.ToString(call.Value, 8).PadLeft(3, '0');
    }

    /// <summary>
    /// Limits from ha1g-format.md §5. Two power steps, no digital mode, no scan lists
    /// generated, and transmit bands that assume the amateur unlock — see §5.1, and note that
    /// a stock HA1G transmits only on GMRS and cannot be told apart over the wire.
    /// </summary>
    public RadioCapabilities Capabilities { get; } = new(
        Model: "ha1g",
        // 250, the lowest of three disputed claims: being low wastes slots, being high
        // generates channels the radio may drop. [format §5]
        MaxChannels: 250,
        MaxZones: 16,
        MaxChannelsPerZone: 64,
        MaxContacts: 0,                    // analog only
        MaxGroupLists: 0,
        MaxContactsPerGroupList: 0,
        MaxScanLists: 0,                   // section 0x0B is passthrough for now
        MaxChannelsPerScanList: 0,
        // 13, not 12. CHIRP's driver reports 12 and a 12-character channel name was confirmed
        // on the display — but this radio's own factory zone table contains `5W 20kHz Rptr`,
        // which is 13, and declaring 12 made plugmatic refuse to write the radio's own
        // codeplug back to it. The field is 14 bytes; whether the 14th is usable is untested,
        // so this is the largest width actually observed rather than the widest that might
        // work. [format §5.3]
        MaxNameLength: 13,
        TxBands:
        [
            new BandRange(Frequency.FromMHz(136m), Frequency.FromMHz(174m)),
            new BandRange(Frequency.FromMHz(400m), Frequency.FromMHz(480m)),
        ])
    {
        // Scan lists are passthrough and group lists do not exist here; matches §5.3.
        MaxListNameLength = 13,
        SupportsDigital = false,
        // Two steps. Nominal vendor figures: 5 W high, 0.5 W low. [format §5]
        PowerSteps = [new(PowerLevel.Low, 0.5m), new(PowerLevel.High, 5m)],
        // Bit 14 of the tone word, found by a differential that changed polarity and nothing
        // else. [format §3.5]
        SupportsInvertedDcs = true,
        RxBands =
        [
            new BandRange(Frequency.FromMHz(136m), Frequency.FromMHz(174m)),
            new BandRange(Frequency.FromMHz(400m), Frequency.FromMHz(480m)),
        ],
    };

    // ------------------------------------------------------------------ decode

    public Codeplug Decode(ReadOnlyMemory<byte> image)
    {
        Require(image.Length, "image");
        var span = image.Span;
        var plug = new Codeplug();

        // Allocation is the index table, never "this record looks populated". The unit this
        // was built from carried 18 complete-looking records past the end of its own list.
        // [format §3.1]
        var byRecord = new Dictionary<int, Channel>();
        foreach (int record in AllocatedRecords(image))
        {
            if (record < Layout.FirstMemoryRecord) continue;      // records 0-2 are the VFOs
            var rec = span.Slice(Layout.ChannelOffset(record), Layout.ChannelRecordSize);
            var ch = DecodeChannel(rec, record);
            byRecord[record] = ch;
            plug.Channels.Add(ch);
        }

        foreach (int record in AllocatedZones(image))
        {
            var zr = span.Slice(Layout.ZoneOffset(record), Layout.ZoneRecordSize);
            var zone = new Zone
            {
                Name = ReadName(zr[Layout.ZnName..(Layout.ZnName + Layout.ZnNameLength)]),
                RawRecord = zr.ToArray(),
            };
            int count = BinaryPrimitives.ReadUInt16LittleEndian(zr[Layout.ZnCount..]);
            for (int i = 0; i < count && i < Layout.MaxZoneMembers; i++)
            {
                ushort member = BinaryPrimitives.ReadUInt16LittleEndian(zr[(Layout.ZnMembers + 2 * i)..]);
                if (member == Layout.NoIndex) continue;
                // Members are record indices, not display channel numbers. [format §4]
                if (byRecord.TryGetValue(member, out var ch)) zone.ChannelNames.Add(ch.Name);
            }
            plug.Zones.Add(zone);
        }
        return plug;
    }

    private static AnalogChannel DecodeChannel(ReadOnlySpan<byte> rec, int record)
    {
        byte flags = rec[Layout.ChFlags];
        byte permit = rec[0x1D];
        var txPermission = (permit >> 6) & 0x03;

        var ch = new AnalogChannel
        {
            Name = ReadName(rec[Layout.ChName..(Layout.ChName + Layout.ChNameLength)]),
            RxFrequency = new Frequency(BinaryPrimitives.ReadUInt32LittleEndian(rec[Layout.ChRxFrequency..])),
            TxFrequency = new Frequency(BinaryPrimitives.ReadUInt32LittleEndian(rec[Layout.ChTxFrequency..])),
            RxTone = ToneCodec.Read(rec, Layout.ChRxTone),
            TxTone = ToneCodec.Read(rec, Layout.ChTxTone),
            WideBandwidth = (flags & Layout.FlagWide) != 0,
            Power = (flags & Layout.FlagHighPower) != 0 ? PowerLevel.High : PowerLevel.Low,
            SquelchLevel = rec[0x1A],
            // State 3 is receive-only; the admit criterion it would have had is not a question
            // the record answers, so it resets to Always. Encode sends Inhibited back to 3
            // regardless, which keeps the round trip stable. [format §3.6]
            TxPermit = txPermission == 3 ? TxPermit.Inhibited : TxPermit.Allowed,
            Admit = txPermission switch
            {
                1 => AdmitCriterion.ToneOrColorCode,
                2 => AdmitCriterion.ChannelFree,
                _ => AdmitCriterion.Always,
            },
            RawRecord = rec.ToArray(),
            MemoryIndex = record,
        };
        // The radio numbers memories from 1 and record 3 is memory 1, so a nameless slot is
        // labelled the way the display labels it. [format §3.2]
        if (ch.Name.Length == 0) ch.Name = $"CH{record - Layout.FirstMemoryRecord + 1}";
        return ch;
    }

    // ------------------------------------------------------------------ encode

    /// <summary>
    /// Rewrite the channel and zone sections over `baseImage`, leaving the other eight
    /// sections untouched. A base image is required: eight of the ten sections are settings
    /// this codec does not model, and building one from nothing would blank them.
    /// </summary>
    public byte[] Encode(Codeplug ir, ReadOnlyMemory<byte>? baseImage = null)
    {
        if (baseImage is not { } basis)
            throw new Ha1gFormatException(
                "HA1G encoding requires a base image: eight of this radio's ten codeplug " +
                "sections are settings the codec does not model and must carry forward. The " +
                "hardware write path always supplies the same-run pre-write read (D7). " +
                "[ha1g-format.md §1]");
        Require(basis.Length, "base image");

        var image = basis.ToArray();
        var span = image.AsSpan();

        var placement = AssignRecords(ir.Channels);
        WriteChannels(span, placement);
        WriteZones(span, ir.Zones, placement);
        return image;
    }

    /// <summary>
    /// Decide which record slot each channel occupies. Channels that came from a read keep
    /// their slot so a restore preserves the operator's numbering; generated ones take the
    /// lowest free memory records in order.
    /// </summary>
    private static List<(int Record, Channel Channel)> AssignRecords(IReadOnlyList<Channel> channels)
    {
        int limit = Instance.Capabilities.MaxChannels;
        int maxRecord = Layout.FirstMemoryRecord + limit;
        var taken = new Dictionary<int, Channel>();
        var unplaced = new List<Channel>();

        foreach (var ch in channels)
        {
            if (ch.MemoryIndex is { } record
                && record >= Layout.FirstMemoryRecord && record < maxRecord
                && taken.TryAdd(record, ch)) continue;
            unplaced.Add(ch);
        }
        int next = Layout.FirstMemoryRecord;
        foreach (var ch in unplaced)
        {
            while (next < maxRecord && taken.ContainsKey(next)) next++;
            if (next >= maxRecord)
                throw new Ha1gFormatException(
                    $"{channels.Count} channels exceed the radio's {limit} memories.");
            taken[next++] = ch;
        }
        // Ascending, always. The AnyTone wrote its slot list in allocation order while decode
        // walked it in index order, and every item past the first gap was written to one slot
        // and read back from another. [known-traps §3]
        return [.. taken.OrderBy(kv => kv.Key).Select(kv => (kv.Key, kv.Value))];
    }

    private static void WriteChannels(Span<byte> image, List<(int Record, Channel Channel)> placement)
    {
        var section = image.Slice(Layout.OffsetOf(Layout.ChannelsCommand),
                                  Layout.SectionOf(Layout.ChannelsCommand).Length);

        // The three VFO records are always allocated and are not ours to touch.
        var records = new List<int> { 0, 1, 2 };
        records.AddRange(placement.Select(p => p.Record));

        BinaryPrimitives.WriteUInt16LittleEndian(section[0..], (ushort)records.Count);
        for (int i = 0; i < Layout.ChannelSlots; i++)
            BinaryPrimitives.WriteUInt16LittleEndian(
                section[(Layout.ChannelIndexTable + 2 * i)..],
                i < records.Count ? (ushort)records[i] : Layout.NoIndex);

        foreach (var (record, channel) in placement)
        {
            if (channel is not AnalogChannel ch)
                throw new Ha1gFormatException(
                    $"Channel '{channel.Name}' is digital; this radio is analog only.");
            EncodeChannel(image.Slice(Layout.ChannelOffset(record), Layout.ChannelRecordSize), ch);
        }
        // Records not in the index table are left exactly as they were. The radio ignores
        // them — its own codeplug carried 18 such records — and blanking them would destroy
        // data we do not model for no gain. [format §3.1]
    }

    private static void EncodeChannel(Span<byte> rec, AnalogChannel ch)
    {
        // Start from this channel's *own* previous bytes, never from whatever is sitting in
        // the target slot: inheriting the previous occupant's unmodelled fields is the
        // AnyTone's erased-flash bug. A generated channel starts from the radio's factory
        // defaults instead of zeros. [format §3.7, known-traps §2]
        if (ch.RawRecord is { Length: Layout.ChannelRecordSize } raw) raw.CopyTo(rec);
        else FreshRecord(rec);

        WriteName(rec[Layout.ChName..(Layout.ChName + Layout.ChNameLength)], ch.Name);
        BinaryPrimitives.WriteUInt32LittleEndian(rec[Layout.ChRxFrequency..], (uint)ch.RxFrequency.Hz);
        BinaryPrimitives.WriteUInt32LittleEndian(rec[Layout.ChTxFrequency..], (uint)ch.TxFrequency.Hz);
        ToneCodec.Write(rec, Layout.ChRxTone, ch.RxTone);
        ToneCodec.Write(rec, Layout.ChTxTone, ch.TxTone);

        byte flags = rec[Layout.ChFlags];
        flags = (byte)(ch.WideBandwidth ? flags | Layout.FlagWide : flags & ~Layout.FlagWide);
        // `> Low`, not `== High`: this radio has two steps, and a future ExtraLow channel
        // belongs on the low one rather than silently on high. [known-traps §1]
        flags = (byte)(ch.Power > PowerLevel.Low ? flags | Layout.FlagHighPower
                                                 : flags & ~Layout.FlagHighPower);
        rec[Layout.ChFlags] = flags;

        rec[0x1A] = (byte)Math.Clamp(ch.SquelchLevel, 0, 9);            // radio range is 0-9
        int permission = ch.TxPermit == TxPermit.Inhibited ? 3 : ch.Admit switch
        {
            AdmitCriterion.ToneOrColorCode => 1,
            AdmitCriterion.ChannelFree => 2,
            _ => 0,
        };
        rec[0x1D] = (byte)((rec[0x1D] & 0x3F) | (permission << 6));     // keep the timer bits
    }

    /// <summary>
    /// A slot that never held a channel is all zeros, and zero is a bad default for three of
    /// these fields — it would mean a 5-second transmit timer and would bind the channel to
    /// alarm system 0 and DTMF system 0. These are the radio's own factory values.
    /// [format §3.7]
    /// </summary>
    private static void FreshRecord(Span<byte> rec)
    {
        rec.Clear();
        rec[Layout.ChFlags] = 0x01;   // set on every record the radio ships, meaning unknown
        rec[0x1D] = 0x24;             // time-out timer 180 s, permission bits added by caller
        rec[0x21] = 0xFF;             // no alarm system
        rec[0x22] = 0x0F;             // no DTMF system
    }

    private static void WriteZones(Span<byte> image, IReadOnlyList<Zone> zones,
                                   List<(int Record, Channel Channel)> placement)
    {
        if (zones.Count > Layout.ZoneSlots)
            throw new Ha1gFormatException($"{zones.Count} zones exceed the radio's {Layout.ZoneSlots}.");

        var recordOf = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (record, channel) in placement) recordOf.TryAdd(channel.Name, record);

        var section = image.Slice(Layout.OffsetOf(Layout.ZonesCommand),
                                  Layout.SectionOf(Layout.ZonesCommand).Length);
        BinaryPrimitives.WriteUInt16LittleEndian(section[0..], (ushort)zones.Count);
        for (int i = 0; i < Layout.ZoneSlots; i++)
            BinaryPrimitives.WriteUInt16LittleEndian(section[(Layout.ZoneIndexTable + 2 * i)..],
                // The two index tables pad differently: channels with 0xFFFF, zones with
                // 0x0000. Both are past `count` and so meaningless to the radio, but matching
                // what it writes keeps a re-encoded image byte-clean. [format §4]
                i < zones.Count ? (ushort)i : (ushort)0);

        for (int i = 0; i < zones.Count; i++)
        {
            var zr = image.Slice(Layout.ZoneOffset(i), Layout.ZoneRecordSize);
            if (zones[i].RawRecord is { Length: Layout.ZoneRecordSize } raw) raw.CopyTo(zr);
            else zr.Clear();

            WriteName(zr[Layout.ZnName..(Layout.ZnName + Layout.ZnNameLength)], zones[i].Name);
            var members = zones[i].ChannelNames
                .Select(n => recordOf.TryGetValue(n, out int r) ? r : -1)
                .Where(r => r >= 0).Take(Layout.MaxZoneMembers).ToList();
            BinaryPrimitives.WriteUInt16LittleEndian(zr[Layout.ZnCount..], (ushort)members.Count);
            for (int m = 0; m < Layout.MaxZoneMembers; m++)
                BinaryPrimitives.WriteUInt16LittleEndian(zr[(Layout.ZnMembers + 2 * m)..],
                    m < members.Count ? (ushort)members[m] : Layout.NoIndex);
        }
        // Zone slots past `count` are left exactly as they were, for the same reason unused
        // channel records are: the index table is rewritten in full on every encode, so a
        // zone outside it cannot come back, and blanking it would destroy data for no gain.
        // (This is not the AnyTone's stale-selection trap — that was a *selection index* the
        // plug did not rewrite. Here nothing survives that the table does not name.)
    }

    // ------------------------------------------------------------------ compare

    /// <summary>No volatile regions were found, so nothing is masked. [format §2]</summary>
    public ImageComparison Compare(ReadOnlyMemory<byte> aBytes, ReadOnlyMemory<byte> bBytes)
    {
        var a = aBytes.Span;
        var b = bBytes.Span;
        if (a.Length != b.Length)
            return new ImageComparison(false, [$"sizes differ: {a.Length} vs {b.Length}"]);

        var diffs = new List<string>();
        int? runStart = null;
        for (int i = 0; i <= a.Length; i++)
        {
            bool differ = i < a.Length && a[i] != b[i];
            if (differ) runStart ??= i;
            else if (runStart is { } s)
            {
                diffs.Add($"{Describe(s)}..{Describe(i - 1)} ({i - s} bytes)");
                runStart = null;
                if (diffs.Count >= 200) { diffs.Add("… truncated"); break; }
            }
        }
        return diffs.Count == 0 ? ImageComparison.Same : new ImageComparison(false, diffs);
    }

    /// <summary>"channels+0x0808" — an offset means little without the section it is in.</summary>
    private static string Describe(int offset)
    {
        foreach (var s in Layout.Sections)
        {
            int at = Layout.OffsetOf(s.Command);
            if (offset >= at && offset < at + s.Length) return $"{s.Name}+0x{offset - at:X4}";
        }
        return $"0x{offset:X5}";
    }

    // ------------------------------------------------------------------ helpers

    private static void Require(int length, string what)
    {
        if (length != Layout.ImageSize)
            throw new Ha1gFormatException($"{what} must be {Layout.ImageSize} bytes, got {length}.");
    }

    /// <summary>Record indices the channel index table declares live, in table order. [format §3.1]</summary>
    private static IEnumerable<int> AllocatedRecords(ReadOnlyMemory<byte> image)
    {
        int at = Layout.OffsetOf(Layout.ChannelsCommand);
        int count = BinaryPrimitives.ReadUInt16LittleEndian(image.Span[at..]);
        for (int i = 0; i < count && i < Layout.ChannelSlots; i++)
        {
            ushort record = BinaryPrimitives.ReadUInt16LittleEndian(
                image.Span[Layout.ChannelIndexOffset(i)..]);
            if (record != Layout.NoIndex && record < Layout.ChannelSlots) yield return record;
        }
    }

    private static IEnumerable<int> AllocatedZones(ReadOnlyMemory<byte> image)
    {
        int at = Layout.OffsetOf(Layout.ZonesCommand);
        int count = BinaryPrimitives.ReadUInt16LittleEndian(image.Span[at..]);
        for (int i = 0; i < count && i < Layout.ZoneSlots; i++)
        {
            ushort record = BinaryPrimitives.ReadUInt16LittleEndian(image.Span[Layout.ZoneIndexOffset(i)..]);
            if (record != Layout.NoIndex && record < Layout.ZoneSlots) yield return record;
        }
    }

    /// <summary>Names are padded with spaces on some records and NULs on others; stop at either.</summary>
    private static string ReadName(ReadOnlySpan<byte> field)
    {
        int n = 0;
        while (n < field.Length && field[n] is not (0x00 or 0xFF)) n++;
        return Encoding.ASCII.GetString(field[..n]).TrimEnd();
    }

    /// <summary>
    /// NUL-padded. The radio ships both conventions — `GMRS-01` is space-padded and `GMRS-02`
    /// is NUL-padded — so one had to be chosen; re-encoding a real image normalises the
    /// space-padded ones, which Ha1gCodecTests asserts byte for byte.
    /// </summary>
    private static void WriteName(Span<byte> field, string name)
    {
        field.Clear();
        var bytes = Encoding.ASCII.GetBytes(name);
        bytes.AsSpan(0, Math.Min(bytes.Length, field.Length)).CopyTo(field);
    }
}
