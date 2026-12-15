# DM-32UV on RadioFoundry firmware — Wire Protocol (normative)

Status: **hardware-verified through the whole bring-up ladder (2026-12-15, §9)** on our
radio, which runs a build of the very commit this document was written from, and
`SupportsWrite` is on. What a write *means* to the radio — the codeplug format — has been
checked on the screen; see `dm32uv-rf-format.md` §10 for what that covers and what it does
not.

This is the protocol a Baofeng DM-32UV speaks once Baofeng's firmware has been replaced by
[RadioFoundry](https://github.com/RadioFoundry/RadioFoundry). It shares a cable with
`dm32uv-protocol.md` and nothing else: the stock handshake (`PSEARCH` …) goes unanswered,
and the codeplug is a different one stored in a different part of the flash. plugmatic
therefore treats it as a separate radio, `--radio dm32uv-rf`.

Every fact is annotated:

- `source:` where it was learned. `rf-spec` = RadioFoundry's published specifications
  (`docs/spec/open-firmware-cps.md`, `cps-protocol.md`, `debuglink.md`, `hardware-dm32.md`,
  `docs/user/`), MIT. `rf-src` = a fact read from RadioFoundry's source, MIT
  (`core/cps/`, `core/codeplug/`, `boards/dm32/`). `rf-client` = the behaviour of its
  reference client `tools/cps_client.py`. All three as of commit `59fa5a15` (2026-12-15).
  Facts only: no RadioFoundry code is copied or translated into this repository.
- `verified:` `cross` = two of those agree independently. `hw` = confirmed on our own
  radio. `pending` = one source.

A note on what "cross" is worth here: the three sources are one project describing itself.
They can agree with each other and still not describe the build on a given radio. Only
`hw` settles that, and §9 is the list of what has to be observed.

The `FakeRadioFoundry` test double implements the radio side of THIS document. When a live
capture contradicts it, fix the document and the fake, then the code.

---

## 1. Transport

| Fact | Value | source / verified |
|---|---|---|
| Physical | The same USB-serial programming cable as on stock firmware. The radio has no USB data port; the bridge is in the cable (ours: CH340, `1A86:7523`). | rf-spec; verified: pending |
| Serial parameters | **115200 baud, 8N1, no flow control**, on the radio's UART0 | rf-spec + rf-client; verified: cross |
| Control lines on open | plugmatic keeps what the stock driver uses on this cable: DTR asserted, RTS de-asserted. RadioFoundry's own tools open the port with the library default (both asserted) and never mention the lines. | ours; verified: **hw** — the radio answers with DTR on, RTS off |
| Byte order | Request and reply headers are **big-endian**. Radio info and the debug link are little-endian. | rf-spec; verified: cross |
| Checksums | None on CPS requests. The debug link has a CRC-16 (§3). | rf-spec; verified: cross |

Three protocols share the port, and the radio must be running normally (Home screen), not in
its update mode.

## 2. Host-link dispatch and request assembly

The firmware routes each request by its first byte:

| First byte | Goes to |
|---|---|
| `0xE0` | MMDVM hotspot mode. **plugmatic never sends it.** |
| `0xA5 0x5A` | the debug link (§3) |
| `R`, `W`, `X`, `C`, `D` | the open-firmware CPS shim (§4–§6) |
| anything else | dropped, never answered |

(source: rf-spec; verified: cross)

A CPS request has no terminator; the radio knows its length from its header: `R` is 8 bytes,
`X 1` is 5, `X 2` is 8 plus its length field, `X 3` is 2, `C 5` is 2. A request that stops
short is given up on after 50 ms of quiet and answered `-`. Requests are handled one at a
time: **send one, read its whole reply, then send the next.**

A CPS session starts with the first request and ends at `C 5` or after 10 s without a byte.
Nothing has to be sent to start one.

The byte `-` (0x2D) means "refused" in reply to `R` and `X`, and "done" in reply to `C`.

## 3. Debug link: `VERSION`

Used for exactly one thing: learning **which board** is answering. It is the only identity
the firmware offers that is specific to this radio (§4 explains why radio info is not).

Frame, both directions:

| Offset | Size | Field |
|---|---|---|
| 0 | 2 | `A5 5A` |
| 2 | 1 | command; a reply has bit 7 set |
| 3 | 1 | sequence number, chosen by the host and echoed |
| 4 | 2 | payload length, little-endian |
| 6 | n | payload |
| 6+n | 2 | CRC, little-endian |

The CRC is CRC-16/CCITT-FALSE (polynomial 0x1021, initial 0xFFFF, no reflection, no final
XOR; `123456789` gives 0x29B1) over the bytes from the command to the end of the payload.

- Request: command `0x02`, no payload — `A5 5A 02 <seq> 00 00 <crc>`.
- Reply: command `0x82`, payload = one status byte (0 = OK) then ASCII `key=value` lines
  separated by `\n`.

Keys plugmatic reads: **`board`** (required; this radio reports `DM-32UV`), `release`
(present only in a build made from a release tag). Everything else is ignored.

A wrong board name is reported as itself and the session's model gate (I2) rejects it; the
radio is asked nothing further. No reply after three tries is an error that names the two
likely causes: the radio is not answering at all, or it is still on Baofeng's firmware.
**A RadioFoundry build without the debug link cannot be identified and is not supported.**

(source: rf-spec `debuglink.md` §2–§3.1, bring-up checklist for the `board=DM-32UV` value;
verified: **hw** — `A5 5A 02 01 00 00 98 5E` is answered within 20 ms by a `0x82` frame,
status 0, whose text includes `git=59fa5a15`, `source=service`, `board=DM-32UV` and a long
`features=` list; no `release` key on this build)

No other debug-link command is ever sent. The link also offers key presses, PTT, memory
reads and a reboot; none of them is in this codebase.

## 4. Radio info: `R` area 9

Request `52 09 00 00 00 00 00 20`; reply `52 <len16> <data>`, always the structure's own
length (46 bytes in version 3) whatever length was asked.

| Offset | Size | Field (little-endian) |
|---|---|---|
| 0 | 4 | structure version: 3 |
| 4 | 4 | radio type |
| 8 | 16 | git revision, ASCII, NUL padded |
| 24 | 16 | build date `YYYYMMDDhhmmss`, ASCII, NUL padded |
| 40 | 4 | flash id (`0x4018` for the 16 MB chip) |
| 44 | 2 | features |

Recorded in the run manifest (`firmware`, `RawIdentifyHex`). **Not used to identify the
radio**: the DM-32UV reports radio type **6**, the type of an unrelated radio family, so
that an existing editor will talk to it. A type that means "one of several radios" cannot
gate a write.

(source: rf-spec; the value 6 from rf-src — the board defines no radio type and the shim
falls back to 6 — and from the user manual. verified: **hw** — 46 bytes: version 3, type 6,
`59fa5a15`, `20261215010035` (the commit's own time, not the time of the build), flash id
0x4018, features 0.)

### 4.1 Image address check

Before identify returns for a `DM-32UV`, the same 0x88 bytes (image 0x0080–0x0107: device
info and general settings) are read twice:

1. `R` area **2**, address 0x0080 — by image address, through the radio's own mapping.
2. `R` area **1**, address 0x700080 — at the data-flash address this driver computes.

They must be identical. If not, identify fails and nothing can be written. This is the one
assumption a write cannot survive being wrong about (§5), so it is tested against the radio
in front of us every session rather than trusted. Policy is ours. (verified: **hw** — both
reads returned the same 0x88 bytes, with the radio's name at 0xE0 and its ID at 0xE8 in
them, so the check was not passing on erased flash.)

Limit, stated rather than hidden: on a radio whose image is entirely erased both reads
return 0xFF and the check passes without proving anything. The board name is then the only
evidence, and the radio's own refusal of writes outside its image (§6.1) the only backstop.

## 5. Where the image is

RadioFoundry stores an "open-firmware" codeplug image — a layout inherited from other
radios, described in `dm32uv-rf-format.md` — and its tools address it as those radios do.
On the DM-32UV the whole image sits **0x700000 (7 MB) up** in the 16 MB data flash, and the
CPS shim takes **physical** data-flash addresses:

```
wire address = image address + 0x700000
```

| Data flash | Holds | plugmatic |
|---|---|---|
| 0x000000–0x6FFFFF | Baofeng's own data: the **stock codeplug**, the **factory calibration**, the stock contact database | never addressed |
| 0x700000–0x70FFFF | image 0x00000–0x0FFFF ("EEPROM" half) | read, written |
| 0x710000–0x71FFFF | a calibration copy, RadioFoundry's settings store and its journal | never addressed |
| 0x720000–0xEFFFFF | image 0x20000… ("flash" half; plugmatic uses up to image 0xAEE60) | read, written |
| 0xF00000–0xFFFFFF | reserved for a future native codeplug | never addressed |

(source: rf-spec `open-firmware-cps.md` §7.4, rf-src `boards/dm32/board.c` flash map,
rf-client `--offset 0x700000`; verified: cross)

Image addresses 0x10000–0x1FFFF are a hole: on the wire they would be the radio's own
storage. No region plugmatic reads or writes touches them (format §1).

### 5.1 Read — `R` area 1

Request (8 B): `52 01` + address (u32 BE) + length (u16 BE).
Reply: `52` + length returned (u16 BE) + data, or a lone `2D` if refused.

- plugmatic asks **512 bytes** at a time, the size RadioFoundry's own migration tool uses
  for bulk reads over this cable. The firmware allows up to 32768; older builds clip a
  reply at 2045. A returned length other than the one asked is an error.
- A read needs no session opening. The reference client sends several `C` requests first
  (a screen, an LED, "save settings"); on RadioFoundry all but the save do nothing, and the
  save is not needed to read a codeplug. plugmatic sends none of them.
- A range running off the end of the flash is refused before any data is sent.

(source: rf-spec; block size from rf-client's migration tool; verified: **hw** — 255
requests of up to 512 bytes, no opening, a full read in 14 s; three consecutive reads
byte-identical.)

### 5.2 The live VFO

Reads covering the VFO A record (image 0x7590, 56 bytes) can return the VFO **as it
stands**, not the stored bytes: when the radio has VFO settings of its own it builds the
record from them on every read. It then never compares equal to what was written, and is
masked wherever plugmatic compares (format §7). (source: rf-src `core/cps/`, rf-client
masks the same record; verified: cross. **Not observed**: our radio returned the same bytes
for that record in every read, and they are not a channel record at all — format §11.)

## 6. Write — `X`

A write goes one 4 KiB sector at a time, staged in the radio and stored only on commit:

| Request | Bytes | Reply | Effect |
|---|---|---|---|
| prepare | `58 01` + sector (u24 BE) = wire address / 4096 | `58 01` | the radio loads the sector into a buffer |
| data | `58 02` + address (u32 BE) + length (u16 BE) + data | `58 02` | merged into the buffer; bytes outside the sector are ignored |
| commit | `58 03` | `58 03` | the sector is written through the radio's journal and verified, about 100 ms |

A refusal is a lone `2D`, and drops the staged sector. A prepare while a sector is already
staged is refused **and drops the old one**, so after a refusal the prepare is sent once
more before it is believed.

- plugmatic sends data **32 bytes** at a time, as the reference client and the editor the
  layout came from do. The radio's request buffer would take more; nothing larger has been
  tested by anyone.
- Only the bytes of a sector that lie inside a write region are sent. The rest of the
  sector keeps what the radio loaded at prepare.
- After the commit the region's part of the sector is **read back and compared** (VFO A
  aside). An acknowledgement alone is not evidence: noise inside a data block changes its
  bytes without any error on the wire.
- `W` is not `X`. On this radio `W` is acknowledged and does nothing. Never sent.

(source: rf-spec + rf-client; verified: **hw** — §9 gate 6. Prepare is acknowledged in
about 12 ms, each data block in about 12 ms, the commit in about 155 ms; a whole sector
takes about 2 s with its read-back.)

### 6.1 What may be written (I8)

Checked for every sector before the first byte of a write goes out:

1. the bytes lie inside a **write region** (format §1) — the read regions less the settings
   area at image 0xE000, which plugmatic never writes (format §8); and
2. the sector's wire address is inside 0x700000–0x70FFFF or 0x720000–0xEFFFFF.

Anything else is refused by the protocol layer. The radio enforces the same boundary itself
and refuses a prepare outside its image; that is a backstop, not the plan.

No bootloader, update-mode or firmware sequence exists in this codebase (D14), and nothing
outside §3–§6 of this document is ever transmitted.

### 6.2 Write plan

With the image just read from the radio as a baseline, only sectors whose region bytes
differ are sent. With no baseline, every sector of every write region is. A no-op write
sends nothing at all.

### 6.3 Ending a write

`43 05` (`C 5`) → `2D`. The radio drops any staged sector and, if anything was committed,
**re-reads its codeplug without restarting**. plugmatic sends it after the last sector, and
again at teardown if any CPS request followed.

**No reboot is requested.** The layout's own tools finish with `C 6 0` (save and reboot);
RadioFoundry does not need it, and its editor does not use it. `C 6 x` is never sent.

Reads, the write and the verifying read share one serial session, as on the stock radio.

(source: rf-spec `cps-protocol.md` §2.3–§2.4 and the user manual's "loads the new codeplug
without restarting"; verified: **hw** for the exchange — `2D` within 25 ms, and the
verifying read that follows immediately is answered normally. What the radio's screen does
at that moment has not been watched.)

### 6.4 When every write is refused

While RadioFoundry's settings region still holds the stock firmware's data, the radio
refuses **every** prepare, because a commit would erase what is there. Reads still work.
The cure is RadioFoundry's own: "Prepare Radio" in its Codeplug Editor, which its installer
normally does at install time. plugmatic does not do it — it erases a region this project
has no business writing — and says so in the error. (source: rf-spec; verified: pending)

## 7. Error handling (ours, asserted by FakeRadioFoundry tests)

- Timeouts: 2 s for a reply, 6 s for a commit acknowledgement.
- **Reads are retried** up to twice. Before each retry: wait 100 ms, discard input until
  the line is quiet. A read changes nothing and can always be asked again.
- **A sector write is retried** up to twice, whole: prepare, data, commit, read back. This
  is a deliberate difference from `dm32uv-protocol.md` §8, which forbids retrying a write
  frame. There a frame goes straight to flash and a repeat cannot be told from a duplicate.
  Here nothing reaches flash before the commit, a fresh prepare discards a half-sent
  attempt, and the commit is journaled — a sector is the old one or the new one, never a
  mixture. Sending the same sector again is the same operation.
- A read-back that still differs after the retries aborts the write. The run's
  `pre-write.bin` is the recovery asset, as everywhere else.
- All traffic is hex-dumped to the run's `transfer.log`.

## 8. What plugmatic deliberately does not do

| Not done | Why |
|---|---|
| `C 0`–`C 4`, `C 6 x` | Screen, LED, save and reboot requests. None is needed; two of them restart the radio. |
| Writing the settings area (image 0xE000) | RadioFoundry's own keyed settings (format §8). |
| Reading the DMR ID database (above the codeplug in the image's second half) | Megabytes over a 115200 link, and not a codeplug. |
| Areas 5 (MCU ROM) and 10 (flash security registers, calibration included) | Firmware and factory data. |
| `D`, `0xE0`, any debug-link command but `VERSION` | Not programming. |

## 9. Bring-up ladder — status

Run directories are under `~/Plugmatic/radios/dm32uv-rf/` (times UTC, 2026-12-15).

| # | Gate | Status |
|---|---|---|
| 0 | Intake: facts and their sources | done — this document |
| 1 | Registered, build-only: `plugmatic build --radio dm32uv-rf` | done, no radio needed |
| 2 | `plugmatic dev identify --radio dm32uv-rf` returns `DM-32UV` | **passed** — `20261215_073425` |
| 3 | `plugmatic dev dump` three times, byte-identical | **passed** — `…_073439`, `…_073500`, `…_073515`, one SHA-256 |
| 4 | `plugmatic dev decode` of that image | decodes cleanly: 84 channels, 17 zones, 51 contacts, 1 group list, the radio's own name and ID. **Not yet compared with the radio's screen by the operator.** |
| 5 | Conformance with a real image present | **passed**; re-encoding the decoded image over itself changes 0 bytes |
| 6 | No-op writeback, then one changed byte and back | **passed** — see below |
| 7 | Anchors read off the radio's screen (format §10) | **passed** — `…_155436`, below; fifteen anchors in `Dm32uvRfCodec.Anchors` with gate 8's |
| 8 | Encoded channels written, confirmed on the screen, read back; then `profiles/new-radio-tests.yaml` via `plugmatic dev writeplug` | **passed** — gate 7's eleven channels, then the fixture (`…_160733`, 28 channels, six zones, no power step clamped) written by `dev writeplug`, `…_165907`, below, and read off the screen as labelled (format §10) |
| 9 | A full generated plug written and read back; `SupportsWrite => true` | **passed** — `…_181449`, below |

**Gate 2, first attempt (06:09):** three `VERSION` frames, no reply; `dev handshake-sweep`
at 115200 across all four DTR/RTS states then got no answer to `rfoundry-debug`,
`rfoundry-info` or the stock `dm32-psearch`. The radio was not connected. Kept here because
that is what a dead link looks like on this radio: silence to all three openers.

**Gate 6.**

1. *No-op* (`…_073802`): `dev writeback` of the gate-3 image. 511 reads, **no `X` request
   at all**, verification passed. As on every radio this proves only that nothing is sent
   when nothing differs.
2. *Mutation* (`…_073853`): the same image with one byte changed, image 0x9D800 `FF` → `5A`
   — inside an unused channel record of bank 2, in a sector (0x9D000) that was entirely
   erased and whose bank's in-use bitmap is clear. One sector went out: prepare `58 01 00 07
   9D`, 128 data blocks, commit, read-back, `C 5`.
3. *Seen from a new session* (`…_073935`): a full dump differs from the gate-3 image in
   **exactly one byte**, that one. The comparison is over every region of the image, which
   is the whole neighbourhood plugmatic can see.
4. *Restore* (`…_073949`): writeback of the gate-3 image, one sector; a further full dump
   (`…_074019`) is **byte-identical to the gate-3 image**. So the commit erases as well as
   programs: `5A` → `FF` sets bits, which programming alone cannot.

Not checked by this gate, and said so: the flash outside the image (Baofeng's data below
0x700000, the radio's own storage at 0x710000) was not read before or after. The radio's
journal is in the latter and is expected to change. Reading 16 MB at this speed takes about
25 minutes a pass; the evidence that those addresses are safe is that nothing plugmatic
sends names them (§6.1) and the firmware refuses them.

**Gate 7, the write of the test channels (15:54).** The gate-3 image plus eleven channels
in free slots (84–93 and 128) and one zone, `PM TEST`, encoded by `Dm32uvRfCodec` over the
radio's own image: 520 bytes changed, in four sectors — 0x3000 (bank 0's bitmap), 0x4000
(the records), 0x8000 (zone bitmap and record), 0x9B000 (bank 1's bitmap and slot 128).
Three of the four also hold the operator's own channels and zones, so this is the first
write of **sectors holding live data**. A dump just before (`…_155413`) showed the radio
unchanged since gate 3. `dev writeback` (`…_155436`) sent prepares for exactly those four
sectors, `58 01 00 07 03`, `…04`, `…08`, `…9B`, 512 data blocks, four commits and `C 5`;
its read-back verified. A dump from a new session (`…_155517`) equals the test image byte
for byte and differs from the gate-3 image in those 520 bytes only. The 84 channel records
that were there before are untouched.

The operator read the channels off the screen (format §10). A writeback of the gate-3 image
(`…_160626`) then took them off again, four sectors, and a dump (`…_160703`) is
**byte-identical to the gate-3 image**.

**Gate 8, the fixture (16:59).** The first whole plug: `plugmatic build --profile
profiles/new-radio-tests.yaml` encoded over the radio's own image and written by `dev
writeplug` (`…_165907`). 84 channels became 28, 17 zones 6, 51 contacts 3. Four sectors
went out — 0x3000, 0x8000, 0xA7000, 0xAD000 — 1472 bytes changed; the read-back verified
and a dump from a new session (`…_165949`) equals the generated image. Sector 0x4000 was
not sent: the records it held for slots 39–83 are still there, unmarked in the bitmap.

**Gate 9, a full plug (18:14).** `plugmatic build --radio dm32uv-rf --location 80525`
with live provider data (`…_181410`): 312 channels (188 DMR, 124 FM) in banks 0–2, 41
zones, 41 contacts, 1 group list. `dev writeplug` (`…_181449`) wrote it over the fixture:
ten sectors — 0x3000, 0x4000, 0x5000, 0x8000, 0x9000, 0x9B000, 0x9C000, 0x9D000, 0xA7000,
0xAD000 — each prepared, filled, committed and read back; the flow's own comparison of
what the radio then held against the plug passed, and a dump from a new session
(`…_181547`) equals the generated image byte for byte. It is the first write to reach
banks 1 and 2 in bulk and the first to span more than four sectors. The plug was left on
the radio at the operator's request. `SupportsWrite` was turned on after this, not before.

## 10. Open questions and source conflicts

1. ~~Radio type 6 or 11.~~ **Resolved on hardware: 6.** The reference client's table, which
   names 11 "DM-32UV", does not describe this build. plugmatic gates on neither.
2. ~~Reading with no session opening.~~ **Resolved: works.** Identify, three full reads and
   two writes were done without a single `C` request before them.
3. ~~Control lines.~~ **Resolved:** DTR on, RTS off is answered.
4. ~~How long the radio is busy after `C 5`.~~ **Resolved for the wire:** not measurably.
   The read that follows a reload is answered at once.
5. RadioFoundry lists the DM-32UV's host link dropping while its UI runs as an open fault
   on some builds. A link that dies mid-session is that, not this protocol. Not seen in
   twenty sessions.
6. ~~A write of a sector that holds live data.~~ **Resolved:** the gate-7 write rewrote
   three such sectors and every byte it was not asked to change came back as it was.
