# Protocol bring-up (gates 2-3)

## Where the facts come from

In order of preference:

1. **A USB capture of the vendor CPS** doing a read, and separately a write, on Windows with
   USBPcap. Ground truth, and it is *your* radio, so the frames are real.
2. **A capture of CHIRP or qdmr** doing the same. Facts from the wire only — their source is
   GPL-3.0 and is never read, copied or translated. [spec §3.2, D5]
3. **A published format document.** Verify every fact against a capture anyway.

`tools/usbpcap_extract.py <capture>.pcapng [--summary]` turns a capture into an annotated
frame list, or into commands plus address runs. Written for the AnyTone; the frame-splitting
is model-specific and will need adapting.

**Captures are never committed.** They contain the operator's callsign, DMR ID and entire
codeplug.

## What to extract, in order

1. **Serial parameters.** Baud, and the DTR/RTS state the CPS sets on open. Both matter:
   the UV-5R is 9600 where the others are 115200.
2. **The handshake.** The magic bytes, and *how they are sent*. The UV-5R needs its 7-byte
   magic sent **one byte at a time with ~15 ms between them**; sent as one write it does not
   answer. Pacing is part of the protocol.
3. **Identify.** Usually a short command returning a model string. Archive the raw response.
4. **Read framing.** Command letter, address width and endianness, block size, checksum.
5. **Write framing.** Same, plus the block size — often *smaller* than the read block.
6. **Session teardown.** What ends a session, and what that does. Not cosmetic: on the
   AnyTone `END` is what **commits** staged writes.

## Compare against what is already here

Three protocols are implemented, and a fourth radio usually resembles one of them.

| | dm32uv | d878uv | uv5r |
|---|---|---|---|
| Baud | 115200 | 115200 | **9600** |
| Handshake | `PSEARCH` → `PASSSTA` → `SYSINFO` | `PROGRAM` → `QX` + ACK | 7-byte magic, **byte-paced ~15 ms** |
| Read block | 0x1000 | 0x40 | 0x40 |
| Write block | 0x1000, aligned | 0x10 | 0x10 |
| Checksum | none | 8-bit sum over the frame | none |
| Write semantics | direct | **staged until `END`** | direct |
| Re-enumerates after session | no | **yes** | no |
| Reads and writes share a session | yes | **no — a read discards staged writes** | yes |

Every row above is a fact somebody had to establish. The three that cost the most time were
the UV-5R's baud *and* byte pacing (silence until both were right), the AnyTone's staged
writes, and its refusal to mix reads and writes in one session.

## When nothing answers

`plugmatic dev handshake-sweep --port <port>` sweeps baud × DTR/RTS × known openers,
read-only, and reports anything that replies. Run it *after* checking the physical layer,
because that is usually the answer:

1. **Volume at maximum** on a UV-5R family radio — its data shares the speaker path.
2. Cable fully seated; the plug often needs a firm push past the first detent.
3. Battery charged.
4. A different adapter. A cable proven on another radio proves the USB side, not the pinout
   at the radio end.

Total silence points at the link, not the protocol. Do not start inventing magic bytes.

## Safety while probing

- Probing and fuzzing are **read-class only**. Write-class frames are sent only as byte-exact
  replays of captured traffic, or as a numbered ladder step. [spec §3.3]
- **Never** bootloader or firmware commands. [D14]
- Establish which addresses are writable *before* writing any. The AnyTone's banks mirror
  their upper half, and writing the mirror destroyed live data twice.
- Archive the first full read as `factory-golden`. It is the recovery asset.
