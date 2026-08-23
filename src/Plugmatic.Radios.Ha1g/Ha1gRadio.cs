using Plugmatic.Radios.Ha1g.Format;
using Plugmatic.Radios.Ha1g.Protocol;

namespace Plugmatic.Radios.Ha1g;

/// <summary>
/// Retevis Ailunce HA1G: a 250-memory analog GMRS handheld, unlocked on this unit for
/// amateur transmit on VHF and UHF.
///
/// Protocol and codec both come from a capture of the wire between CHIRP and this radio,
/// taken on Linux with strace on the serial fd, plus offline differentials against the image
/// CHIRP saved. CHIRP is GPL-3.0 and was not read for code — it was run, and the facts were
/// taken from the bytes. [spec §3.2, D5]
///
/// **Read-only for now.** `SupportsWrite` is false because the capture is of a download: it
/// pins the framing, the CRC, the session and the section map, and says nothing at all about
/// how a write frame is shaped. Reading, decoding and building all work.
/// </summary>
public sealed class Ha1gRadio : IRadioDefinition
{
    public static readonly Ha1gRadio Instance = new();

    public string Model => "ha1g";
    public string DisplayName => "Retevis Ailunce HA1G";
    public IRadioCodec Codec => Ha1gCodec.Instance;
    public IRadioProtocol CreateProtocol() => new Ha1gProtocol();

    /// <summary>
    /// The hello reply is `HA1G -000000000000000000-PCB-01`; the protocol layer reports the
    /// leading token. The HA1UV is the amateur-market variant of the same hardware and would
    /// answer differently — it is not claimed here, because nothing about its codeplug has
    /// been seen. [ha1g-protocol.md §4.1]
    /// </summary>
    public IReadOnlyList<string> IdentifiesAs { get; } = ["HA1G"];

    /// <summary>115200-8-N-1. [ha1g-protocol.md §1]</summary>
    public int BaudRate => 115200;

    /// <summary>
    /// Both control lines asserted. This is not cosmetic: with RTS low — the default the
    /// other radios here want — this radio answers the hello with complete silence.
    /// [ha1g-protocol.md §1]
    /// </summary>
    public bool DtrOnOpen => true;
    public bool RtsOnOpen => true;

    /// <summary>
    /// The programming cable is a generic CH340 in a proprietary screw-on shell shared with
    /// the Ailunce HD1/HD2 and Retevis RT29. The same chip appears on cables for half the
    /// radios in this project, so a match is a hint and never an identification.
    /// </summary>
    public IReadOnlyList<string> KnownUsbIds { get; } = ["1a86:7523"];

    /// <summary>
    /// The amateur unlock is a boot key sequence, not a codeplug field, so a write cannot
    /// re-apply it — and restoring an old backup silently reverts to that backup's lock state.
    /// The symptom is confusing enough to be worth a line every time: the channels are all
    /// correct and amateur transmit just stops. [ha1g-format.md §5.1]
    /// </summary>
    public string? PostWriteNote =>
        "Note: amateur transmit on this radio is enabled by a boot key sequence (hold PTT and 8\n" +
        "with the radio off, then power on), not by anything in the codeplug. A normal\n" +
        "`--plug` write preserves whatever state the radio was in. **Restoring an older image\n" +
        "with `--image` also restores that image's lock state** — if amateur transmit stops\n" +
        "working after a restore, re-apply the sequence. GMRS is unaffected either way.";

    /// <summary>
    /// True as of 2026-08-23. The ladder is complete: protocol from captures of both
    /// directions, a no-op writeback, a generated plug written and read back, and eight
    /// hardware anchors — including the one that matters for safety, a receive-only channel
    /// confirmed by PTT on a GMRS frequency where the amateur unlock cannot confound it.
    /// </summary>
    public bool SupportsWrite => true;
}
