using YamlDotNet.Serialization;

namespace Plugmatic.Core.Model;

public enum TxPermit { Allowed, Inhibited }
/// <summary>
/// Transmit power, ordered low to high — the ordinal is "how much power", and
/// <see cref="RadioCapabilities.NearestPower"/> depends on that ordering.
///
/// `Turbo` is the AnyTone's fourth step above High; `ExtraLow` is the step below Low that
/// radios like the TH-D75A offer. Radios without a step clamp to the nearest they have.
/// Modelled rather than folded together because folding made them indistinguishable on
/// decode, so the encoder could not tell a Turbo record from a correct one and left 25
/// generated channels on Turbo. [d878uv-format.md §3]
///
/// **The ordinal is not a wire value.** Each codec maps to its radio's own encoding
/// explicitly; casting this enum to an int for the wire silently renumbers every level the
/// moment a step is added at either end.
/// </summary>
public enum PowerLevel { ExtraLow, Low, Medium, High, Turbo }
public enum CallType { Private, Group, All }

/// <summary>
/// Modulation. Almost every channel plugmatic has ever generated is FM (wide or narrow, set
/// by <see cref="AnalogChannel.WideBandwidth"/>), but the HF and weak-signal VHF/UHF calling
/// frequencies are not: 14.285 is USB and 10.106 is CW. Programming one of those as FM would
/// put a wideband FM signal into a weak-signal segment, so the mode is modelled and a radio
/// that cannot do it simply does not get the channel. [spec §6.3.7]
/// </summary>
public enum EmissionMode { Fm, Am, Usb, Lsb, Cw }
public enum TimeSlot { TS1 = 1, TS2 = 2 }
public enum AdmitCriterion { Always, ChannelFree, ToneOrColorCode }

/// <summary>Radio-neutral intermediate representation. YAML-serialized as generated.yaml / read.yaml.</summary>
public sealed class Codeplug
{
    public GeneralSettings Settings { get; set; } = new();
    public List<Contact> Contacts { get; set; } = [];
    public List<RxGroupList> RxGroupLists { get; set; } = [];
    public List<Channel> Channels { get; set; } = [];
    public List<Zone> Zones { get; set; } = [];
    public List<ScanList> ScanLists { get; set; } = [];

    /// <summary>
    /// Opaque regions captured at decode time (virtual block address -> raw 4 KiB block),
    /// carried back verbatim on encode. Never serialized to YAML. [format §2 "passthrough"]
    /// </summary>
    [YamlIgnore]
    public Dictionary<uint, byte[]> RawBlocks { get; set; } = [];

    public Channel? FindChannel(string name) => Channels.FirstOrDefault(c => c.Name == name);
    public Contact? FindContact(string name) => Contacts.FirstOrDefault(c => c.Name == name);
}

public sealed class GeneralSettings
{
    /// <summary>The radio's own DMR ID (radio-ID list entry 0).</summary>
    public uint RadioId { get; set; }
    /// <summary>Operator callsign; used as the radio-ID entry name (12 chars max).</summary>
    public string Callsign { get; set; } = "";

    /// <summary>Radio-wide group-call match. Default off — the DM-32UV ships this way.</summary>
    public bool GroupCallMatch { get; set; }
    /// <summary>Radio-wide private-call match. Default off.</summary>
    public bool PrivateCallMatch { get; set; }
}

public sealed class Contact
{
    public string Name { get; set; } = "";
    public CallType Type { get; set; } = CallType.Group;
    public uint DmrId { get; set; }
    /// <summary>See Channel.RawRecord.</summary>
    [YamlIgnore]
    public byte[]? RawRecord { get; set; }
}

public sealed class RxGroupList
{
    public string Name { get; set; } = "";
    /// <summary>Member talkgroup contact names (resolved to DMR IDs at encode).</summary>
    public List<string> ContactNames { get; set; } = [];
    /// <summary>See Channel.RawRecord.</summary>
    [YamlIgnore]
    public byte[]? RawRecord { get; set; }
}

public abstract class Channel
{
    public string Name { get; set; } = "";
    public Frequency RxFrequency { get; set; }
    public Frequency TxFrequency { get; set; }
    public TxPermit TxPermit { get; set; } = TxPermit.Allowed;
    public PowerLevel Power { get; set; } = PowerLevel.High;
    public int SquelchLevel { get; set; } = 3;   // 0-15
    public string? ScanListName { get; set; }
    /// <summary>Original binary record captured at decode; preserves unmodeled bits on re-encode. Not serialized.</summary>
    [YamlIgnore]
    public byte[]? RawRecord { get; set; }

    /// <summary>
    /// Memory slot this channel came from, where the radio numbers channels by position
    /// rather than by an allocation table. Set at decode and honoured at encode so a restore
    /// keeps the operator's channel numbering — a UV-5R with channels at 40-46 and 50-55 must
    /// not come back compacted into 0-12. Null on generated channels, which are placed in
    /// order. Not serialized. [uv5r-format.md §2]
    /// </summary>
    [YamlIgnore]
    public int? MemoryIndex { get; set; }
}

public sealed class AnalogChannel : Channel
{
    public bool WideBandwidth { get; set; } = true;   // true = 25 kHz (FM only)
    /// <summary>Modulation; FM unless stated. Decoders leave this at FM — no format we
    /// support today stores anything else, so a round trip is unaffected.</summary>
    public EmissionMode Mode { get; set; } = EmissionMode.Fm;
    public SelectiveCall RxTone { get; set; } = SelectiveCall.None;
    public SelectiveCall TxTone { get; set; } = SelectiveCall.None;
    public AdmitCriterion Admit { get; set; } = AdmitCriterion.Always;
}

/// <summary>
/// A D-Star (DV) channel. Digital voice, but nothing like DMR: there is no colour code, no
/// timeslot and no talkgroup. A D-Star channel is addressed by *callsign*, and the three
/// callsign fields are what make it work.
///
/// The radio sends <see cref="UrCall"/> as the destination — `CQCQCQ` for an ordinary call —
/// and keys the repeater named by <see cref="Rpt1Call"/>. Both are eight characters: a
/// callsign left-aligned in the first seven, and a **module letter in the eighth** which
/// selects the repeater's band (C on 2 m, B on 70 cm, A on 23 cm). `Rpt2Call` is the same
/// callsign with `G` in the eighth position, which routes the call out through the repeater's
/// gateway to the network; without it the contact stays local to that one machine.
///
/// The module letter is not decoration. `W0QEY  B` and `W0QEY  C` are different repeaters on
/// different bands, and a channel carrying the wrong one keys nothing at all — which is why
/// <see cref="Repeater.DStarModule"/> derives it from the output frequency rather than
/// letting a caller pass a letter in. [thd75a-format.md §6]
/// </summary>
public sealed class DStarChannel : Channel
{
    /// <summary>Destination callsign; `CQCQCQ` for a normal call.</summary>
    public string UrCall { get; set; } = "CQCQCQ";
    /// <summary>Repeater callsign + module letter, or `DIRECT` for simplex.</summary>
    public string Rpt1Call { get; set; } = "DIRECT";
    /// <summary>Gateway callsign (repeater callsign + `G`), or `DIRECT` for simplex.</summary>
    public string Rpt2Call { get; set; } = "DIRECT";

    /// <summary>Simplex DV, which is what `DIRECT` in both repeater fields means.</summary>
    public bool IsDirect => Rpt1Call is "DIRECT" && Rpt2Call is "DIRECT";

    /// <summary>
    /// The eight-character wire form: callsign in the first seven, module letter eighth.
    /// `DIRECT` is a literal the radio understands and is passed through unpadded.
    /// </summary>
    public static string Address(string callsign, char module) =>
        callsign.Length > 7 ? callsign[..7] + module : callsign.PadRight(7) + module;
}

public sealed class DigitalChannel : Channel
{
    public int ColorCode { get; set; }                // 0-15
    public TimeSlot TimeSlot { get; set; } = TimeSlot.TS1;
    /// <summary>TX talkgroup (contact name); null = none.</summary>
    public string? TxContactName { get; set; }
    public string? RxGroupListName { get; set; }
    public AdmitCriterion Admit { get; set; } = AdmitCriterion.ToneOrColorCode;
}

public sealed class Zone
{
    public string Name { get; set; } = "";
    public List<string> ChannelNames { get; set; } = [];

    /// <summary>
    /// Zone is present but not offered in the radio's zone selector. Modelled so a restore
    /// preserves it and a generated plug shows every zone it defines — the flag lives in a
    /// per-slot bitmap that outlives a codeplug replacement, so leaving it alone would hide
    /// whichever new zone inherited a hidden slot. [d878uv-format.md §4]
    /// </summary>
    public bool Hidden { get; set; }
    /// <summary>See Channel.RawRecord.</summary>
    [YamlIgnore]
    public byte[]? RawRecord { get; set; }
}

public sealed class ScanList
{
    /// <summary>Member marker for the radio's "current channel" slot.</summary>
    public const string CurrentChannelMarker = "@current";

    public string Name { get; set; } = "";
    public List<string> ChannelNames { get; set; } = [];
    /// <summary>See Channel.RawRecord.</summary>
    [YamlIgnore]
    public byte[]? RawRecord { get; set; }
}
