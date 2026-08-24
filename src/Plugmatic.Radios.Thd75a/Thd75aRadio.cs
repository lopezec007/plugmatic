using Plugmatic.Core.Model;
using Plugmatic.Radios.Thd75a.Format;
using Plugmatic.Radios.Thd75a.Protocol;

namespace Plugmatic.Radios.Thd75a;

/// <summary>
/// Kenwood TH-D75A: a 1,000-memory tri-band (144 / 222 / 430 MHz) D-Star and APRS handheld
/// with general-coverage receive from 100 kHz.
///
/// Several firsts for this project. It is the first radio with **D-Star** and the first with
/// no DMR at all, which is why <see cref="Core.Model.RadioCapabilities.SupportsDStar"/> is a
/// separate capability rather than a reuse of the DMR one. It is the first **tri-band** radio,
/// and the first whose receive coverage is most of the spectrum below UHF rather than a pair
/// of ham bands. It is also the first that does **not store transmit power per channel** — see
/// <see cref="PostWriteNote"/>.
///
/// Protocol and format both come from a capture of the wire between CHIRP and this radio,
/// taken on Linux with strace on the serial fd, cross-checked against the radio's own
/// line-oriented `ME` command, which reports each memory as the radio itself understands it.
/// CHIRP is GPL-3.0 and was not read for code — it was run, and the facts were taken from the
/// bytes. [spec §3.2, D5]
///
/// **Read-only for now.** `SupportsWrite` is false because the capture is of a download.
/// Reading, decoding and building all work.
/// </summary>
public sealed class Thd75aRadio : IRadioDefinition
{
    public static readonly Thd75aRadio Instance = new();

    public string Model => "thd75a";
    public string DisplayName => "Kenwood TH-D75A";
    public IRadioCodec Codec => Thd75aCodec.Instance;
    public IRadioProtocol CreateProtocol() => new Thd75aProtocol();

    /// <summary>
    /// `ID` answers `TH-D75` on both the A and E market models — the suffix is not in the
    /// reply. `TY` distinguishes them (`K` is the Americas model, which is what this unit
    /// reports), and the protocol layer reads it into the transfer log. Only `TH-D75` is
    /// claimed here because the bands this codec declares are the A model's.
    /// [thd75a-protocol.md §2]
    /// </summary>
    public IReadOnlyList<string> IdentifiesAs { get; } = ["TH-D75"];

    /// <summary>
    /// The radio's own USB-C interface — no programming cable, no serial adapter, no chip
    /// shared with half the other radios here. `2166:9023` is JVCKENWOOD's TH-D75, so unlike
    /// the CH340 cables this is an actual identification rather than a hint.
    /// </summary>
    public IReadOnlyList<string> KnownUsbIds { get; } = ["2166:9023"];

    /// <summary>
    /// Nominal only. This is native USB-C CDC-ACM: the radio *is* the USB device and there is
    /// no UART anywhere, so the line rate is never carried on a wire and any value works. The
    /// vendor tooling opens at 9600 to identify and switches to 57600 for the clone transfer;
    /// reading the whole image at 9600 throughout produces a byte-identical result, which is
    /// what makes the switch cosmetic rather than protocol. [thd75a-protocol.md §1]
    /// </summary>
    public int BaudRate => 9600;

    /// <summary>Both lines asserted, as the vendor tooling sets them. [thd75a-protocol.md §1]</summary>
    public bool DtrOnOpen => true;
    public bool RtsOnOpen => true;

    /// <summary>
    /// True. Ending a session drops and re-creates the radio's USB device, so `/dev/ttyACM0`
    /// vanishes for a second or two and the next command has nothing to open.
    ///
    /// Established by running eight reads back to back: the first succeeded and seven failed
    /// with "No serial ports found" — not a handshake error, no port at all. The USB device
    /// number climbs by one per session (014 through 022 over a morning's work), which is the
    /// device re-registering rather than a link that went quiet. Same behaviour as the AnyTone
    /// and the same fix: wait for the node to come back rather than report a missing radio.
    /// [thd75a-protocol.md §5.1]
    /// </summary>
    public bool ReEnumeratesAfterSession => true;

    /// <summary>
    /// Transmit power on this radio is **per band, not per channel**, and no codeplug can set
    /// it. Worth saying every time, because the failure is silent and specifically dangerous
    /// on GMRS: on every other radio here plugmatic caps the 467 MHz interstitials at the step
    /// nearest their 0.5 W class, and on this one it cannot — there is no power field in a
    /// memory record to cap. [thd75a-format.md §4.3]
    /// </summary>
    public string? PostWriteNote =>
        "Note: the TH-D75A stores transmit power per *band*, not per memory channel — it is\n" +
        "the PWR key, not part of a codeplug. plugmatic cannot set it, and on this radio it\n" +
        "cannot enforce the usual 0.5 W cap on the 467 MHz GMRS interstitials (FRS 8-14)\n" +
        "either. If you transmit on those, set the band to L or EL by hand first.";

    /// <summary>
    /// The extended-transmit ("MARS/CAP") modification. A **hardware** change — resistor `R2`
    /// is removed from the main board — so it is a fact about one unit and never about the
    /// model. That is why it lives here as a *description* and is switched on per operator in
    /// config, rather than being folded into the declared transmit bands: a stock TH-D75A must
    /// not inherit somebody else's soldering.
    ///
    /// After it the radio transmits 136-174, 216-235 and 410-470 MHz, which brings GMRS, MURS
    /// and the marine band inside its transmit range.
    /// </summary>
    public ExtendedTransmit? ExtendedTransmit { get; } = new(
        Name: "extended transmit (MARS/CAP), resistor R2 removed",
        TxBands:
        [
            new BandRange(Frequency.FromMHz(136m), Frequency.FromMHz(174m)),
            new BandRange(Frequency.FromMHz(216m), Frequency.FromMHz(235m)),
            new BandRange(Frequency.FromMHz(410m), Frequency.FromMHz(470m)),
        ],
        Reference: "https://www.worldwidedx.com/threads/kenwood-th-d74-th-d75-extended-transmit-mod.221843/",
        Caveat:
        "  Transmitting outside the amateur bands needs the licence for the service in\n" +
        "  question, and this radio is not type-accepted for most of them.\n" +
        "  **GMRS power is yours to manage.** GMRS 1-7 (462 MHz) are a 5 W class and\n" +
        "  FRS 8-14 (467 MHz) are rated 0.5 W. This radio keeps power per band rather than\n" +
        "  per channel, so no codeplug can cap it — set the band to L (0.5 W) or EL (0.05 W)\n" +
        "  by hand before transmitting on those. H is 5 W and M is 2 W.");

    /// <summary>
    /// False, and for one reason only: the protocol was captured from a download, so framing,
    /// block sequence, acknowledgements and teardown are all pinned and nothing whatever is
    /// known about how a write frame is shaped.
    ///
    /// The codec side is no longer the blocker — seven display readings taken 2026-08-24 pin
    /// both tone tables at each end, which byte is transmit, and the power steps.
    /// </summary>
    public bool SupportsWrite => false;

    public string? WriteBlockedReason =>
        "The TH-D75A write protocol has not been captured — only a download has. Sending an " +
        "invented write frame to a radio is how this project destroyed an operator's codeplug " +
        "twice on the AnyTone, so plugmatic will not guess at one. `plugmatic read`, " +
        "`plugmatic dev decode` and `plugmatic build --radio thd75a` all work today. " +
        "[thd75a-protocol.md §6]";
}
