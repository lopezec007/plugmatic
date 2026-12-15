namespace Plugmatic.Core.Model;

public sealed record BandRange(Frequency Lower, Frequency Upper)
{
    public bool Contains(Frequency f) => f.Hz >= Lower.Hz && f.Hz <= Upper.Hz;
}

/// <summary>One of a radio's transmit power steps and its nominal output in watts.</summary>
public sealed record TxPowerStep(PowerLevel Level, decimal Watts);

/// <summary>
/// A transmit-range modification that exists on **one operator's unit**, not on the model.
///
/// Kept separate from <see cref="RadioCapabilities.TxBands"/> for a reason worth stating: the
/// declared bands are what a radio does as it left the factory, they are what a generated plug
/// is judged against, and they are checked by the conformance suite. A modified unit is a
/// per-unit fact the operator asserts, exactly like the GMRS licence acknowledgment — so it is
/// stored in that operator's config, applied on top of the model's capabilities at build time,
/// and never written into the model's own claim. A stock TH-D75A must not inherit somebody
/// else's soldering.
/// </summary>
/// <param name="Name">Short name, e.g. "extended transmit (MARS/CAP)".</param>
/// <param name="TxBands">What the modified unit transmits on. Replaces, not widens.</param>
/// <param name="Reference">Where the procedure is documented.</param>
/// <param name="Caveat">
/// What the operator takes on by enabling it, printed whenever it is in force. Not boilerplate:
/// on a radio that cannot set power per channel, this is the only place the 0.5 W GMRS
/// interstitial limit gets said at all.
/// </param>
public sealed record ExtendedTransmit(
    string Name,
    IReadOnlyList<BandRange> TxBands,
    string Reference,
    string Caveat);

/// <summary>Per-radio limits consumed by the builder and validator. [spec §6.4]</summary>
public sealed record RadioCapabilities(
    string Model,
    int MaxChannels, int MaxZones, int MaxChannelsPerZone,
    int MaxContacts, int MaxGroupLists, int MaxContactsPerGroupList,
    int MaxScanLists, int MaxChannelsPerScanList,
    int MaxNameLength,
    IReadOnlyList<BandRange> TxBands)
{
    public bool InBand(Frequency f) => TxBands.Any(b => b.Contains(f));

    /// <summary>
    /// A transmit-range modification this **model** is known to accept, carried as a
    /// description so the builder and the channel checker can name it. It is never a claim
    /// that anybody performed it: the only thing that says where this radio transmits is
    /// <see cref="TxBands"/>, and only an operator's own declaration rewrites those.
    ///
    /// It is here because the alternative is a dead end. "GMRS is receive-only: 462/467 MHz
    /// is outside 144-148, 222-225, 430-450" is true, and leaves the operator nowhere to go
    /// on a radio whose answer is a documented hardware modification and one command.
    /// </summary>
    public ExtendedTransmit? AvailableExtendedTransmit { get; init; }

    /// <summary>
    /// True where this radio cannot transmit on `f` as it stands, but the modification it
    /// describes would reach it. The two halves both matter: a frequency already in band
    /// needs no advice, and a frequency the modification does not reach must not be offered
    /// one that would not work.
    /// </summary>
    public bool ModificationWouldReach(Frequency f) =>
        !InBand(f) && AvailableExtendedTransmit is { } mod && mod.TxBands.Any(b => b.Contains(f));

    /// <summary>
    /// What the radio can tune to receive. Defaults to the transmit bands, which is the
    /// honest answer until a model's wider receive coverage is actually documented — every
    /// radio here receives at least where it transmits.
    /// </summary>
    public IReadOnlyList<BandRange> RxBands { get; init; } = [];

    public bool CanReceive(Frequency f) =>
        (RxBands.Count > 0 ? RxBands : TxBands).Any(b => b.Contains(f));

    /// <summary>Human-readable band list for error text: "136-174, 400-480 MHz".</summary>
    public string BandSummary(IReadOnlyList<BandRange> bands) =>
        string.Join(", ", bands.Select(b => $"{b.Lower.MHz:0.###}-{b.Upper.MHz:0.###}")) + " MHz";

    public string TxBandSummary => BandSummary(TxBands);
    public string RxBandSummary => BandSummary(RxBands.Count > 0 ? RxBands : TxBands);

    /// <summary>
    /// False where the radio's format has no representation for an inverted DCS code. The
    /// UV-5R stores DCS as a one-based table index with no polarity bit anywhere we have
    /// seen, so a channel asking for D023I cannot be programmed rather than programmed
    /// wrong. [uv5r-format.md §2.1]
    /// </summary>
    public bool SupportsInvertedDcs { get; init; } = true;

    /// <summary>
    /// False on analog-only radios. The builder emits no DMR channels, contacts or group
    /// lists for them — a UV-5R has no digital mode at all, so generating them would
    /// produce a plug it cannot represent.
    /// </summary>
    public bool SupportsDigital { get; init; } = true;

    /// <summary>
    /// False on radios with no D-Star. Separate from <see cref="SupportsDigital"/>, which
    /// means DMR here: the two digital modes share nothing at all — DMR channels carry a
    /// colour code, a timeslot and a talkgroup, D-Star channels carry three callsigns — and a
    /// radio commonly has one and not the other. The TH-D75A does D-Star and no DMR; every
    /// other radio in this project is the other way round.
    /// </summary>
    public bool SupportsDStar { get; init; }

    /// <summary>
    /// True where a zone stores its members as an ordered list the operator controls.
    ///
    /// False on the TH-D75A, where a "zone" is the radio's memory group and membership is a
    /// **per-channel index**, not a list — so a group's members are always in memory order and
    /// there is nowhere to record any other order. Comparing member *order* on such a radio
    /// tests something the format cannot express; comparing the member *set* still means
    /// exactly what it should. [thd75a-format.md §3.3]
    /// </summary>
    public bool ZoneMembersAreOrdered { get; init; } = true;

    /// <summary>
    /// True where the radio has its own permanent weather channels, outside the codeplug and
    /// receive-only by construction.
    ///
    /// The TH-D75A does: a fixed `Weather` group sitting past the 30 user groups, which the
    /// operator cannot reassign and which never transmits. plugmatic generates **no NOAA
    /// channels and no NOAA zone** for such a radio, and this is the better answer rather than
    /// merely a tidier one — that radio has no transmit-inhibit field
    /// (<see cref="SupportsTransmitInhibit"/>), so a generated NOAA memory on a unit with the
    /// extended-transmit modification would be a weather channel the operator could key. Not
    /// generating it removes the hazard instead of describing it.
    ///
    /// Channels on NOAA frequencies are skipped from an operator's own channel file too, for
    /// the same reason and with a note pointing at the radio's own group. [thd75a-format.md §4.9]
    /// </summary>
    public bool HasBuiltInWeatherChannels { get; init; }

    /// <summary>
    /// True where a memory channel can be marked receive-only in the codeplug.
    ///
    /// False on the TH-D75A, whose 40-byte memory record has no transmit-inhibit field: the
    /// record is fully accounted for without one, the radio's own `ME` report has no field that
    /// varies with it, and CHIRP's driver for this model offers no `off` duplex — its
    /// convention for exactly this. On that radio a memory always transmits, and what stops it
    /// is the hardware's band limits rather than anything a codeplug says.
    ///
    /// The consequence is I4. NOAA weather channels are receive-only unconditionally, and on a
    /// stock TH-D75A that is satisfied by accident — 162 MHz is outside its transmit range. It
    /// stops being satisfied on a unit with the extended-transmit modification, which reaches
    /// 136-174 MHz. plugmatic still marks the channels inhibited in the IR, because that is
    /// what they are; it cannot make the radio agree, and says so rather than letting a green
    /// validator imply otherwise. [thd75a-format.md §4.8]
    /// </summary>
    public bool SupportsTransmitInhibit { get; init; } = true;

    /// <summary>
    /// True where the radio stores transmit power **per memory channel**. False on the
    /// TH-D75A, whose power is a per-band setting reached with the PWR key and is not part of
    /// a memory record at all — the 40-byte record is fully accounted for without it, the
    /// radio's own `ME`/`FO` reports have no such field, and `PC <band>` reports it per band.
    ///
    /// This matters beyond the codec. <see cref="PowerSteps"/> exists so a *channel* can be
    /// given a power, and the D9 rule capping the 467 MHz GMRS interstitials at their 0.5 W
    /// class is enforced by choosing a step per channel. On a radio where power is not part of
    /// a channel, that cap cannot be programmed — the operator sets power with a key, and no
    /// codeplug can constrain it. Say so out loud rather than letting a validator pass imply a
    /// guarantee the format cannot provide. [thd75a-format.md §4.3, docs/deviations.md]
    /// </summary>
    public bool PowerIsPerChannel { get; init; } = true;

    /// <summary>
    /// True where the radio has no scan lists because it does not need them: a scan covers
    /// the zone the operator is in, every member of it, in zone order. The zone is the scan
    /// list. `MaxScanLists` of 0 cannot say this on its own — it is also what a radio
    /// declares when it has a scan-list section plugmatic does not model yet, and the two
    /// deserve different sentences in a build's notes. [dm32uv-rf-format.md §0]
    /// </summary>
    public bool ScansWholeZone { get; init; }

    /// <summary>
    /// The transmit power steps this radio actually has, with their nominal output.
    ///
    /// **Required, and deliberately without a default.** There used to be one — a four-step
    /// 1/2.5/5/7 W table — and it was a trap of exactly the kind this project keeps finding:
    /// a plausible set of numbers, written in the same voice as a measured one, that any new
    /// radio would inherit in silence. A two-step radio would have claimed four steps and
    /// invented wattages for all of them, and nothing in the suite could have noticed, because
    /// encode and decode would have agreed with each other the whole way. The HA1G has two
    /// steps; the DM-32UV has three; the AnyTone has four. There is no sensible default.
    ///
    /// Both the **step list** and the **wattages** have to be established per radio and
    /// recorded with their source in that radio's format doc. The step list is checkable on the
    /// radio's own display and should be anchored like any other lookup. The wattages are
    /// approximate manufacturer figures, used only to choose *between* a radio's own steps —
    /// never as a claim about what it actually radiates — but a wrong one still picks the wrong
    /// step, which is how a 0.5 W GMRS interstitial ends up transmitting at 5 W.
    /// </summary>
    public required IReadOnlyList<TxPowerStep> PowerSteps { get; init; }

    /// <summary>
    /// Display width for **group-list and scan-list** names, which is not always the channel
    /// name width. Required, and for the same reason `PowerSteps` is: this was a hardcoded
    /// `11` in the validator, applied to every radio regardless of format. It came from the
    /// first radio supported and then rejected the AnyTone's own factory group list,
    /// `Group List 1`, whose name field that radio's format doc documents as 16 characters.
    /// A per-radio limit written as a constant is a per-radio limit that is wrong for every
    /// radio but one.
    /// </summary>
    public required int MaxListNameLength { get; init; }

    public IReadOnlyList<PowerLevel> PowerLevels => [.. PowerSteps.Select(s => s.Level)];

    /// <summary>Highest supported level not above `wanted`, falling back to the lowest there is.</summary>
    public PowerLevel NearestPower(PowerLevel wanted)
    {
        PowerLevel best = PowerLevels[0];
        bool found = false;
        foreach (var level in PowerLevels)
        {
            if (level > wanted) continue;
            if (!found || level > best) { best = level; found = true; }
        }
        if (found) return best;
        foreach (var level in PowerLevels) if (level < best) best = level;
        return best;
    }

    /// <summary>
    /// The step whose nominal output is closest to `watts`. Deliberately *closest*, not
    /// lowest: a radio offering 0.5 W and 0.05 W should pick 0.5 W for a 0.5 W channel, not
    /// the smallest thing it has. On radios whose minimum is above the target it comes out as
    /// the lowest step, which is the right answer there too.
    /// </summary>
    public PowerLevel PowerNearestWatts(decimal watts)
    {
        var best = PowerSteps[0];
        foreach (var step in PowerSteps)
            if (Math.Abs(step.Watts - watts) < Math.Abs(best.Watts - watts)) best = step;
        return best.Level;
    }

    /// <summary>True when the radio has no zone concept at all (`MaxZones` of 0).</summary>
    public bool HasZones => MaxZones > 0;

    /// <summary>
    /// Modulations this radio can be programmed for. FM only by default, which is what every
    /// radio supported so far actually does — an HF or all-mode radio declares more. A
    /// standard channel whose mode is not here is not generated for this radio rather than
    /// being quietly turned into an FM channel on a weak-signal frequency.
    /// </summary>
    public IReadOnlyList<EmissionMode> Modes { get; init; } = [EmissionMode.Fm];

    public bool SupportsMode(EmissionMode mode) => Modes.Contains(mode);

    /// <summary>Can this radio be programmed to transmit here, in this mode, at all?</summary>
    public bool CanTransmit(Frequency f, EmissionMode mode) => InBand(f) && SupportsMode(mode);
}
