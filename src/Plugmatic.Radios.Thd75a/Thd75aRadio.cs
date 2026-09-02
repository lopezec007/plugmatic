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
/// The **read** side comes from a capture of the wire between CHIRP and this radio, taken on
/// Linux with strace on the serial fd. The **write** side comes from a USBPcap capture of
/// Kenwood's own MCP-D75, which was necessary because CHIRP cannot write to this radio at all.
/// Both were cross-checked against the radio's own line-oriented `ME` command, which reports
/// each memory as the radio itself understands it — a second source that caught a tone-squelch
/// bug worth thirteen channels. Neither tool was read for code; they were run, and the facts
/// were taken from the bytes. [spec §3.2, D5]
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
    /// True, for a different reason than the AnyTone's. Reads and writes share a session here
    /// perfectly well — the vendor tool reads the validity header and then writes, all inside
    /// one `0M PROGRAM` session. What cannot be shared is a *phase*: read, write and verify
    /// each end with a session terminator (`E` or `F`), and this radio drops its USB device
    /// immediately afterwards. Each phase therefore has to reopen the port and wait the
    /// re-enumeration out. [thd75a-protocol.md §5.1, §7.4]
    /// </summary>
    public bool SeparateReadWriteSessions => true;

    /// <summary>
    /// Where the procedure for the extended-transmit modification is written up. Cited twice —
    /// by <see cref="ExtendedTransmit"/> and by the note printed after a write — so it lives in
    /// one place rather than being copied and going stale in one of them.
    /// </summary>
    private const string ExtendedTxReference =
        "https://www.worldwidedx.com/threads/kenwood-th-d74-th-d75-extended-transmit-mod.221843/";

    /// <summary>
    /// Two things this radio's memory record cannot hold, both of which plugmatic normally
    /// enforces and here can only report — and one thing the radio itself cannot do until its
    /// hardware is modified.
    ///
    /// **Receive-only** does not exist as a field, so a channel plugmatic marks as
    /// non-transmitting is programmed as an ordinary one. The case that would have mattered
    /// most — NOAA weather, receive-only under I4 — is closed a better way: this radio has its
    /// own permanent weather group that cannot transmit, so plugmatic generates no weather
    /// memories at all (see <see cref="Core.Model.RadioCapabilities.HasBuiltInWeatherChannels"/>).
    /// What remains is an operator's own receive-only channel, which the radio cannot honour.
    ///
    /// **Power** is per band, not per channel — the PWR key — so the usual 0.5 W cap on the
    /// 467 MHz GMRS interstitials cannot be programmed.
    ///
    /// **GMRS transmit** is the third, and it is the HA1G's situation rather than a format gap:
    /// a per-unit fact that no codeplug can carry either way. A stock radio has no transmitter
    /// at 462/467 MHz, so plugmatic writes its GMRS memories receive-only; a unit with the
    /// extended-transmit modification does, and plugmatic has no way to tell which one is on
    /// the cable. So it says what the modification is, links the procedure, and names the one
    /// command that declares it — rather than leaving the operator with a radio that "cannot"
    /// do something their radio may well do. [thd75a-format.md §4.3, §4.8, §4.9]
    /// </summary>
    public string? PostWriteNote =>
        "Note: two limits plugmatic normally enforces are not enforceable on this radio,\n" +
        "because its memory records have nowhere to put them.\n" +
        "\n" +
        "  * **No channel can be marked receive-only.** If you keep a listen-only channel in\n" +
        "    your own channel file, this radio will let you transmit on it. Weather is not\n" +
        "    affected: plugmatic writes no NOAA memories here, because the radio's own\n" +
        "    permanent WX group is receive-only and always present — use that.\n" +
        "  * **Power is per band, not per channel** — the PWR key. The 0.5 W cap on the\n" +
        "    467 MHz GMRS interstitials (FRS 8-14) cannot be programmed; set the band to L or\n" +
        "    EL by hand before transmitting on those.\n" +
        "\n" +
        "Also: **whether this radio transmits on GMRS is a hardware modification, not a\n" +
        "codeplug field.** A stock TH-D75A transmits on 144-148 / 222-225 / 430-450 MHz only,\n" +
        "so plugmatic writes its GMRS memories receive-only — the radio hears them and cannot\n" +
        "key them. Removing resistor R2 (the MARS/CAP extended-transmit mod) opens\n" +
        "136-174 / 216-235 / 410-470 MHz and brings GMRS into range:\n" +
        $"{ExtendedTxReference}\n" +
        "That is a change to *your* unit, never to the model, so plugmatic does not assume it.\n" +
        "If you have done it, declare it once and rebuild:\n" +
        "\n" +
        // On its own line and unwrapped, because a command broken across two lines is a
        // command that fails when it is pasted.
        "    plugmatic config extended-tx enable --radio thd75a\n" +
        "\n" +
        "GMRS memories then come out transmit-enabled, subject to `plugmatic config gmrs-tx`\n" +
        "and to the power warning above.";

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
        Reference: ExtendedTxReference,
        Caveat:
        "  Transmitting outside the amateur bands needs the licence for the service in\n" +
        "  question, and this radio is not type-accepted for most of them.\n" +
        "  **GMRS power is yours to manage.** GMRS 1-7 (462 MHz) are a 5 W class and\n" +
        "  FRS 8-14 (467 MHz) are rated 0.5 W. This radio keeps power per band rather than\n" +
        "  per channel, so no codeplug can cap it — set the band to L (0.5 W) or EL (0.05 W)\n" +
        "  by hand before transmitting on those. H is 5 W and M is 2 W.");

    /// <summary>
    /// True as of 2026-08-24. The ladder is complete.
    ///
    /// The write protocol comes from a USBPcap capture of **Kenwood's own MCP-D75**, which was
    /// necessary because CHIRP cannot write to this radio at all. plugmatic reproduces that
    /// capture frame for frame — 1,680 frames over the eight ranges the vendor tool is willing
    /// to write, asserted against the capture in the test suite — including the transaction
    /// around the validity header that makes an interrupted write detectable rather than
    /// plausible.
    ///
    /// Evidence behind the flag: seven display readings pinning both tone tables at each end,
    /// which byte is transmit, and the power steps; a re-encode of a real image that is
    /// **byte-identical**; a no-op writeback verified byte-identical on the radio; and six
    /// diagnostic channels written into empty slots and read back through the radio's *own*
    /// `ME` reports — both tone tables at both ends, a cross-tone pair, and a D-Star address
    /// with its interior padding intact.
    /// </summary>
    public bool SupportsWrite => true;
}
