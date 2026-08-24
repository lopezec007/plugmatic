using System.Buffers.Binary;
using System.Text;
using Plugmatic.Core.Model;

namespace Plugmatic.Radios.Thd75a.Format;

public sealed class Thd75aFormatException(string message) : Exception(message);

/// <summary>
/// Kenwood TH-D75A codec, per docs/formats/thd75a-format.md.
///
/// Encoding always works onto a **base image**, never from nothing: 14.2% of this image is
/// never written by anything, most of the rest is settings the codec does not model, and even
/// a channel record carries a tuning step that belongs to the operator. [format §5]
/// </summary>
public sealed class Thd75aCodec : IRadioCodec
{
    public static readonly Thd75aCodec Instance = new();

    public int ImageSize => Layout.ImageSize;

    /// <summary>
    /// Seven readings off this radio's display, taken 2026-08-24.
    ///
    /// Both tone fields here are table indices — the shape behind every wrong-on-the-air bug
    /// this project has had, and the DCS table is the exact one that programmed D047 as D263
    /// on the UV-5R. Each table gets two readings far apart in it, because one reading cannot
    /// tell a correct table from a shifted one.
    ///
    /// The power pair is the one that actually changed the code. The wattages came from
    /// Kenwood's published specification and were right; the **order** was not what anyone
    /// would have assumed. See <see cref="PowerCodec"/>.
    /// </summary>
    public IReadOnlyList<HardwareAnchor> Anchors =>
    [
        // Two CTCSS readings 49.3 Hz apart, near both ends of the working range. A table
        // shifted by one entry moves each of them somewhere the other rules out.
        new("CTCSS", "index 6", "82.5",
            () => ToneCodec.DecodeCtcss(6).ToString(),
            "memory 042 'K0FNL UHF 14/17', this unit, 2026-08-24"),
        new("CTCSS", "index 20", "131.8",
            () => ToneCodec.DecodeCtcss(20).ToString(),
            "memory 039 'W7RF UHF FCSouth', this unit, 2026-08-24"),

        // Both DCS indices are far enough up the table that an index cannot be mistaken for
        // the value it points at: 46 is D263 and 70 is D445.
        new("DCS", "index 46", "D263N",
            () => ToneCodec.DecodeDcs(46).ToString(),
            "memory 130 'GMRS RU-High', this unit, 2026-08-24"),
        new("DCS", "index 70", "D445N",
            () => ToneCodec.DecodeDcs(70).ToString(),
            "memory 131 'GMRS RU-Low', this unit, 2026-08-24"),

        // Which of the two CTCSS bytes is transmit. Nothing else in the suite can see this:
        // a swapped pair round-trips byte-exactly, passes every structural check, and
        // transmits the wrong tone. It needs a channel whose two fields differ, and memory
        // 037 is the only one on this radio that has ever had one.
        new("CTCSS transmit field", "memory 037 offset 11", "88.5/123.0 as TX/RX",
            () =>
            {
                // Reproduces the record: offset 11 carries index 8 (88.5) and offset 12 index
                // 18 (123.0), under cross-tone. The reading confirmed 88.5 sits under the
                // radio's transmit/encode label and 123.0 under receive/decode.
                var tx = ToneCodec.DecodeCtcss(8);
                var rx = ToneCodec.DecodeCtcss(18);
                return $"{tx}/{rx} as TX/RX";
            },
            "memory 037 'KB0VJJ VHF BH' showed 88.5 under transmit and 123.0 under receive, " +
            "this unit, 2026-08-24"),

        // The step list, which had no source at all until somebody opened the menu — this is
        // a capability with no default, so every part of it was a claim until now.
        new("power steps", "TX power menu", "EL, L, M, H",
            () => PowerCodec.MenuNames(Instance.Capabilities.PowerSteps),
            "TX power menu offers extra low / low / medium / high, this unit, 2026-08-24"),

        // ...and the direction of the wire index, which is the reading that caught a bug.
        // Ascending order was the natural assumption and is wrong at *both* ends: asking for
        // the lowest power would have transmitted at the highest.
        new("power index", "PC 0 and PC 3", "High/ExtraLow",
            () => $"{PowerCodec.Decode(0)}/{PowerCodec.Decode(3)}",
            "band A displaying H reported `PC 0,0` and band B displaying EL reported `PC 1,3`, " +
            "re-read immediately before recording, this unit, 2026-08-24"),
    ];

    public RadioCapabilities Capabilities { get; } = new(
        Model: "thd75a",
        MaxChannels: Layout.MaxChannels,
        MaxZones: Layout.MaxGroups,
        MaxChannelsPerZone: Layout.MaxChannels,   // a group is an assignment, not a member list
        MaxContacts: 0,                           // no DMR: no contacts, group lists or scan lists
        MaxGroupLists: 0,
        MaxContactsPerGroupList: 0,
        MaxScanLists: 0,
        MaxChannelsPerScanList: 0,
        MaxNameLength: Layout.NameLength,
        TxBands:
        [
            // The Americas model, which is what `TY` reports as `K` on this unit. A radio
            // answering a different market code has different bands and this codec does not
            // describe it. [Kenwood TH-D75A specifications, retrieved 2026-08-23]
            new BandRange(Frequency.FromMHz(144m), Frequency.FromMHz(148m)),
            new BandRange(Frequency.FromMHz(222m), Frequency.FromMHz(225m)),
            new BandRange(Frequency.FromMHz(430m), Frequency.FromMHz(450m)),
        ])
    {
        MaxListNameLength = Layout.NameLength,

        // Receive coverage is genuinely enormous. Kenwood publishes 0.1-524 MHz for band B;
        // 470 MHz is the ceiling for a *memory channel*, which is the narrower claim and the
        // only one plugmatic acts on. Both figures are in the format doc rather than averaged
        // into something neither source says. [format §4.1]
        RxBands = [new BandRange(new Frequency(100_000), Frequency.FromMHz(470m))],

        // No DMR at all. This is the first radio here that is digital *and* has no DMR, which
        // is why SupportsDStar is a separate flag rather than a reuse of SupportsDigital.
        SupportsDigital = false,
        SupportsDStar = true,

        // FM/NFM, AM, SSB both sidebands and CW. The radio also does WFM for broadcast and DV
        // for D-Star; neither is an EmissionMode — WFM is receive-only entertainment and DV is
        // modelled as DStarChannel, which carries callsigns an EmissionMode has nowhere to put.
        Modes = [EmissionMode.Fm, EmissionMode.Am, EmissionMode.Usb, EmissionMode.Lsb, EmissionMode.Cw],

        // The record has no polarity bit: all eight bits of the DCS byte are an index into a
        // 104-entry table, and the flag byte's remaining bits are accounted for. Same call as
        // the UV-5R — refuse D023I rather than program D023N and call it done.
        SupportsInvertedDcs = false,

        // Four steps: 5 / 2 / 0.5 / 0.05 W, from Kenwood's own published specification for this
        // model ("4-step RF output power (5/2/0.5/0.05W)"), corroborated by the radio itself —
        // `PC <band>` reports an index and answered 0 on one band and 3 on the other, so four
        // values exist. Not a default and not a guess; a sourced figure.
        //
        // What is *not* established is which label sits against which wattage, which is a menu
        // reading nobody has taken. See the power entry in `KnownAnchorDebts`.
        PowerSteps =
        [
            new(PowerLevel.ExtraLow, 0.05m),
            new(PowerLevel.Low, 0.5m),
            new(PowerLevel.Medium, 2m),
            new(PowerLevel.High, 5m),
        ],

        // ...and none of it is per channel. See RadioCapabilities.PowerIsPerChannel: on this
        // radio power is a per-band setting reached with the PWR key, and a memory record has
        // no room for it. The steps above are real and the radio has them; what no codeplug
        // can do is choose one for a particular channel.
        PowerIsPerChannel = false,

        // ...and a memory cannot be marked receive-only either. Same evidence: no field in the
        // 40-byte record, none in the radio's own `ME` report, and CHIRP's driver for this
        // model offers no `off` duplex. On a stock radio I4 still holds by accident, because
        // NOAA at 162 MHz is outside 144-148; on a unit with the extended-transmit
        // modification it does not, and the operator is told. [format §4.8]
        SupportsTransmitInhibit = false,

        // ...but the weather case, which is what that limitation would otherwise endanger, is
        // covered by the radio itself: a fixed `Weather` group past the 30 user groups, which
        // the operator cannot reassign and which never transmits. plugmatic generates no NOAA
        // channels and no NOAA zone here — removing the hazard rather than describing it.
        // [format §4.9]
        HasBuiltInWeatherChannels = true,

        // A "zone" here is the radio's memory group, and membership is a per-channel index
        // rather than a list, so members are always in memory order. [format §3.3]
        ZoneMembersAreOrdered = false,
    };

    // ------------------------------------------------------------------ decode

    /// <summary>
    /// Read the 1,000 memory records, their names and their group assignments. Everything
    /// else — settings, the VFO and call channels, APRS state, the D-Star callsign lists,
    /// the position log — is not modelled. [format §3]
    /// </summary>
    public Codeplug Decode(ReadOnlyMemory<byte> image)
    {
        if (image.Length != Layout.ImageSize)
            throw new Thd75aFormatException($"Image must be {Layout.ImageSize} bytes, got {image.Length}.");
        var span = image.Span;
        var plug = new Codeplug();

        // Group name -> the zone that collects its members, created only for groups that
        // actually have one. A radio with 30 groups and six in use should not decode into 24
        // empty zones, which the validator rejects anyway.
        var zones = new Dictionary<int, Zone>();

        for (int i = 0; i < Layout.MaxChannels; i++)
        {
            var flags = span.Slice(Layout.MemoryFlagsOffset(i), Layout.MemoryFlagsSize);
            if (flags[Layout.FlagsBandOffset] == Layout.BandEmpty) continue;

            var record = span.Slice(Layout.ChannelOffset(i), Layout.ChannelRecordSize);
            var channel = DecodeChannel(record, span, i);
            if (channel is null) continue;
            plug.Channels.Add(channel);

            int group = flags[Layout.FlagsGroupOffset];
            if (group >= Layout.MaxGroups) continue;
            if (!zones.TryGetValue(group, out var zone))
                zones[group] = zone = new Zone
                {
                    Name = ReadName(span, Layout.GroupNameOffset(group)),
                    // Which of the radio's 30 groups this was. Kept so a re-encode puts the
                    // zone back where it came from instead of renumbering every group.
                    RawRecord = [(byte)group],
                };
            zone.ChannelNames.Add(channel.Name);
        }

        foreach (var group in zones.Keys.Order())
            plug.Zones.Add(zones[group]);

        return plug;
    }

    private static Channel? DecodeChannel(ReadOnlySpan<byte> record, ReadOnlySpan<byte> image, int index)
    {
        ulong rxHz = BinaryPrimitives.ReadUInt32LittleEndian(record[Layout.RecRxFrequency..]);
        if (rxHz == 0 || rxHz == 0xFFFFFFFF) return null;

        ulong offsetHz = BinaryPrimitives.ReadUInt32LittleEndian(record[Layout.RecOffset..]);
        byte flags = record[Layout.RecFlags];

        // The record stores the offset's magnitude and its direction separately, so the
        // transmit frequency is computed rather than stored. A "split" memory the radio can
        // hold is not representable this way, and none has been seen.
        ulong txHz = (flags & Layout.DuplexMask) switch
        {
            1 => rxHz + offsetHz,
            2 => rxHz - offsetHz,
            _ => rxHz,
        };

        int mode = (record[Layout.RecMode] >> 4) & 0x0F;
        string name = ReadName(image, Layout.NameOffset(index));

        Channel channel;
        if (mode == Layout.ModeDv)
        {
            channel = new DStarChannel
            {
                UrCall = ReadCallsign(record, Layout.RecUrCall),
                Rpt1Call = ReadCallsign(record, Layout.RecRpt1Call),
                Rpt2Call = ReadCallsign(record, Layout.RecRpt2Call),
            };
        }
        else
        {
            var analog = new AnalogChannel
            {
                Mode = mode switch
                {
                    Layout.ModeAm => EmissionMode.Am,
                    Layout.ModeLsb => EmissionMode.Lsb,
                    Layout.ModeUsb => EmissionMode.Usb,
                    Layout.ModeCw => EmissionMode.Cw,
                    _ => EmissionMode.Fm,
                },
                // Bandwidth is an FM notion. The radio has one modulation field with FM and
                // NFM as separate entries, so "wide" is true for exactly one of its seven
                // values — reporting a CW or SSB memory as 25 kHz wide would claim something
                // about it that is not true, which is the same reason the builder leaves the
                // flag off when it generates one.
                WideBandwidth = mode == Layout.ModeFm,
            };

            // Tone mode is a set of bits, and both CTCSS bytes are populated on every record
            // whether or not they are in use — a silent channel still carries 88.5 in both.
            // So which bytes to believe is decided by the mode bits, not by their contents.
            //
            // The subtlety that matters is **tone squelch**. `ToneSquelch` does not mean
            // "receive only": on this radio, as on every Kenwood, TSQL sends the tone as well
            // as gating the squelch on it. Decoding it as receive-only cost thirteen of this
            // operator's repeater channels their uplink tone in the first cross-check against
            // the radio's own reports — a plug that looks right in every listing and opens no
            // repeater at all. [format §4.6]
            if ((flags & Layout.ToneDcs) != 0)
            {
                var dcs = ToneCodec.DecodeDcs(record[Layout.RecDcs]);
                analog.TxTone = dcs;
                analog.RxTone = dcs;
            }
            else if ((flags & Layout.ToneCross) != 0)
            {
                // Cross mode is the radio's escape hatch for anything asymmetric, and its
                // index says which of the four arrangements applies. Reading both bytes as
                // CTCSS regardless would turn "D073 out, nothing in" into a phantom tone pair.
                var dcs = ToneCodec.DecodeDcs(record[Layout.RecDcs]);
                var txTone = ToneCodec.DecodeCtcss(record[Layout.RecTxTone]);
                var rxTone = ToneCodec.DecodeCtcss(record[Layout.RecRxTone]);
                (analog.TxTone, analog.RxTone) = (record[Layout.RecCross] >> 4) switch
                {
                    Layout.CrossDcsToNone => (dcs, SelectiveCall.None),
                    Layout.CrossToneToDcs => (txTone, dcs),
                    Layout.CrossDcsToTone => (dcs, rxTone),
                    _ => (txTone, rxTone),
                };
            }
            else if ((flags & Layout.ToneSquelch) != 0)
            {
                // One tone, both directions. Taken from the receive byte because that is the
                // one the radio's own `ME` report treats as the tone-squelch value; every
                // TSQL record seen carries the same index in both, so no image here can tell
                // them apart. Recorded as an anchor debt rather than settled by assertion.
                var tone = ToneCodec.DecodeCtcss(record[Layout.RecRxTone]);
                analog.TxTone = tone;
                analog.RxTone = tone;
            }
            else if ((flags & Layout.ToneTx) != 0)
            {
                analog.TxTone = ToneCodec.DecodeCtcss(record[Layout.RecTxTone]);
            }
            channel = analog;
        }

        channel.Name = name.Length > 0 ? name : $"MEM {index:D3}";
        channel.RxFrequency = new Frequency(rxHz);
        channel.TxFrequency = new Frequency(txHz);
        // The radio numbers memories from 000 on its own display, and a restore that
        // renumbered them would move every channel the operator knows by position.
        channel.MemoryIndex = index;
        channel.RawRecord = record.ToArray();
        return channel;
    }

    private static string ReadName(ReadOnlySpan<byte> image, int offset)
    {
        var raw = image.Slice(offset, Layout.NameLength);
        int end = raw.IndexOf((byte)0);
        if (end < 0) end = raw.Length;
        return Encoding.ASCII.GetString(raw[..end]).TrimEnd();
    }

    private static string ReadCallsign(ReadOnlySpan<byte> record, int offset)
    {
        var raw = record.Slice(offset, Layout.CallsignLength);
        int end = raw.IndexOf((byte)0);
        if (end < 0) end = raw.Length;
        // Trailing spaces are padding *before* the module letter, so only the tail is trimmed
        // — "W0QEY  B" must keep its interior spaces or it stops naming the same repeater.
        return Encoding.ASCII.GetString(raw[..end]).TrimEnd();
    }

    // ------------------------------------------------------------------ encode

    /// <summary>
    /// Encode onto a base image, which is **required**: 14.2% of this image is never written
    /// at all, most of the rest is settings the codec does not model, and even a channel record
    /// carries a tuning step that belongs to the operator rather than to plugmatic. There is no
    /// such thing as a TH-D75A image built from nothing. The hardware write path always has the
    /// same-run pre-write read to hand (D7). [format §5]
    /// </summary>
    public byte[] Encode(Codeplug ir, ReadOnlyMemory<byte>? baseImage = null)
    {
        if (baseImage is not { } basis)
            throw new Thd75aFormatException(
                "TH-D75A encoding requires a base image: most of this radio's memory is settings " +
                "the codec does not model and must carry forward, and 14.2% of it is never " +
                "written by anything. [thd75a-format.md §5]");
        if (basis.Length != Layout.ImageSize)
            throw new Thd75aFormatException($"Base image must be {Layout.ImageSize} bytes, got {basis.Length}.");

        var image = basis.ToArray();

        // Zones become the radio's memory groups. A zone decoded from this radio remembers
        // which group it was; a generated one takes the next free group in order.
        var groupOf = AssignGroups(ir, out var groupNames);
        foreach (var (group, name) in groupNames)
            WriteName(image, Layout.GroupNameOffset(group), name);

        // Slot assignment. `MemoryIndex` is honoured because this radio numbers memories by
        // position on its own display, so a restore that compacted them would move every
        // channel the operator knows. Anything without one takes the next free slot, and the
        // assignment is done in one pass so IR order and slot order cannot disagree.
        var placed = new Dictionary<int, Channel>();
        foreach (var channel in ir.Channels.Where(c => c.MemoryIndex is >= 0 and < Layout.MaxChannels))
            placed.TryAdd(channel.MemoryIndex!.Value, channel);
        int next = 0;
        foreach (var channel in ir.Channels.Where(c => !placed.ContainsValue(c)))
        {
            while (placed.ContainsKey(next)) next++;
            if (next >= Layout.MaxChannels)
                throw new Thd75aFormatException(
                    $"{ir.Channels.Count} channels do not fit in {Layout.MaxChannels} memories.");
            placed[next] = channel;
        }

        for (int i = 0; i < Layout.MaxChannels; i++)
        {
            if (placed.TryGetValue(i, out var channel))
                WriteChannel(image, i, channel, groupOf.GetValueOrDefault(channel.Name, (byte)(i / 100)));
            else
                EraseChannel(image, i);
        }

        return image;
    }

    /// <summary>Zone -> group index, and the names to write for each.</summary>
    private static Dictionary<string, byte> AssignGroups(Codeplug ir, out List<(int Group, string Name)> names)
    {
        var byChannel = new Dictionary<string, byte>(StringComparer.Ordinal);
        names = [];
        var taken = new HashSet<int>();

        // Zones that came off this radio keep their own group number.
        foreach (var zone in ir.Zones.Where(z => z.RawRecord is { Length: 1 }))
            if (zone.RawRecord![0] < Layout.MaxGroups) taken.Add(zone.RawRecord[0]);

        int next = 0;
        foreach (var zone in ir.Zones)
        {
            int group;
            if (zone.RawRecord is { Length: 1 } raw && raw[0] < Layout.MaxGroups)
            {
                group = raw[0];
            }
            else
            {
                while (taken.Contains(next)) next++;
                if (next >= Layout.MaxGroups) break;      // the validator caps zones already
                group = next;
                taken.Add(group);
            }
            names.Add((group, zone.Name));
            foreach (var member in zone.ChannelNames) byChannel[member] = (byte)group;
        }
        return byChannel;
    }

    private static void WriteChannel(byte[] image, int index, Channel channel, byte group)
    {
        ulong rxHz = channel.RxFrequency.Hz;
        var record = new byte[Layout.ChannelRecordSize];

        // A record decoded from this radio keeps its unmodelled bytes; a generated one starts
        // from documented defaults rather than from erased flash. Inheriting 0xFF into a fresh
        // record is the AnyTone bug that made generated channels start scanning.
        if (channel.RawRecord is { Length: Layout.ChannelRecordSize } original)
            original.CopyTo(record, 0);
        else
            record[Layout.RecSteps] = (byte)(Layout.TuningStepFor(rxHz) << 4 | Layout.TuningStepFor(rxHz));

        BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(Layout.RecRxFrequency), (uint)rxHz);

        // The offset is stored as a magnitude with its direction in the flag byte, so a
        // transmit frequency below the receive frequency is a "-" shift and not a negative.
        ulong txHz = channel.TxFrequency.Hz == 0 ? rxHz : channel.TxFrequency.Hz;
        byte duplex = (byte)(txHz == rxHz ? 0 : txHz > rxHz ? 1 : 2);
        if (duplex != 0)
        {
            ulong offset = txHz > rxHz ? txHz - rxHz : rxHz - txHz;
            BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(Layout.RecOffset), (uint)offset);
        }
        // On a simplex memory the offset field is inert, and the radio keeps whatever was last
        // set there rather than clearing it — every GMRS simplex channel in this operator's
        // image carries a dormant 5 MHz. Overwriting it with zero decoded identically and
        // round-tripped cleanly, and would still have thrown away the shift the operator gets
        // back the moment they switch that memory to duplex on the radio.

        byte flags = duplex;
        int mode;
        if (channel is DStarChannel dv)
        {
            mode = Layout.ModeDv;
            WriteCallsign(record, Layout.RecUrCall, dv.UrCall);
            WriteCallsign(record, Layout.RecRpt1Call, dv.Rpt1Call);
            WriteCallsign(record, Layout.RecRpt2Call, dv.Rpt2Call);
        }
        else
        {
            var analog = channel as AnalogChannel
                ?? throw new Thd75aFormatException(
                    $"Channel '{channel.Name}' is a {channel.GetType().Name}; the TH-D75A has no DMR.");
            mode = analog.Mode switch
            {
                EmissionMode.Am => Layout.ModeAm,
                EmissionMode.Lsb => Layout.ModeLsb,
                EmissionMode.Usb => Layout.ModeUsb,
                EmissionMode.Cw => Layout.ModeCw,
                _ => analog.WideBandwidth ? Layout.ModeFm : Layout.ModeNfm,
            };
            flags |= EncodeTones(record, analog);

            // A record that came from a D-Star channel and is now analog would otherwise keep
            // the old callsigns; every analog memory on this radio carries these three.
            if (channel.RawRecord is null || ReadCallsign(record, Layout.RecUrCall).Length == 0)
            {
                WriteCallsign(record, Layout.RecUrCall, "CQCQCQ");
                WriteCallsign(record, Layout.RecRpt1Call, "DIRECT");
                WriteCallsign(record, Layout.RecRpt2Call, "DIRECT");
            }
        }

        record[Layout.RecMode] = (byte)(mode << 4 | Layout.ModeLowNibble(rxHz, mode == Layout.ModeNfm));
        record[Layout.RecFlags] = flags;
        record[Layout.RecCross] = (byte)((record[Layout.RecCross] & 0xF0) | Layout.CrossLowNibble);
        record[Layout.ChannelRecordSize - 1] = 0x00;

        record.CopyTo(image.AsSpan(Layout.ChannelOffset(index)));
        WriteName(image, Layout.NameOffset(index), channel.Name);

        var slot = image.AsSpan(Layout.MemoryFlagsOffset(index), Layout.MemoryFlagsSize);
        slot[Layout.FlagsBandOffset] = Layout.BandFor(rxHz);
        slot[1] = 0x00;
        slot[Layout.FlagsGroupOffset] = group;
        slot[3] = 0xFF;
    }

    /// <summary>
    /// The tone-mode bits, and the two CTCSS bytes plus the DCS byte that go with them.
    ///
    /// Tone squelch sends the tone as well as gating on it, so "the same tone both ways" is
    /// TSQL and "two different tones" is cross mode. A receive tone with no transmit tone has
    /// no representation on this radio — the nearest thing is TSQL, which also transmits it,
    /// and that is what is written rather than silently dropping the operator's receive tone.
    /// [format §4.6]
    /// </summary>
    private static byte EncodeTones(byte[] record, AnalogChannel analog)
    {
        var tx = analog.TxTone;
        var rx = analog.RxTone;

        void Cross(int mode) =>
            record[Layout.RecCross] = (byte)(mode << 4 | Layout.CrossLowNibble);
        void Dcs(SelectiveCall call) =>
            record[Layout.RecDcs] = (byte)(ToneCodec.EncodeDcs(call)
                ?? throw new Thd75aFormatException(
                    $"Channel '{analog.Name}': {call} is not a code this radio has" +
                    (call.Inverted ? " (it has no inverted-polarity representation at all)." : ".")));

        if (tx.Kind == ToneKind.Dcs && rx.Kind == ToneKind.Dcs)
        {
            if (tx != rx)
                throw new Thd75aFormatException(
                    $"Channel '{analog.Name}' asks for {tx} out and {rx} in. This radio has one " +
                    "DCS byte, so two different codes are not representable.");
            Dcs(tx);
            return Layout.ToneDcs;
        }

        // Asymmetric arrangements all go through cross mode. The plain DCS bit applies both
        // ways, so using it for a code that is only *sent* would silently gate the operator's
        // receive on a code the repeater may never transmit — a channel that looks correct and
        // sounds dead.
        if (tx.Kind == ToneKind.Dcs && rx.Kind == ToneKind.None)
        {
            Dcs(tx);
            Cross(Layout.CrossDcsToNone);
            return Layout.ToneCross;
        }
        if (tx.Kind == ToneKind.Ctcss && rx.Kind == ToneKind.Dcs)
        {
            record[Layout.RecTxTone] = (byte)CtcssIndex(analog, tx);
            Dcs(rx);
            Cross(Layout.CrossToneToDcs);
            return Layout.ToneCross;
        }
        if (tx.Kind == ToneKind.Dcs && rx.Kind == ToneKind.Ctcss)
        {
            Dcs(tx);
            record[Layout.RecRxTone] = (byte)CtcssIndex(analog, rx);
            Cross(Layout.CrossDcsToTone);
            return Layout.ToneCross;
        }
        if (rx.Kind == ToneKind.Dcs)      // receive-only DCS: no cross entry for it
        {
            Dcs(rx);
            return Layout.ToneDcs;
        }

        if (tx.Kind == ToneKind.Ctcss && rx.Kind == ToneKind.Ctcss && tx != rx)
        {
            record[Layout.RecTxTone] = (byte)CtcssIndex(analog, tx);
            record[Layout.RecRxTone] = (byte)CtcssIndex(analog, rx);
            Cross(Layout.CrossToneToTone);
            return Layout.ToneCross;
        }

        if (rx.Kind == ToneKind.Ctcss)
        {
            int index = CtcssIndex(analog, rx);
            record[Layout.RecTxTone] = (byte)index;
            record[Layout.RecRxTone] = (byte)index;
            return Layout.ToneSquelch;
        }

        if (tx.Kind == ToneKind.Ctcss)
        {
            record[Layout.RecTxTone] = (byte)CtcssIndex(analog, tx);
            return Layout.ToneTx;
        }

        return 0;
    }

    private static int CtcssIndex(AnalogChannel analog, SelectiveCall call) =>
        ToneCodec.EncodeCtcss(call)
        ?? throw new Thd75aFormatException(
            $"Channel '{analog.Name}': {call} Hz is not one of this radio's 50 CTCSS tones.");

    /// <summary>Return a slot to the state every unused memory on this radio is in.</summary>
    private static void EraseChannel(byte[] image, int index)
    {
        image.AsSpan(Layout.ChannelOffset(index), Layout.ChannelRecordSize).Fill(Layout.ErasedRecordByte);
        image.AsSpan(Layout.NameOffset(index), Layout.NameLength).Fill(Layout.ErasedNameByte);
        // The group survives an erase on this radio, so only the band byte is cleared.
        image[Layout.MemoryFlagsOffset(index) + Layout.FlagsBandOffset] = Layout.BandEmpty;
    }

    private static void WriteName(byte[] image, int offset, string name)
    {
        var field = image.AsSpan(offset, Layout.NameLength);
        field.Clear();
        var bytes = Encoding.ASCII.GetBytes(name);
        bytes.AsSpan(0, Math.Min(bytes.Length, Layout.NameLength)).CopyTo(field);
    }

    private static void WriteCallsign(byte[] record, int offset, string callsign)
    {
        var field = record.AsSpan(offset, Layout.CallsignLength);
        field.Clear();
        var bytes = Encoding.ASCII.GetBytes(callsign);
        bytes.AsSpan(0, Math.Min(bytes.Length, Layout.CallsignLength)).CopyTo(field);
    }

    /// <summary>
    /// One region is masked: the two live VFO records at <see cref="Layout.VfoBase"/>, which
    /// the radio rewrites itself the moment a codeplug is written.
    ///
    /// Five consecutive reads with the radio idle are byte-identical, so nothing was masked
    /// on read evidence alone — the VFO mask was added only when a full-plug write produced
    /// nine differing bytes there and nowhere else, which is evidence rather than inference.
    /// Its extent is what the radio itself reports: `FO 0` and `FO 1` are these two records
    /// byte for byte, and `FO 2` onwards answer `N`.
    ///
    /// The other regions that move with use — a status log carrying the battery voltage, and
    /// the list of APRS stations heard on the air, both around `0x015000` — need no mask at
    /// all, because they sit inside the 14.2% of the image nothing ever writes. [format §2]
    /// </summary>
    public ImageComparison Compare(ReadOnlyMemory<byte> a, ReadOnlyMemory<byte> b)
    {
        if (a.Length != b.Length)
            return new ImageComparison(false, [$"length {a.Length} vs {b.Length}"]);
        var differences = new List<string>();
        ReadOnlySpan<byte> x = a.Span, y = b.Span;
        for (int i = 0; i < x.Length && differences.Count < 20; i++)
            if (x[i] != y[i] && !Layout.IsVolatile(i))
                differences.Add($"0x{i:X6}: {x[i]:X2} != {y[i]:X2}");
        return differences.Count == 0 ? ImageComparison.Same : new ImageComparison(false, differences);
    }
}
