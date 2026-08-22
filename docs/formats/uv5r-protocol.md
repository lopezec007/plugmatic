# Baofeng UV-5RA — serial programming protocol

Normative for `Plugmatic.Radios.Uv5r/Protocol`. Same discipline as the other radios
(spec §3.2): facts extracted here first, implemented **from this document**, every fact
carrying `source:` / `verified:`.

**Sources**
- **USB captures of CHIRP** reading and writing this radio (2026-08-22, USBPcap). Primary,
  and the strongest kind of source this project has: an observation of the wire, not a
  reading of anyone's code.
- The CHIRP image saved from the same session (`Baofeng_UV-5R_20260822.img`), which fixes
  the memory map against real data.
- CHIRP itself is GPL-3.0 and was **not** read for code. What is written here comes from the
  captures and the image file.

---

## 0. Before anything: turn the volume up

**Set the radio's volume to maximum before reading or writing.** This is CHIRP's own
long-standing advice for the UV-5R family, and it is not folklore — on this radio the
programming data shares the speaker/mic path, and at low volume the signal the host sees can
be too weak to register at all.

This project spent three sessions failing to get a single byte out of this radio, across 40
baud/line-state combinations and ten handshake openers, with the correct opener among them
the whole time. The radio answered CHIRP on the first try with the volume turned up.
Credit to CHIRP for the recommendation. (verified: hw — silence at low volume, immediate
ACK at maximum.)

## 1. Transport

| Property | Value | source / verified |
|---|---|---|
| Baud | 9600-8-N-1 | capture; verified: hw |
| Adapter | CH340 (`1a86:7523`) on this cable | verified: hw |
| Flow control | none | capture |

## 2. Session

| Step | Host sends | Radio replies |
|---|---|---|
| Handshake | magic `50 BB FF 20 12 07 25` | `06` |
| Identify | `02` | 8 bytes, e.g. `AA 36 76 04 00 05 20 DD` |
| Confirm | `06` | `06` |

**The magic goes out one byte at a time.** In the capture each of the seven bytes is its own
USB transfer, ~11-16 ms apart — far longer than the ~1 ms a byte takes at 9600, so it is
deliberate pacing by the host and not packetisation. A single 7-byte write is what this
project tried for three sessions without an answer; whether the pacing or the volume was the
blocker, the capture shows what works, so this is what we send. (source: capture;
verified: hw.)

The 8-byte identify is the model fingerprint, and it is also what CHIRP stores as the first
8 bytes of its `.img` (§4).

## 3. Read and write

```
read   host:  53 aa aa nn            'S', address (2 B, BIG-endian), length
       radio: 58 aa aa nn <nn bytes> 'X', address echoed, length, data
       host:  06                     acknowledge
       radio: 06

write  host:  58 aa aa nn <nn bytes> 'X', address (BE), length, data
       radio: 06
```

- **Read length is 0x40, write length is 0x10.** Both are fixed in the capture — 104 reads,
  all 64 bytes; 402 writes, all 16. The same asymmetry as the AnyTone.
  (source: capture; verified: hw.)
- The read frame and the write frame are the same `X` structure travelling in opposite
  directions, exactly as on the AnyTone.
- **After a write session the radio needs a moment before it will handshake again.**
  Reconnecting immediately is refused; a retry after a second or two succeeds. There is no
  teardown command to send — the capture shows CHIRP simply stopping after the last ACK.
  (verified: hw.)
- There is no checksum anywhere in this protocol.

## 4. Memory map

Two regions, from the addresses CHIRP actually reads and writes:

| Region | Address | Size |
|---|---|---|
| Main memory | `0x0000-0x1800` | 6144 |
| Settings tail | `0x1EC0-0x2000` | 320 |

Total 6464 bytes. (source: capture — the write session covers exactly these; verified: hw.)

CHIRP additionally *reads* `0x1E80`, `0x1EC0` and `0x1FC0` before anything else, and
`0x1E80-0x2000` again at the end of a read. Those are probe reads of the same tail region;
nothing outside `0x0000-0x1800` and `0x1E80-0x2000` is ever touched.

**Two 16-byte holes are never written**: `0x0CF0-0x0D00` and `0x0DF0-0x0E00`. CHIRP reads
them and writes around them, so Plugmatic does the same rather than guess what they hold.

### 4.1 The CHIRP `.img` container

Useful for cross-checking, and a possible import path later:

| File offset | Contents |
|---|---|
| `0x0000-0x0008` | the 8-byte identify response, verbatim |
| `0x0008-0x1808` | radio `0x0000-0x1800` |
| `0x1808-0x1948` | radio `0x1EC0-0x2000` |
| `0x1948-` | CHIRP metadata (base64 JSON: `BaofengUV5RGeneric`, `Baofeng`, `UV-5R`) |

Plugmatic's own image is the two regions packed back to back (6464 bytes), with no header
and no metadata — the same convention as the other radios here.

## 5. Safety rules (D14 / I8)

- No bootloader or firmware path appears in this document and none may be implemented.
- Writes are bounds-checked against the region table above; the two unwritten holes are
  excluded.
- Read-class probing is unrestricted (spec §3.3); writes go through the §3.5 ladder.

## 6. Hardware verification log

| Date | Fact | Result |
|---|---|---|
| 2026-08-22 | Handshake (magic byte-paced), identify, ack | **verified** — radio returned `AA367604000520DD`, matching the capture |
| 2026-08-22 | Read framing, 0x40 blocks, memory map | **verified** — a full 6,464-byte read is **byte-identical** to the image CHIRP saved from the same radio, twice running |
| 2026-08-22 | Baud 9600 | **verified** |
| 2026-08-22 | Write framing (`X` + addr + 0x10 + data → `06`) | **verified** — ladder step 4 on an unused memory slot: probe landed, restored, full image byte-identical to the pre-ladder read |
| 2026-08-22 | The radio needs a second or two after a write session before it will handshake again | **verified** — an immediate reconnect is refused; retrying with a delay succeeds |
| 2026-08-22 | Volume must be at maximum | **verified** — three sessions of total silence, then CHIRP succeeded with volume up |
