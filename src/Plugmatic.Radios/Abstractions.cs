using Plugmatic.Core.Model;

namespace Plugmatic.Radios;

public sealed record SerialSettings(string PortName, int BaudRate = 115200)
{
    /// <summary>DTR asserted / RTS de-asserted on open. [dm32uv-protocol §1]</summary>
    public bool DtrEnable { get; init; } = true;
    public bool RtsEnable { get; init; } = false;
}

/// <summary>
/// Everything the CLI needs to drive one radio model. Adding a radio means adding a
/// definition here and registering it — no command should ever name a model directly.
/// </summary>
public interface IRadioDefinition
{
    /// <summary>CLI name, lower-case (the `--radio` value and the run-directory name).</summary>
    string Model { get; }
    string DisplayName { get; }
    IRadioCodec Codec { get; }
    IRadioProtocol CreateProtocol();
    /// <summary>Model strings this radio may report at identify; I2 preflight matches these.</summary>
    IReadOnlyList<string> IdentifiesAs { get; }
    /// <summary>USB VID:PID values of the programming interface, lower-case "vvvv:pppp".</summary>
    IReadOnlyList<string> KnownUsbIds { get; }
    /// <summary>False while the radio's codec cannot yet produce a writable image.</summary>
    bool SupportsWrite { get; }

    /// <summary>
    /// Why writing is blocked, in this radio's own terms, shown when someone tries. Radios
    /// are blocked for different reasons — the AnyTone's addressing damaged a bank, the HA1G's
    /// write opcode is simply unknown — and telling an operator the wrong story sends them to
    /// read the wrong document. Required in practice whenever <see cref="SupportsWrite"/> is
    /// false; a conformance check enforces it.
    /// </summary>
    string? WriteBlockedReason => null;

    /// <summary>
    /// True when reads and writes cannot share one programming session, so the write flow
    /// must read, write and verify in three separate sessions. The AnyTone discards every
    /// staged write the moment it sees a read. [d878uv-protocol.md §5.1]
    /// </summary>
    bool SeparateReadWriteSessions => false;

    /// <summary>
    /// Line rate for this radio's programming port. The AnyTone and DM-32UV run at 115200;
    /// the UV-5R family is 9600. [each radio's protocol doc §1]
    /// </summary>
    int BaudRate => 115200;

    /// <summary>
    /// Something the operator needs to know *after* a successful write to this radio, printed
    /// once. For state the radio keeps outside its codeplug, which plugmatic can carry forward
    /// but cannot restore: the HA1G's amateur transmit unlock is a boot key sequence, and
    /// restoring an old image restores that image's lock state along with everything else.
    /// Null on radios with nothing to say. [ha1g-format.md §5.1]
    /// </summary>
    string? PostWriteNote => null;

    /// <summary>
    /// A transmit-range modification this model is known to accept, or null where there is
    /// none. Declaring it does **not** enable it: it describes what the modification does, so
    /// an operator who has performed it can say so in config and plugmatic can apply it to
    /// their unit alone. [see ExtendedTransmit]
    /// </summary>
    ExtendedTransmit? ExtendedTransmit => null;

    /// <summary>
    /// Control-line state to set when the port is opened. The DM-32UV and the AnyTone want
    /// DTR asserted and RTS low; the HA1G wants **both** asserted and answers nothing
    /// otherwise. [each radio's protocol doc §1]
    /// </summary>
    bool DtrOnOpen => true;
    bool RtsOnOpen => false;

    /// <summary>
    /// True when the radio drops and re-creates its own USB device at the end of every
    /// session. Its port is then briefly absent, which the next command must wait out rather
    /// than report as "no radio connected". [d878uv-protocol.md §2]
    /// </summary>
    bool ReEnumeratesAfterSession => false;
}

/// <summary>Abstract serial link — the only seam between protocol code and real hardware.</summary>
public interface ISerialLink : IAsyncDisposable
{
    Task OpenAsync(SerialSettings settings, CancellationToken ct);
    /// <summary>Reads up to buffer.Length bytes; returns bytes read (0 = timeout with nothing available).</summary>
    ValueTask<int> ReadAsync(Memory<byte> buffer, TimeSpan timeout, CancellationToken ct);
    ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct);
    /// <summary>Discard any pending unread input.</summary>
    void DiscardInput();
    /// <summary>Set the DTR control line (used for radio reset at teardown).</summary>
    void SetDtr(bool asserted);
}

public sealed record RadioIdentity(
    string Model, string? FirmwareVersion, string? BuildDate,
    uint CodeplugMemoryStart, uint CodeplugMemoryEnd, string RawIdentifyHex);

public sealed record TransferProgress(string Phase, int Current, int Total)
{
    public int Percent => Total <= 0 ? 0 : (int)(100L * Current / Total);
}

public interface IRadioProtocol
{
    Task<RadioIdentity> IdentifyAsync(ISerialLink link, CancellationToken ct);
    Task<byte[]> ReadImageAsync(ISerialLink link, IProgress<TransferProgress>? progress, CancellationToken ct);
    /// <summary>
    /// Write `image`. `baseline` is the image just read from this radio, when the caller
    /// has one; implementations may use it to send only what changed. Passing null always
    /// means "write everything".
    /// </summary>
    Task WriteImageAsync(ISerialLink link, ReadOnlyMemory<byte> image, ReadOnlyMemory<byte>? baseline,
                         IProgress<TransferProgress>? progress, CancellationToken ct);
    /// <summary>Reboot/close the programming session (safe to call after failures).</summary>
    Task EndSessionAsync(ISerialLink link, CancellationToken ct);
}

public sealed record ImageComparison(bool Equal, IReadOnlyList<string> Differences)
{
    public static readonly ImageComparison Same = new(true, []);
}

public interface IRadioCodec
{
    RadioCapabilities Capabilities { get; }

    /// <summary>
    /// Length in bytes of a complete image for this radio. Lets generic code — the
    /// conformance suite, tooling — recognise one without knowing the model.
    /// </summary>
    int ImageSize { get; }

    /// <summary>
    /// Facts read off this radio's display, pinning the codec's lookup tables to reality.
    /// A round trip proves encode and decode are inverses; only these prove either one is
    /// right. Empty until somebody has looked at the radio. [see HardwareAnchor]
    /// </summary>
    IReadOnlyList<HardwareAnchor> Anchors => [];
    /// <summary>
    /// False where <see cref="Encode"/> is deliberately not implemented, so the conformance
    /// checks that round-trip an image know to stand down rather than fail on a
    /// <c>throw</c> the author intended.
    ///
    /// Declared rather than discovered. Those checks currently skip whenever the machine has
    /// no real image for the radio, which means a decode-only codec looks fine right up until
    /// somebody reads one off the radio for the first time — and then seven conformance
    /// failures arrive that say nothing about the codec. Catching the exception instead would
    /// hide a genuinely broken encoder, which is the thing those checks exist to find.
    ///
    /// A radio setting this false must also block writing: an encoder that cannot produce
    /// bytes has nothing to send. A conformance check enforces that pairing.
    /// </summary>
    bool CanEncode => true;

    byte[] Encode(Codeplug ir, ReadOnlyMemory<byte>? baseImage = null);
    Codeplug Decode(ReadOnlyMemory<byte> image);
    /// <summary>Masked comparison honoring the format doc's volatile-region list.</summary>
    ImageComparison Compare(ReadOnlyMemory<byte> a, ReadOnlyMemory<byte> b);
}
