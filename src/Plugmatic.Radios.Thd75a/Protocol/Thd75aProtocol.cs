using System.Text;
using Plugmatic.Radios.Thd75a.Format;

namespace Plugmatic.Radios.Thd75a.Protocol;

public sealed class Thd75aProtocolException(string message) : Exception(message);

/// <summary>
/// Kenwood TH-D75A clone protocol, implemented from docs/formats/thd75a-protocol.md — which
/// was written from a capture of the wire between CHIRP and this radio, taken on Linux with
/// strace on the serial fd. CHIRP is GPL-3.0 and was not read for code; it was run, and the
/// facts were taken from the bytes. [spec §3.2, D5]
///
/// Two things about this radio are unlike the other four here.
///
/// The link is **native USB-C CDC-ACM** — the radio is the USB device, not a cable with a
/// UART in it. There is no line rate on any wire, which is why the baud below is nominal and
/// why nothing here paces bytes.
///
/// The radio has **two personalities on one port**. Out of the box it answers a line-oriented
/// command set (`ID`, `TY`, `FV`, `ME`), and `0M PROGRAM` switches it into a block-transfer
/// clone mode where those commands are ignored completely. Nothing switches it back except
/// the `E` that ends the session — see <see cref="EndSessionAsync"/>, which is why that method
/// matters far more here than its equivalent on any other radio in this project.
///
/// **Read-only for now.** `SupportsWrite` is false because the capture is of a download. It
/// pins the framing, the block sequence, the acknowledgement handshake and the teardown, and
/// says nothing about whether a write is `W`-shaped, what it acknowledges, or which of the
/// 1,955 blocks the vendor tooling is willing to send. [protocol §6]
/// </summary>
public sealed class Thd75aProtocol : IRadioProtocol
{
    // ---- line-oriented mode -------------------------------------------------

    /// <summary>Identify. Answers `ID TH-D75` in the line-oriented mode, nothing in clone mode.</summary>
    private static readonly byte[] CmdIdentify = "ID\r"u8.ToArray();
    /// <summary>Firmware version, e.g. `FV 1.03`.</summary>
    private static readonly byte[] CmdFirmware = "FV\r"u8.ToArray();
    /// <summary>Market/type, e.g. `TY K,4` — K is the Americas model, the TH-D75**A**.</summary>
    private static readonly byte[] CmdType = "TY\r"u8.ToArray();

    /// <summary>
    /// Enter clone mode. The radio answers `0M`; after that the line-oriented commands above
    /// are dead until the session ends. [protocol §3]
    /// </summary>
    private static readonly byte[] CmdEnterClone = "0M PROGRAM\r"u8.ToArray();

    /// <summary>
    /// Leave clone mode. One byte, and the radio does not answer it — the evidence that it
    /// worked is that `ID` starts replying again. [protocol §5]
    /// </summary>
    private const byte CmdEndSession = (byte)'E';

    // ---- clone mode ---------------------------------------------------------

    private const byte OpRead = (byte)'R';    // host -> radio: R addr[3] len[1]
    private const byte OpData = (byte)'W';    // radio -> host: W addr[3] len[1] data[len]
    private const byte Ack = 0x06;

    private static readonly TimeSpan LineTimeout = TimeSpan.FromSeconds(2);
    /// <summary>The radio took ~0.69 s to answer `0M PROGRAM` on this unit.</summary>
    private static readonly TimeSpan CloneEnterTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan BlockTimeout = TimeSpan.FromSeconds(3);

    private bool _cloneMode;
    private string? _model;
    private string? _firmware;

    // ------------------------------------------------------------ identify

    public async Task<RadioIdentity> IdentifyAsync(ISerialLink link, CancellationToken ct)
    {
        await IdentifyLineModeAsync(link, ct);
        return new RadioIdentity(
            Model: _model!,
            FirmwareVersion: _firmware,
            BuildDate: null,
            CodeplugMemoryStart: 0,
            CodeplugMemoryEnd: (uint)Layout.ImageSize - 1,
            RawIdentifyHex: Convert.ToHexString(Encoding.ASCII.GetBytes(_model!)));
    }

    private async Task IdentifyLineModeAsync(ISerialLink link, CancellationToken ct)
    {
        if (_model is not null) return;

        link.DiscardInput();
        var reply = await AskAsync(link, CmdIdentify, ct);
        if (!reply.StartsWith("ID ", StringComparison.Ordinal))
            throw new Thd75aProtocolException(
                $"Expected an `ID` reply, got '{reply}'. A TH-D75 that answers nothing here is " +
                "usually still in clone mode from an interrupted session — a session that ends " +
                "without its `E` leaves the radio deaf to every line command. Power-cycle the " +
                "radio, or run any plugmatic command again: this one sends the `E` on teardown. " +
                "[thd75a-protocol.md §5]");
        _model = reply[3..].Trim();

        var fw = await AskAsync(link, CmdFirmware, ct);
        _firmware = fw.StartsWith("FV ", StringComparison.Ordinal) ? fw[3..].Trim() : null;

        // Not surfaced as a field, but worth having in the transfer log: `TY K,4` is the
        // Americas model. A different market code is a radio whose bands are not the ones
        // this codec declares.
        _ = await AskAsync(link, CmdType, ct);
    }

    /// <summary>Send a CR-terminated command and read the CR-terminated reply.</summary>
    private static async Task<string> AskAsync(ISerialLink link, byte[] command, CancellationToken ct)
    {
        link.DiscardInput();
        await link.WriteAsync(command, ct);
        var line = await ReadLineAsync(link, LineTimeout, ct);
        return line;
    }

    private static async Task<string> ReadLineAsync(ISerialLink link, TimeSpan timeout, CancellationToken ct)
    {
        var buffer = new List<byte>(64);
        var one = new byte[1];
        var deadline = DateTime.UtcNow + timeout;
        while (true)
        {
            var remaining = deadline - DateTime.UtcNow;
            if (remaining <= TimeSpan.Zero)
                throw new Thd75aProtocolException(
                    buffer.Count == 0
                        ? "Timed out waiting for a reply."
                        : $"Timed out mid-reply after '{Encoding.ASCII.GetString([.. buffer])}'.");
            int n = await link.ReadAsync(one, remaining, ct);
            if (n == 0) continue;
            if (one[0] == (byte)'\r') return Encoding.ASCII.GetString([.. buffer]);
            buffer.Add(one[0]);
            if (buffer.Count > 512)
                throw new Thd75aProtocolException("Reply exceeded 512 bytes with no carriage return.");
        }
    }

    // ------------------------------------------------------------ session

    private async Task EnterCloneModeAsync(ISerialLink link, CancellationToken ct)
    {
        if (_cloneMode) return;
        await IdentifyLineModeAsync(link, ct);

        link.DiscardInput();
        await link.WriteAsync(CmdEnterClone, ct);
        var reply = await ReadLineAsync(link, CloneEnterTimeout, ct);
        if (reply != "0M")
            throw new Thd75aProtocolException(
                $"Expected `0M` acknowledging clone mode, got '{reply}'. [thd75a-protocol.md §3]");
        _cloneMode = true;
    }

    /// <summary>
    /// End the clone session. This is not housekeeping on this radio: a session left open
    /// leaves the radio ignoring every line-oriented command, which looks exactly like a dead
    /// radio or a bad cable. One `E` restores it, and the radio sends nothing back.
    ///
    /// Deliberately best-effort — a failed transfer must still get its `E` out, because the
    /// alternative is handing the operator a radio that appears broken. [protocol §5]
    /// </summary>
    public async Task EndSessionAsync(ISerialLink link, CancellationToken ct)
    {
        if (_cloneMode)
        {
            try { await link.WriteAsync(new[] { CmdEndSession }, ct); }
            catch (Exception) { /* teardown is best-effort; a failed session must still close */ }
        }
        _cloneMode = false;
        _model = null;
        _firmware = null;
    }

    // ------------------------------------------------------------ read

    public async Task<byte[]> ReadImageAsync(ISerialLink link, IProgress<TransferProgress>? progress,
                                             CancellationToken ct)
    {
        await EnterCloneModeAsync(link, ct);

        var image = new byte[Layout.ImageSize];
        int blocks = Layout.ImageSize / Layout.BlockSize;
        for (int i = 0; i < blocks; i++)
        {
            int address = i * Layout.BlockSize;
            var block = await ReadBlockAsync(link, address, ct);
            block.CopyTo(image.AsSpan(address));
            progress?.Report(new TransferProgress("read", address + block.Length, Layout.ImageSize));
        }
        return image;
    }

    /// <summary>
    /// One 256-byte block. `R addr[3] len[1]` out; `W addr[3] len[1] data` back; then both
    /// sides exchange an ACK before the next block. A length byte of zero means 256 — the
    /// only length the capture ever shows. [protocol §4]
    /// </summary>
    private static async Task<byte[]> ReadBlockAsync(ISerialLink link, int address, CancellationToken ct)
    {
        var request = new byte[5];
        request[0] = OpRead;
        request[1] = (byte)(address >> 16);
        request[2] = (byte)(address >> 8);
        request[3] = (byte)address;
        request[4] = 0;                       // 0 => 256 bytes
        await link.WriteAsync(request, ct);

        var header = new byte[5];
        if (!await ReadExactAsync(link, header, BlockTimeout, ct))
            throw new Thd75aProtocolException($"Timed out waiting for the block at 0x{address:X6}.");
        if (header[0] != OpData)
            throw new Thd75aProtocolException(
                $"Block 0x{address:X6}: expected a 'W' data frame, got 0x{header[0]:X2}.");

        int got = header[1] << 16 | header[2] << 8 | header[3];
        if (got != address)
            throw new Thd75aProtocolException(
                $"Asked for 0x{address:X6}, radio sent 0x{got:X6}.");

        int length = header[4] == 0 ? Layout.BlockSize : header[4];
        if (length != Layout.BlockSize)
            throw new Thd75aProtocolException(
                $"Block 0x{address:X6}: radio offered {length} bytes, not {Layout.BlockSize}. This is a " +
                "firmware this codec has not seen; refusing rather than guessing at the layout.");

        var data = new byte[length];
        if (!await ReadExactAsync(link, data, BlockTimeout, ct))
            throw new Thd75aProtocolException($"Timed out reading the {length}-byte block at 0x{address:X6}.");

        // Both sides acknowledge before the next block. The radio will not send another
        // without ours, and it sends one of its own that must be consumed or it desynchronises
        // the next header. [protocol §4.2]
        await link.WriteAsync(new[] { Ack }, ct);
        var ack = new byte[1];
        if (!await ReadExactAsync(link, ack, BlockTimeout, ct))
            throw new Thd75aProtocolException($"Timed out waiting for the ACK after 0x{address:X6}.");
        if (ack[0] != Ack)
            throw new Thd75aProtocolException(
                $"Block 0x{address:X6}: expected ACK 0x06 after the block, got 0x{ack[0]:X2}.");

        return data;
    }

    // ------------------------------------------------------------ write

    public Task WriteImageAsync(ISerialLink link, ReadOnlyMemory<byte> image, ReadOnlyMemory<byte>? baseline,
                                IProgress<TransferProgress>? progress, CancellationToken ct) =>
        throw new Thd75aProtocolException(
            "Writing to the TH-D75A is not implemented. The protocol here comes from a capture " +
            "of a download, which pins the framing and the session and says nothing about how a " +
            "write frame is shaped or acknowledged. Sending an invented write frame to a radio " +
            "is how this project destroyed an operator's codeplug twice on the AnyTone. " +
            "[thd75a-protocol.md §6]");

    private static async Task<bool> ReadExactAsync(ISerialLink link, Memory<byte> buffer,
                                                   TimeSpan timeout, CancellationToken ct)
    {
        int got = 0;
        var deadline = DateTime.UtcNow + timeout;
        while (got < buffer.Length)
        {
            var remaining = deadline - DateTime.UtcNow;
            if (remaining <= TimeSpan.Zero) return false;
            int n = await link.ReadAsync(buffer[got..], remaining, ct);
            if (n == 0) return false;
            got += n;
        }
        return true;
    }
}
