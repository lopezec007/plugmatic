# Kenwood TH-D75A — serial protocol

Written from a capture of the wire between CHIRP and this radio, taken on Linux with `strace`
on the serial file descriptor, plus direct probing of the radio's line-oriented command set.
CHIRP is GPL-3.0; it was **run**, not read. Every fact below is from observed bytes.
[spec §3.2, D5]

Unit: TH-D75A, `TY` reports `K,4`, firmware `FV 1.03`.

---

## 0. Before anything else

Nothing about this radio is fragile in the way the others are — there is no volume control in
the data path (that is the UV-5R), no threaded plug to leave unseated (that is the HA1G), and
no programming cable at all. The one thing that *will* waste an hour is in §5.1: after a
session the radio's USB device disappears for a second or two.

## 1. Link

| | |
|---|---|
| Connector | USB-C on the radio, direct to the host. No cable adapter, no UART. |
| USB ID | `2166:9023` — JVCKENWOOD TH-D75. A real identification, not a shared-chip hint. |
| Device | CDC-ACM (`/dev/ttyACM0` on Linux) |
| Baud | **Nominal.** See below. |
| Lines | DTR **and** RTS asserted |

The radio is itself the USB device: there is no UART behind the port, so the line rate is not
carried on any wire and any value works. The vendor tooling opens at 9600 to identify and
issues a `TCSETS` to 57600 after entering clone mode, which is visible in the capture and is
reproduced here only as a comment — reading the entire image at 9600 throughout produces a
byte-identical result, which is what demotes the switch from protocol to cosmetics.

## 2. Two personalities on one port

This is the fact that shapes everything else.

Out of the box the radio answers a **line-oriented command set**: ASCII, CR-terminated, one
line in and one line out. An unrecognised command answers `?`.

```
ID   -> ID TH-D75          model; the A/E suffix is not in the reply
TY   -> TY K,4             market — K is the Americas model, i.e. the TH-D75A
FV   -> FV 1.03            firmware
RT   -> RT 260823223943    clock, YYMMDDHHMMSS
PC 0 -> PC 0,0             transmit power, **per band** (see the format doc §4.3)
SM 0 -> SM 0,0             S-meter
FO 0 -> FO 0,0145825000,…  the VFO, in the same field order as a memory record
ME 0 -> ME 000,0144390000,…  memory 0 as the radio itself understands it
```

`ME <index>` is the query form and is read-class. An `ME` with a full argument list is the
*set* form and is never sent by plugmatic.

`0M PROGRAM` switches the radio into **clone mode**, and in clone mode every command above is
ignored completely. Only `E` switches it back.

> **This is how a bring-up loses a morning.** A clone session that ends without its `E` leaves
> the radio silent to `ID`, `TY`, `FV` and everything else — indistinguishable from a dead
> radio, a wrong baud or a bad cable. It happened here: a script crashed mid-download, and
> afterwards the radio answered nothing at any baud with any line state. It was not stuck, it
> was waiting, and one `E` byte brought it straight back.
>
> The `E` was not guessed. It was learned by pointing CHIRP's driver at a **pty with an
> emulator on the other end** — no radio involved — and watching what it sent at the end of a
> successful download. That is also where the block framing in §4 came from, before a single
> frame was sent to the real unit.

## 3. Entering clone mode

```
host  -> "0M PROGRAM\r"
radio -> "0M\r"                (~0.69 s on this unit)
```

## 4. Reading

### 4.1 Geometry

1,955 blocks of 256 bytes, addresses `0x000000` to `0x07A200` in steps of `0x100`.
Total image **0x07A300 = 500,480 bytes**, which is a whole number of blocks.

### 4.2 Per block

```
host  -> 'R' addr[3] len[1]              addr big-endian; len 0 means 256
radio -> 'W' addr[3] len[1] data[len]    header arrives separately from the payload
host  -> 0x06
radio -> 0x06
```

Both acknowledgements are required. The radio will not send the next block without ours, and
it sends one of its own that must be consumed — leaving it in the buffer desynchronises the
next block's header and every frame after it.

`len` was `0` (256) on all 1,955 blocks. A block offering any other length is treated as a
firmware this codec has not seen and refused rather than reshaped.

### 4.3 Timing

No pacing. The whole image reads in about 5.7 s with no inter-block delay.

## 5. Ending the session

```
host  -> 'E'
```

The radio does not reply. The evidence that it worked is that `ID` starts answering again.

`EndSessionAsync` sends it on every path including failure, which is deliberate: the
alternative is handing the operator a radio that appears broken.

### 5.1 The radio re-enumerates afterwards

Ending a session drops and re-creates the radio's USB device. `/dev/ttyACM0` is **gone** for a
second or two, and a command run immediately after the previous one fails with "No serial
ports found" — not a handshake error, no port at all.

Measured by running eight reads back to back: the first succeeded and **seven failed**. The
USB device number climbs by one per session (014 through 022 over one morning), which is the
device re-registering rather than a link gone quiet. `ReEnumeratesAfterSession` is true for
this radio, and with the port wait in place five consecutive reads succeeded and were
byte-identical.

## 6. Writing

Captured from **Kenwood's own MCP-D75** on Windows with USBPcap, because CHIRP cannot write
to this radio at all (§6.5). plugmatic reproduces that capture frame for frame, and the test
suite asserts the frame list against it: 1,680 body frames, 429,588 bytes, opening with 48
bytes at zero and ending at `0x07A200`.

### 6.1 The session

```
ID            -> ID TH-D75
TY            -> TY K,4
FV            -> FV 1.03
RT 260824113303 -> echo            sets the radio's clock; NOT reproduced, see §6.6
0M PROGRAM    -> 0M
R 000000 06   -> W 000000 06 …     read the validity header
W 000000 30   -> 06                first body page, header byte forced to 0xFF
W …           -> 06                1,679 more, over the eight writable ranges
W 000000 06   -> 06                restore the real header
F             -> 06                commit
```

### 6.2 The write is a transaction

This is the most valuable thing in the capture and it costs two frames.

Byte `0x000000` reads `0x04` on a good codeplug. The vendor tool reads the six-byte header,
writes it straight back with that byte forced to `0xFF`, writes the entire body, and only then
restores the original six bytes and commits with `F`. **An interruption anywhere in the middle
leaves the radio holding a codeplug it can see is incomplete** rather than a plausible-looking
half-written one.

Reproduced exactly, including reading the header from the radio rather than taking it from the
image — so an image built against a different unit cannot overwrite this radio's own header.

### 6.3 Only 85.8% of the image is written

Eight ranges, 429,588 bytes. The other 70,892 are read by the vendor tool and never written:

| Never written | Size |
|---|---|
| `0x000030`-`0x000038` | 8 |
| `0x0003B4`-`0x000400` | 76 |
| `0x000768`-`0x000800` | 152 |
| `0x015000`-`0x024D00` | 64,768 |
| `0x04C000`-`0x04CD00` | 3,328 |
| `0x04CF00`-`0x04D400` | 1,280 |
| `0x04E000`-`0x04E400` | 1,024 |
| `0x04FF00`-`0x050000` | 256 |

The big one is where this radio keeps its APRS receive log, its battery and status text and its
recently-used list — which is also why those need no volatile mask (§2): nothing writes them.

`Layout.WritableRanges` is a **safety boundary, not an optimisation**. Writing outside it is
the move that destroyed an operator's codeplug twice on the AnyTone.

Each range is chunked into frames at 256-byte page boundaries, so no frame straddles a page.

### 6.4 Timing

None needed. Acknowledgements come back about 1.2 ms apart — the round trip and nothing else,
with no pacing anywhere in the capture. The single exception is the frame carrying the
invalidated header, which took 32 ms; that is a flash erase, and the write timeout is sized
for it.

A read session ends with `E`; a write session ends with `F`, and unlike `E` the radio
acknowledges it.

### 6.5 CHIRP cannot write to this radio — measured, 2026-08-24

Worth keeping, because it is why the vendor capture was needed at all.

CHIRP goes `0M PROGRAM` → `0M` → straight to a 261-byte `W` frame. The radio replies with
**nothing at all** — its own debug prints `Ack for block 0 was: b''` ten times over ten seconds.
Not a NAK; silence. Comparing the two sessions, MCP-D75 does two things CHIRP does not: it
performs a **read** inside the session before writing, and it never writes across
`0x000030`-`0x000038`. CHIRP's single frame covers that gap. Either could be the reason, and
plugmatic reproduces the vendor sequence rather than picking one to test.

That failed attempt also wedged the radio much harder than a failed read does: `E` did not
recover it, waiting did not, and USB re-enumeration did not. The radio showed a communication
error on its screen and needed its own power cycled. Nothing was written — a full read
afterwards was byte-identical to the pre-write baseline.

### 6.6 What is deliberately not reproduced

`RT <YYMMDDHHMMSS>` sets the radio's clock, and MCP-D75 sends it before every write. plugmatic
does not: it is a side effect the operator did not ask for, and it cannot plausibly be part of
a write unlock. Writes succeed without it — confirmed by a no-op writeback, a six-channel
write and a full 134-channel plug, all verified against the radio afterwards.
