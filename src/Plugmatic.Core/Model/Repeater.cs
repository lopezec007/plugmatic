namespace Plugmatic.Core.Model;

/// <summary>
/// What a repeater carries. A set, not a choice: the providers report FM, DMR and D-Star as
/// independent flags, and a machine that does two of them is common enough that
/// <see cref="FmAndDmr"/> already existed as a third enum member. Making that structure
/// explicit stops the list growing combinatorially — adding D-Star to a plain enum would have
/// wanted `DStar`, `FmAndDStar`, and a fourth name for the one repeater in the state that does
/// FM and D-Star both.
///
/// Prefer the `Has*` helpers on <see cref="Repeater"/> to bit arithmetic at the call site.
/// </summary>
[Flags]
public enum RepeaterMode
{
    Fm = 1,
    Dmr = 2,
    DStar = 4,
    FmAndDmr = Fm | Dmr,
}
public enum RepeaterService { Ham, Gmrs }

/// <summary>Merged repeater record from the providers. [spec §6.2]</summary>
public sealed class Repeater
{
    public required string Callsign { get; set; }
    public required Frequency Output { get; set; }
    public required Frequency Input { get; set; }
    public RepeaterMode Mode { get; set; } = RepeaterMode.Fm;

    /// <summary>
    /// Why this repeater's <see cref="Input"/> cannot be trusted, or null when it can.
    ///
    /// The input is the one field in this record that decides where the radio *transmits*, and
    /// it is also the least reliable thing the providers carry: RadioID's offset is free text
    /// typed by the repeater's owner, and a Colorado row in every twenty is in the wrong units,
    /// the wrong sign, or simply wrong. A repeater carrying this is still worth reporting —
    /// the operator may know the machine and can add it by hand — but nothing may generate a
    /// transmit-enabled channel from it. [see RepeaterOffset]
    /// </summary>
    public string? InputProblem { get; set; }

    /// <summary>
    /// How <see cref="Input"/> was arrived at, when the source's own value needed interpreting
    /// to be usable — a kHz offset written as MHz, so far. Always surfaced: a silent correction
    /// to a transmit frequency is exactly the kind of help nobody asked for.
    /// </summary>
    public string? InputNote { get; set; }

    public bool HasFm => Mode.HasFlag(RepeaterMode.Fm);
    public bool HasDmr => Mode.HasFlag(RepeaterMode.Dmr);
    public bool HasDStar => Mode.HasFlag(RepeaterMode.DStar);

    /// <summary>
    /// The D-Star module letter for this repeater's output frequency, or null where the band
    /// is not one D-Star assigns a letter to.
    ///
    /// D-Star addresses a repeater by callsign *and port*, and the port is fixed by band:
    /// C on 2 m, B on 70 cm, A on 23 cm. A channel that names the right callsign on the wrong
    /// port does not key the repeater. [thd75a-format.md §6.2]
    /// </summary>
    public char? DStarModule => Output.MHz switch
    {
        >= 144m and < 148m => 'C',
        >= 420m and < 450m => 'B',
        >= 1240m and < 1300m => 'A',
        _ => null,
    };
    public RepeaterService Service { get; set; } = RepeaterService.Ham;
    public SelectiveCall UplinkTone { get; set; } = SelectiveCall.None;
    public SelectiveCall DownlinkTone { get; set; } = SelectiveCall.None;
    public int? ColorCode { get; set; }
    public uint? DmrId { get; set; }
    public double Lat { get; set; }
    public double Lon { get; set; }
    public string? City { get; set; }
    public string? State { get; set; }
    /// <summary>DMR network name when known (BM, RMHAM, ...).</summary>
    public string? Network { get; set; }
    public double DistanceKm { get; set; }
    public List<string> Sources { get; } = [];
    /// <summary>Static talkgroups (BrandMeister): (talkgroup id, timeslot).</summary>
    public List<(uint Talkgroup, int Slot)> StaticTalkgroups { get; } = [];
}

public sealed record RepeaterQueryOptions(bool IncludeGmrs, bool Offline);
