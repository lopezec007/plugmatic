namespace Plugmatic.Core.Build;

/// <summary>
/// The YAML surface of a user channel file. Every field is nullable so that "absent" stays
/// distinguishable from "explicitly set to the default" — the difference decides whether a
/// missing required field is an error or a default is applied.
///
/// Frequencies are strings rather than decimals on purpose: it keeps 462.5625 exact, and it
/// lets a unit suffix ("600 kHz") and a bad value ("one-forty-six") both be reported with the
/// text the operator actually typed.
/// </summary>
public sealed class UserChannelSpec
{
    public string? Name { get; set; }

    /// <summary>
    /// Name to use on radios whose display is too narrow for `name`. Without it, a channel
    /// called "Home Simplex" is simply an error on a 7-character UV-5R rather than being
    /// silently cut to "Home Si".
    /// </summary>
    public string? ShortName { get; set; }

    public string? Rx { get; set; }
    public string? Tx { get; set; }
    /// <summary>Signed shift from RX to TX ("-0.600", "+5 MHz", "600 kHz"). Default 0.</summary>
    public string? Offset { get; set; }

    public UserTonePair? Tone { get; set; }
    /// <summary>Shorthand for `tone.rx`, self-describing: "100.0", "D023N", "none".</summary>
    public string? RxTone { get; set; }
    /// <summary>Shorthand for `tone.tx`.</summary>
    public string? TxTone { get; set; }

    public UserDmrSpec? Dmr { get; set; }

    public string? Power { get; set; }
    public bool? TxEnabled { get; set; }
    public string? Bandwidth { get; set; }
    /// <summary>fm (default) | am | usb | lsb | cw. Analog channels only.</summary>
    public string? Modulation { get; set; }
    public int? Squelch { get; set; }
    public string? Admit { get; set; }

    public List<string>? Radios { get; set; }
    public string? Zone { get; set; }
}

public sealed class UserTonePair
{
    public UserToneSpec? Rx { get; set; }
    public UserToneSpec? Tx { get; set; }
}

public sealed class UserToneSpec
{
    /// <summary>ctcss | dcs | none</summary>
    public string? Type { get; set; }
    public string? Tone { get; set; }
    /// <summary>normal (default) | inverted. DCS only.</summary>
    public string? Polarity { get; set; }
}

public sealed class UserDmrSpec
{
    public int? ColorCode { get; set; }
    public int? TimeSlot { get; set; }
    public UserTalkgroupSpec? Talkgroup { get; set; }
    /// <summary>
    /// Which group list the channel listens to. Absent means the generated "RX All" list,
    /// which is what makes the channel hear the profile's talkgroups rather than only the
    /// one it transmits on.
    /// </summary>
    public string? RxGroupList { get; set; }
}

public sealed class UserTalkgroupSpec
{
    public string? Name { get; set; }
    public uint? Id { get; set; }
    /// <summary>group (default) | private. Parrot-style test talkgroups are private calls.</summary>
    public string? Type { get; set; }
}

/// <summary>Root of a user channel file.</summary>
public sealed class UserChannelFile
{
    public List<UserChannelSpec> Channels { get; set; } = [];
}
