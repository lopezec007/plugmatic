# DM-32UV on RadioFoundry firmware — Codeplug Binary Format (normative)

Status: **decode checked against one real image; tones, power, bandwidth, offsets,
receive-only and DMR channels checked against the screen (2026-12-15, §10).** The image
read from our radio (protocol §9) was written by RadioFoundry's own tools, and §11 lists
what it showed. §10 is what the radio made of eleven records plugmatic wrote and then of a
whole plug it generated, and what that leaves open.
Annotation scheme and sources are those of `dm32uv-rf-protocol.md`: `rf-spec`
(`docs/spec/open-firmware-cps.md` §7 unless another file is named), `rf-src`
(`core/codeplug/codeplug.c`, `boards/dm32/`), `rf-client` (`tools/cps_client.py`), all MIT,
all at commit `59fa5a15`; `verified:` `cross` / `hw` / `pending`. Facts only, in our words.

The codec in `Plugmatic.Radios.Dm32uvRf/Format` implements THIS document; code comments cite
sections as `[format §N]`.

---

## 0. Overview

RadioFoundry does not use Baofeng's codeplug. It keeps its own, in the "open-firmware"
layout several other DMR handhelds share, and leaves Baofeng's untouched lower in the flash
(protocol §5). So:

- **Nothing in `dm32uv-format.md` applies.** Record sizes, addresses, encodings and limits
  all differ. An image from one firmware cannot be decoded as the other's, and the two
  image sizes differ so that neither codec will accept the other's file.
- **The codeplug the radio had on Baofeng's firmware is not in this image.** It is still in
  the radio, unread by plugmatic's RadioFoundry driver, and the backups in
  `~/Plugmatic/radios/dm32uv/` remain the record of it.

Limits (source: rf-spec; verified: cross with rf-src where a count is a loop bound):

| | Limit |
|---|---|
| Channels | 1024, in 8 banks of 128 |
| Zones | 68, of up to 80 channels |
| Contacts | 1024 |
| RX group lists | 76, of up to 32 contacts |
| Names | 16 characters; the radio's own name 8 |
| Scan lists | none — the layout has no such record. A scan is of the current zone (§3.4) |
| Transmit bands | 136–174 MHz, 400–480 MHz (rf-src `boards/dm32/board.c`, the bands it has power levels for; verified: pending) |

## 1. Image container and regions

An image file is exactly **0x120000 bytes**. File offset = image address = the address
RadioFoundry's own tools use; bytes no region covers are 0xFF. (source: rf-client's file
convention; verified: pending)

| Region | Image address | Read | Written |
|---|---|---|---|
| Device info, general settings, and the records up to 0x6060 (incl. channel bank 0) | 0x00080–0x06060 | yes | yes |
| Quick keys, VFOs, zones | 0x07500–0x0B000 | yes | yes |
| **Settings area** (§8) | 0x0E000–0x0F000 | yes | **never** |
| Custom data | 0x20000–0x211A0 | yes | yes |
| Channel banks 1–7, contacts, RX group lists | 0x9B000–0xAEE60 | yes | yes |

These are the reference client's "radio" set of regions, which is what its editor reads and
writes for a codeplug. The DMR ID database, which sits above the codeplug in the second
half, is not part of it and is not read.
Image 0x10000–0x1FFFF is not an image address at all on this radio (protocol §5).

Addresses in the second half follow the specification's "flash image" addresses plus
0x20000: its contacts at "flash 0x87620" are image 0xA7620 here.

Each read-region sector is also stashed verbatim in the IR's `RawBlocks`, so a plug decoded
from an image carries the bytes this codec does not model.

## 2. General settings

| Image address | Size | Field | Encoding |
|---|---|---|---|
| 0x00E0 | 8 | Radio name (callsign) | ASCII, 0xFF padded |
| 0x00E8 | 4 | DMR ID | 8 BCD digits, **big-endian**: 3121234 → `03 12 12 34` |

(source: rf-spec §7.3.2; verified: cross with rf-src)

Encode: the DMR ID is written only when the plug carries one, as on the stock radio — a
plug with no ID leaves the radio's own. The name is cut to 8 characters. Nothing else in
this block is modelled; it is carried over from the base image.

## 3. Channels

56-byte records in 8 banks of 128. Each bank is a 16-byte in-use bitmap followed by its
records; bit `k % 8` of byte `k / 8` marks the bank's channel `k` (0-based).

| Bank | Bitmap | Records |
|---|---|---|
| 0 (channels 1–128) | 0x3780 | 0x3790 |
| 1–7 (channels 129–1024) | 0x9B1B0 + (bank−1) × 0x1C10 | bitmap + 0x10 |

A channel exists when its bit is set **and** both frequencies are valid BCD and non-zero.
The second test matters: on an erased image every bitmap is 0xFF, marking 1,024 records
that are not there, and the radio counts such records as *bad* when deciding whether the
codeplug is its own. **Encode therefore clears all eight bitmaps and sets exactly the bits
of the channels written.** (source: rf-spec §7.3.3, rf-src; verified: cross)

| Offset | Size | Field | Modelled |
|---|---|---|---|
| 0x00 | 16 | Name, 0xFF padded (§9) | yes |
| 0x10 | 4 | RX frequency: BCD of 10 Hz units, as a little-endian word. 438.500 MHz = 43850000 → `00 00 85 43` | yes |
| 0x14 | 4 | TX frequency, same | yes |
| 0x18 | 1 | Mode: 0 FM, 1 DMR | yes |
| 0x19 | 1 | Power (§3.2) | yes |
| 0x1A | 1 | part of a fixed location | kept |
| 0x1B | 1 | Transmit time-out in 15 s units; 0 = the radio's own setting | kept |
| 0x1C–0x1F, 0x24 | | rest of the fixed location | kept |
| 0x20 | 2 | RX tone (§3.1) | yes |
| 0x22 | 2 | TX tone | yes |
| 0x25, 0x2A | 1 each | single-frequency-repeater options; 0x2A bit 6 = 1750 Hz tone burst | kept |
| 0x26 | 1 | flags: bit 7 per-channel DMR ID present, bit 6 no beep, bit 5 no power saving, bit 3 use the location, bit 2 force direct mode, bit 1 SFR, bit 0 roaming | kept |
| 0x27 | 3 | per-channel DMR ID; `00 16 00` when unset | kept |
| 0x2B | 1 | RX group list, 1-based slot, 0 = none | yes |
| 0x2C | 1 | Color code 0–15 | yes |
| 0x2D | 1 | APRS configuration, 0 = none | kept |
| 0x2E | 2 | TX contact, 1-based slot, little-endian, 0 = none | yes |
| 0x30 | 1 | talker-alias flags | kept |
| 0x31 | 1 | bit 6 = timeslot 2 (clear = 1) | bit 6 |
| 0x32 | 1 | squelch-tail flags | kept |
| 0x33 | 1 | bit 6 VOX, bit 5 / bit 4 scan skip, **bit 2 receive only**, **bit 1 25 kHz** (clear = 12.5 kHz) | bits 2, 1 |
| 0x34–0x36 | | VFO-only fields | kept |
| 0x37 | 1 | Squelch: 0 = the radio's default, 1–21 a level | kept |

"kept": carried byte-for-byte from the record the channel was decoded from. A channel with
no such record (generated, or added) starts from the layout's own defaults — name 0xFF,
tones 0xFFFF, `00 16 00` at 0x27, everything else zero — **never from whatever the slot
held**. An erased slot is 0xFF throughout, and a record inheriting that would have every
flag set and a time-out of 63 minutes.

A channel keeps the slot it was read from (`MemoryIndex`, 0-based); one without takes the
lowest free slot. The IR's order is the slot order.

Not representable, and refused at encode rather than approximated: analog modes other than
FM, and channel kinds other than analog and DMR.

### 3.1 Tones

One little-endian word per direction.

| Word | Meaning |
|---|---|
| 0xFFFF or 0x0000 | none |
| bits 15–14 clear | CTCSS: BCD of tenths of a hertz. 88.5 Hz = 0x0885, 254.1 Hz = 0x2541 |
| bit 15 set | DCS; bit 14 set = inverted. The low 12 bits are the code's three octal digits written as hex digits: D023N = 0x8023, D023I = 0xC023 |

A word whose digits are not valid for its kind decodes as "none". Encode writes a tone word
only when the decoded value differs from the wanted one, so a stored 0x0000 stays 0x0000.
(source: rf-spec; verified: cross with rf-src, and **hw** for 0x0885, 0x1000, 0x8023 and
0xC023, including which word is transmit and the sense of bit 14 — §10.)

### 3.2 Power

The byte is a ten-step scale shared across radios, not a level number:

| Byte | Meaning |
|---|---|
| 0 | "radio default": whatever the radio's own Default Power setting says (1 W as shipped) |
| 1–10 | spread over this radio's levels: level = ((byte − 1) × 4 + 4) / 9, integer division; bytes above 10 read as 10 |

The DM-32UV has **five** levels, so two bytes reach each, and the firmware writes the lower
of the pair except at the top:

| IR level | Power | Bytes that read as it | Byte written |
|---|---|---|---|
| ExtraLow | 0.5 W | 1, 2 | 1 |
| Low | 1 W | 3, 4 | 3 |
| Medium | 2.5 W | 5, 6 | 6 |
| High | 5 W | 7, 8 | 8 |
| Turbo | 8 W on UHF, 9 W on VHF | 9, 10 | 10 |

(source: rf-src for both directions of the mapping and the level count; wattages from
rf-spec `hardware-dm32.md` and the user manual; verified: **hw** — the five written bytes
each showed the level in this table, and the radio's own power menu lists these wattages,
8 W on UHF and 9 W on VHF — §10. The menu's sixth entry, "Radio's", is taken to be byte 0;
no channel was written with it. Bytes 0, 2, 4, 5, 7 and 9 are cross only.)

Rules the codec follows:

- **Byte 0 decodes as Low** (1 W, its shipped meaning) and is **preserved** when a decoded
  channel is written back at the level it decoded to. Its true meaning is a menu setting
  plugmatic cannot see.
- **A channel with no record never gets byte 0.** A generated channel's power is a decision
  — the 0.5 W GMRS interstitials above all — and must not be handed to a menu.
- `Capabilities.PowerSteps` lists Turbo at 8 W, the lower of its two outputs, so a wattage
  limit is tested against a figure the radio does not exceed on UHF. On VHF the same step is
  9 W; nothing plugmatic generates is limited between 8 and 9 W.
- The spread depends on the firmware's level count. A RadioFoundry build with a different
  count reads these same bytes as different powers. The table is this commit's.

Another editor's convention for the same scale (1 min, 3 low, 6 mid, 9 high, 10 max) puts
"high" at 9, which this radio reads as its top level. That is why the written bytes come
from the firmware and not from that table.

### 3.3 Receive-only

Bit 2 of 0x33. The record always holds a TX frequency, so an IR channel with no TX
frequency is stored with its RX frequency in both fields **and** the bit set; it reads back
as receive-only with TX = RX. A channel must never become able to transmit by being encoded.

### 3.4 Scanning: the zone is the list

There are no scan lists to fill and no cap on how many channels one holds. Started on a
channel, a scan visits **every member of the current zone, in zone order**, from the
channel it started on, and passes over a member whose record has bit 5 of 0x33 set
("zone scan skip"). FM and DMR members can be mixed. Bit 4 is the same idea for a scan of
all channels. (source: rf-spec `docs/user/12-scan.md` and §7 of the layout; verified: cross
with rf-src, where a zone scan leaves out a member whose record has that bit. **Not hw**:
nobody has run a scan on our radio, and RadioFoundry's own radio table says scan is not yet
checked on the DM-32UV.)

What that means for a plug, against `dm32uv-format.md`'s 31 lists of 16:

- Nothing is generated. `Capabilities.ScansWholeZone` is set, `MaxScanLists` is 0, and a
  channel's `ScanListName` has nowhere to go and is not stored.
- A zone's order is its scan order, and its size is the length of a pass: up to 80 stops.
- Both skip bits are **kept** on a decoded channel and **clear** on a new one, so every
  channel plugmatic generates is scanned with its zone. The IR has no field for them;
  setting one is done on the radio (channel edit, "Scan") or in RadioFoundry's editor.

## 4. Zones

| Image address | Size | Content |
|---|---|---|
| 0x8010 | 0x20 | in-use bitmap, bit `n % 8` of byte `n / 8` |
| 0x8030 | 68 × 0xB0 | records, to 0xAEF0 |

Record: name (16, 0xFF padded), then 80 channel **numbers** (little-endian, 1-based = slot
+ 1); the first 0 ends the list. A number naming an empty channel is skipped, as the radio
skips it. (source: rf-spec §7.3.4; verified: cross)

**An older layout exists**: 0x30-byte records of 16 channels at the same address. The radio
tells them apart by the byte at **0x806F** — in the old layout the last character of the
second zone's name (a character or 0xFF padding), in the current one the high byte of a
channel number, which cannot exceed 4. A value above 4 means the old layout. plugmatic reads
either and **always writes the current one**; when the base image was in the old layout the
whole zone table is erased first, so no half-record of it survives under the new ones.
(source: rf-src; verified: pending)

Encode clears the bitmap and packs zones into slots 0…N−1 in IR order, zero-filling each
member list after its last channel.

## 5. Contacts

1,024 records of 24 bytes at **0xA7620**.

| Offset | Size | Field |
|---|---|---|
| 0x00 | 16 | Name, 0xFF padded. 0xFF in the first byte = empty slot |
| 0x10 | 4 | ID: 8 BCD digits, big-endian (3108 → `00 00 31 08`) |
| 0x14 | 1 | 0 group, 1 private, 2 all-call; 0xFF = empty slot |
| 0x15–0x16 | 2 | tone and ring options — kept |
| 0x17 | 1 | timeslot override; bit 0 set, or 0xFF, = none — kept, **0x01** in a new record (what every contact on our radio holds, §11) |

(source: rf-spec §7.3.5; verified: cross)

There is no bitmap. Channels and group lists refer to a contact by its 1-based slot, and the
IR refers to it by name, so encode **packs** contacts into slots 0…N−1 in IR order, erases
every other slot that was in use, and rewrites each reference with the contact's new slot.

## 6. RX group lists

| Image address | Size | Content |
|---|---|---|
| 0xAD620 | 76 (padded to 0x80) | one byte per list: 0 or 0xFF = unused, else **member count + 1** |
| 0xAD6A0 | 76 × 80 | name (16, 0xFF padded), then 32 contact slots (little-endian, 1-based; first 0 ends) |

(source: rf-spec §7.3.6; verified: cross)

**A member is a contact, not an ID.** On the stock firmware a list holds bare DMR IDs; here
it holds contact slots. A plug whose list names something that is not a contact cannot be
encoded, and encode refuses it by name rather than dropping the member — a list that
silently lost a talkgroup is a radio that silently stops hearing it.

Encode packs lists into slots 0…N−1 and writes 0 for every unused count byte (on an erased
image they are 0xFF).

## 7. The VFOs

VFO A at 0x7590 and VFO B after it are channel records in the layout. The radio may answer
reads of VFO A with its live state (protocol §5.2), so those 56 bytes are **excluded from
every comparison** — write verification and `Compare` alike. VFO B is ordinary stored data
and is compared. Neither is modelled; both travel with the base image, whatever they hold
(§11: on our radio, not channel records).

## 8. The settings area

Image 0xE000–0xEFFF holds RadioFoundry's own settings as keyed records under an `RFKV`
header: display, audio, keys, everything its menus set that the inherited layout has no
field for. plugmatic **reads it into the backup and never writes it**:

- it is not codeplug — writing an old copy would roll back settings the operator changed on
  the radio since;
- the radio guards it on its own terms (it keeps its copy when the incoming one is invalid
  or older), and a write path that depends on the other side's guard is not one;
- consequently `Compare` ignores it too, or every restore of an older backup would "fail".

A byte-exact restore of everything else is `write --image <run>/pre-write.bin`.

## 9. Names

16 bytes (the radio's own name: 8), padded with **0xFF**, not NUL and not spaces. Decode
stops at the first 0xFF or 0x00. Encode accepts 0x20–0xFE and refuses a name that does not
fit, rather than cutting it; an unchanged name is not rewritten, so its original padding
survives.

## 10. Anchors — what the screen said (hw, 2026-12-15)

Eleven channels this codec encoded were written into free slots (84–93 and 128) and a new
zone, `PM TEST`, by `dev writeback` (protocol §9, run `20261215_155436`), read off the
radio's screen by the operator, and then taken off again. `Dm32uvRfCodec.Anchors` holds the
readings; each one decodes the record that was on the radio.

| # | Channel | Bytes written | The radio showed |
|---|---|---|---|
| 1 | `PM P1`, `P3`, `P6`, `P8`, `P10` (446 MHz) | power byte 1, 3, 6, 8, 10 | 500 mW, 1 W, 2.5 W, 5 W, 8 W |
| 2 | the channel power menu | — | UHF: 500 mW, 1 W, 2.5 W, 5 W, 8 W, "Radio's". VHF: the same with 9 W for 8 W |
| 3 | `PM C885 WIDE` | words `00 10` at 0x20, `85 08` at 0x22; 0x33 bit 1 set | transmit 88.5, receive 100.0, 25 kHz |
| 4 | `PM D023N` / `PM D023I` | `FF FF` at 0x20; `23 80` / `23 C0` at 0x22 | transmit D023 normal / inverted, no receive code |
| 5 | `PM RXONLY` | 0x33 bit 2 set | PTT does not transmit |
| 6 | `PM DMR TS2 CC7` | 0x2B = 1, 0x2C = 7, 0x2E = `01 00`, 0x31 = 0x40 | timeslot 2, color code 7, contact `Colorado` (slot 0), list `RX All` (slot 0) |
| 7 | `PM BANK1` (slot 128) | bank 1 bitmap bit 0, first record of bank 1 | present in the zone |

The operator's report was that every channel read as expected, with the power menu's
entries given in full; rows 3–7 are that statement against the expectations put to them,
not seven separate transcriptions.

**The bring-up fixture.** `profiles/new-radio-tests.yaml` was then built for this radio
and written whole by `dev writeplug` (protocol §9, run `20261215_165907`): 28 channels in
six zones, 3 contacts, 1 group list, replacing everything the radio held. Each channel is
named for what the screen should show. The operator's report was that all of it read as
labelled; that is one statement about 28 channels, and six more anchors are recorded from
it on that footing.

| Zone | What it added to the table above |
|---|---|
| `Test CTCSS` | 67.0, 254.1 and 127.3 as transmit tones (words 0x0670, 0x2541, 0x1273); transmit 100.0 with receive 123.0; a tone in receive only |
| `Test DCS` | D754N, D754I, D263N (0x8754, 0xC754, 0x8263); transmit D023N with receive D754N |
| `Test DMR` | color code 15; a private-call contact; a seven-digit talkgroup ID |
| `Test Names` | a name of the full 16 characters |
| `Test Power` | the five levels on VHF, 9 W at the top |
| `Test RF` | 25 and 12.5 kHz; +600, −600 and an odd split; receive-only at 137.100, 147.525 and 479.975 MHz |

It also answers a question the sources left open: RadioFoundry judges a codeplug its own or
"foreign" by counting good and bad records (§3), and a plug generated entirely by plugmatic
was accepted with nothing reported amiss.

What is still not covered:

1. The wattages are what the menu names, not a measurement. `hardware-dm32.md` gives the
   top level as "set with a wattmeter" on its authors' radio; ours has its own calibration.
2. Power byte 0 ("Radio's") and the bytes this codec never writes (2, 4, 5, 7, 9).
3. Scanning (§3.4): nobody has run one on our radio.

## 11. What a real image showed (hw, 2026-12-15)

Read from our radio, which had been set up with RadioFoundry's own tools; never written by
plugmatic. Each line is an observation of stored bytes, not of radio behaviour.

| Observation | Bears on |
|---|---|
| Bank 0 bitmap `FF×10 0F 00…` = 84 bits; banks 1–7 all zero; 84 records decode. Bitmaps are exact, not erased | §3 |
| Every record: time-out 0, flag byte 0x26 = 0, `00 16 00` at 0x27, 0x2A = 0, squelch 0 | the defaults a new record is given, §3 |
| Mode/flag pairs: DMR with 0x33 = 0x00 (53), FM with 0x02 (28), FM with 0x00 (3). No record has bit 2 (receive-only) set | §3, §3.3 |
| 0x31 is 0x40 on 35 records and 0x00 on the rest, DMR only | timeslot bit, §3 |
| Power bytes: **9** on 82 records, 3 on 2. Byte 9 is one this codec never writes; it reads as the top level by §3.2 and is preserved on re-encode | §3.2 — and the first thing to read off the screen |
| Tone words seen: 0xFFFF; CTCSS 0x0825, 0x0885, 0x1000, 0x1035, 0x1109, 0x1230, 0x1273, 0x1318, 0x1514 (all standard tones as BCD tenths); DCS 0x8445, 0x8263 (standard codes, bit 15 set) | §3.1 |
| Zone bitmap `FF FF 01` = 17 zones; byte 0x806F = 0x00; names 0xFF padded; member lists zero-terminated | §4 |
| Three zones are in use and hold no channels | decoded as empty zones, which the validator reports; the image is faithful |
| 51 contacts, packed from slot 0; types 0 and 1; bytes 0x15–0x17 are `00 00 01` on every one | §5 |
| Two contacts share a name and an ID (slots 10 and 28) | the IR keys contacts by name: references resolve to the first, and none points at the second |
| Group-list count bytes: `06` for a list of five, `00` for the other 75, `FF` for the padding after them | §6 |
| Radio name at 0xE0 `FF`-padded, DMR ID at 0xE8 as big-endian BCD | §2 |
| Device info (0x80–0xDF), the settings area (0xE000–0xEFFF) and the custom data region are entirely 0xFF | §8: on this radio RadioFoundry's settings are evidently not kept in the image's settings area |
| **0x7590–0x75FF, both VFO records, hold 112 bytes that are not channel records** (no name, frequencies not BCD), identical in every read | §7 below |
| Decode → encode over the same image changes **0 bytes** | every "kept" and "written only if changed" rule in this document |

On the VFO bytes: plugmatic did not write them and does not know what did. They are carried,
never interpreted. The consequence to hold on to is the one in §7 — a write sends a sector's
bytes as the image has them, so an image is only ever written back to the radio it came
from with those bytes as read. The codec changes nothing in that sector (0x7000), so in
ordinary use it is never sent at all.
