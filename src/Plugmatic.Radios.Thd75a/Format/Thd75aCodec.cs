using System.Buffers.Binary;
using System.Text;
using Plugmatic.Core.Model;

namespace Plugmatic.Radios.Thd75a.Format;

public sealed class Thd75aFormatException(string message) : Exception(message);

/// <summary>
/// Kenwood TH-D75A codec, per docs/formats/thd75a-format.md.
///
/// **Decode only.** <see cref="Encode"/> throws: the write protocol has never been captured,
/// so an encoded image has nowhere to go, and a codec that can produce bytes nobody can check
/// is a liability rather than a feature. `plugmatic build --radio thd75a` works — it needs only
/// the capabilities below — and `plugmatic dev decode` reads a real image. [format §7]
/// </summary>
public sealed class Thd75aCodec : IRadioCodec
{
    public static readonly Thd75aCodec Instance = new();

    public int ImageSize => Layout.ImageSize;

    /// <summary>
    /// False: <see cref="Encode"/> throws. There is no captured write protocol to send an
    /// encoded image to, so building one would produce bytes nobody could check against a
    /// radio. See <see cref="Encode"/>.
    /// </summary>
    public bool CanEncode => false;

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
                zones[group] = zone = new Zone { Name = ReadName(span, Layout.GroupNameOffset(group)) };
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
                WideBandwidth = mode != Layout.ModeNfm,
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
                // The only mode where the two bytes are allowed to differ, and therefore the
                // only one that can say which byte is transmit.
                analog.TxTone = ToneCodec.DecodeCtcss(record[Layout.RecTxTone]);
                analog.RxTone = ToneCodec.DecodeCtcss(record[Layout.RecRxTone]);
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

    public byte[] Encode(Codeplug ir, ReadOnlyMemory<byte>? baseImage = null) =>
        throw new Thd75aFormatException(
            "Encoding for the TH-D75A is not implemented. The write side of this radio's " +
            "protocol has never been captured, so there is nothing to send an encoded image " +
            "to and no way to check one. Reading, decoding and `plugmatic build` all work. " +
            "[thd75a-format.md §7]");

    /// <summary>
    /// Nothing is masked: five consecutive reads of this unit, taken back to back with the
    /// radio idle, came back byte-identical.
    ///
    /// That is a weaker statement than "nothing changes", and the gap is known rather than
    /// hypothetical. Comparing against a read from 25 minutes earlier, with the radio in use
    /// in between, moves 211 bytes in three places: the current VFO state, a status log
    /// carrying the battery voltage, and a list of APRS stations heard on the air. Those move
    /// when the radio is *used*, which is exactly why back-to-back reads do not see them.
    ///
    /// They are documented rather than masked. Nothing plugmatic models lives in them, and a
    /// mask drawn around three regions inferred from one 25-minute diff would hide a real
    /// difference later — which is the more expensive mistake. [format §2]
    /// </summary>
    public ImageComparison Compare(ReadOnlyMemory<byte> a, ReadOnlyMemory<byte> b)
    {
        if (a.Length != b.Length)
            return new ImageComparison(false, [$"length {a.Length} vs {b.Length}"]);
        var differences = new List<string>();
        ReadOnlySpan<byte> x = a.Span, y = b.Span;
        for (int i = 0; i < x.Length && differences.Count < 20; i++)
            if (x[i] != y[i])
                differences.Add($"0x{i:X6}: {x[i]:X2} != {y[i]:X2}");
        return differences.Count == 0 ? ImageComparison.Same : new ImageComparison(false, differences);
    }
}
