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

## 6. Writing — not captured

**Unknown, and deliberately not guessed.** Everything above comes from a capture of a
*download*. It pins the framing, the block sequence, the acknowledgement handshake and the
teardown, and says nothing whatever about:

- whether a write block is `W`-shaped or something else;
- what acknowledges it, and whether a failure is reported at all;
- whether writes are direct or staged until some commit (the AnyTone stages until `END`);
- which of the 1,955 blocks the vendor tooling is actually willing to send — the HA1G writes
  five of its ten sections and reads the rest, and sending a section it never sends is exactly
  the move that destroyed this operator's codeplug twice on the AnyTone.

`WriteImageAsync` throws.

### 6.1 CHIRP's upload path does not work on this radio — measured, 2026-08-24

The obvious way to close §6 is to capture CHIRP performing an upload. It was tried, as a
**no-op**: download the radio, verify the image byte-for-byte against a twice-confirmed
baseline, then hand the identical bytes straight back. The payload was checked afterwards and
was indeed block 0's existing content, so nothing could have been lost even if it had applied.

It does not work. After the ordinary `0M PROGRAM` / `0M` exchange and the baud change, CHIRP
sends a single symmetric-looking frame:

```
host  -> 'W' 00 00 00 00 <256 bytes>        (261 bytes, mirroring the read reply)
radio -> (nothing)
```

The radio stays **completely silent** — CHIRP's own debug prints `Ack for block 0 was: b''`
ten times over ten seconds before giving up. Not a NAK, not a malformed reply: no bytes at all.
The mode `0M PROGRAM` grants is evidently **read-only**, and whatever puts this radio into a
state that accepts writes, CHIRP's TH-D75 driver does not do it.

So the write side is not merely uncaptured — the one tool available here cannot produce a
capture to take it from.

### 6.2 What that attempt cost, and the state it leaves

The radio wedged. Unlike the §5 case, the recovery byte `E` did **not** bring it back, and
neither did waiting two minutes, nor the USB device re-enumerating on its own (its device
number climbed 022 → 033 while still silent). It answers neither line commands nor block reads.

The radio itself puts a **communication-error message on its screen** when this happens, which
is the useful part: it noticed the exchange had gone wrong and abandoned it rather than
half-applying a frame. That is consistent with what it is probably doing — sitting part-way
through parsing a write frame it wants more bytes for, swallowing everything sent to it as
payload — and it is also why sending it anything further would be reckless rather than
diagnostic.

**It needs its own power cycled.** Confirmed afterwards: the radio came straight back, and a
full read compared **byte-identical** to the pre-write baseline. Nothing was written, and
nothing about the codeplug was ever at risk.

### 6.3 What would actually close this

A capture of a tool that **successfully** writes to a TH-D75 — realistically Kenwood's own
MCP-D75, which is Windows software. Failing that, nothing here should invent a write-mode entry
command by sweeping `0M` arguments: an unrecognised one is harmless, but the space plausibly
contains firmware and bootloader entry points, and D14 puts those out of bounds unconditionally.
