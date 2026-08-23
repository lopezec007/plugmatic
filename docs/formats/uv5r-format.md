# Baofeng UV-5RA — codeplug format

Normative for `Plugmatic.Radios.Uv5r/Format`. Derived from this radio's own image, which
`plugmatic dev dump` reproduces byte-for-byte against the one CHIRP saved from it
(`uv5r-protocol.md` §6). Facts carry `source:` / `verified:`; CHIRP's source was not read.

## 1. Limits

| Property | Value | verified |
|---|---|---|
| Memories | 128 | hw |
| Zones / contacts / group lists / scan lists | none — the radio has no such concept | hw |
| Digital | none — analog FM only | hw |
| Channel name field | 16 bytes stored, **7 characters** usable on the display | hw (stored), display width from the radio |
| TX bands | 136-174 MHz, 400-520 MHz | published |
| Image | two regions packed back to back, 6,464 bytes | hw |

## 2. Channels

**Records**: `0x0000 + n × 0x10`, n = 0…127. The radio numbers its memories **from zero on the
display**, so slot `n` is the channel the operator sees as `n` — slot 44 is channel 44, not 45.
(verified: hw — `KD0SSP` at slot 44 and `W9SL` at slot 100 were found under exactly those
numbers.) Anything shown to a person must use that numbering, or it sends them to the wrong
memory.
**Names**: `0x1000 + n × 0x10`, ASCII, `0xFF`-padded. The two tables run in parallel — the
non-`0xFF` runs in this radio's image mirror each other exactly at +0x1000. (verified: hw.)

An **unused channel is `0xFF` throughout**, both record and name. (verified: hw — channels
32-39 and 47-49 of this radio.)

| Off | Size | Field |
|---|---|---|
| 0x00 | 4 | RX frequency — BCD, **least-significant byte first**, unit 10 Hz |
| 0x04 | 4 | TX frequency, same encoding |
| 0x08 | 2 | RX tone (decode/squelch), u16 LE (§2.1) — (verified: hw, §2.1) |
| 0x0A | 2 | TX tone (encode), u16 LE — (verified: hw, §2.1) |
| 0x0C | 1 | unknown — `0x00` on every channel of this radio; carried forward untouched |
| 0x0D | 1 | unknown — `0x00` on every channel; carried forward untouched |
| 0x0E | 1 | bit 0 = **low power** (verified: hw, §2.2) |
| 0x0F | 1 | bit 6 = **wide bandwidth** (verified: hw, §2.2); bit 2 set on every channel, meaning unknown |

Frequency encoding verified against known values: `50 62 25 46` → 462.5625 MHz (GMRS 1),
`50 55 24 16` → 162.4 MHz (NOAA 2). Every one of this radio's 47 channels decodes to a
frequency that matches its name.

### 2.1 Tones

One u16 carrying two different things, in ranges that do not overlap:

| Value | Meaning |
|---|---|
| `0` | no tone |
| `1`…`104` | **one-based index into the standard DCS code table** — 47 is D263, the 47th code |
| `670`…`2541` | CTCSS, tenths of a Hz — 1273 is 127.3 |

(verified: hw, all four off the radio's display. DCS from `RU-High`, which shows **D263** and
stores 47, and `RU-Low`, which shows **D445** and stores 71 — the 47th and 71st codes. CTCSS
from channel 44 `KD0SSP`, which shows **225.7** and stores 2257, and channel 100 `W9SL`, which
shows **77.0** and stores 770 — the top and bottom of the range in use.)

An earlier version of this section claimed CTCSS was verified on the strength of "six distinct
standard tones in this radio's codeplug". That is the image agreeing with a table of plausible
values, not a reading, and it would have held just as well if the field had meant something
else entirely. It is recorded here because the claim survived several passes unchallenged.

**Which field is which is part of the same reading.** Both CTCSS channels showed their tone
under the transmit tone with the receive tone off, which is what fixes `0x08` as RX and `0x0A`
as TX. Nothing in the data could have settled it: every channel of every codeplug seen so far
— including the operator's own, from before this tool touched the radio — carries its tone in
`0x0A` with `0x08` zero, so a swap would have round-tripped byte-exactly and passed every
check in the suite while transmitting no tone at all.

Because DCS is an *index* rather than the code itself, the two ranges cannot collide and
there is nothing to disambiguate.

**This was wrong the first time.** The field was read as the octal digits, so 47 decoded to
D047 and D047 would have been written back as 47 — which the radio reads as D263. Encode and
decode shared the mistake, agreed with each other perfectly, and round-tripped byte-exactly
the whole time. Exactly the failure the AnyTone CTCSS table produced, and again only the
radio's display could settle it. The order of `DcsCodes` is therefore load-bearing: sorting
or deduplicating it silently changes what every DCS channel means.

**Inverted DCS is still VERIFY** — nothing in this radio's codeplug uses it, so the
representation is unknown. `Encode` refuses it rather than guess.

### 2.2 Power and bandwidth

Derived from the data rather than assumed, and the split is exactly the regulatory one:

| Channels | 0x0E bit 0 | 0x0F bit 6 |
|---|---|---|
| GMRS 462 MHz main and interstitial, NOAA, GMRS repeater pairs | 0 (high) | 1 (wide) |
| GMRS 467 MHz interstitials (FRS, 0.5 W narrow) | **1 (low)** | **0 (narrow)** |

The radio has two power levels, not four: `Low` maps to bit 0 set, everything else clear.

### 2.3 Receive-only — TX field of `FF FF FF FF`

A receive-only channel has **`FF FF FF FF` in its TX frequency field** and is otherwise
untouched — same RX, same tones, same flag bytes.

(verified: hw — two channels, `NOAA 1` and `GMRS05`, set to duplex=off in CHIRP and written.
Across the whole 6,464-byte image exactly 9 bytes moved: those two 4-byte TX fields, plus one
unrelated settings byte at `0x0E76`. Nothing else in either record changed.)

This is the safety-critical field: the builder marks NOAA receive-only under I4 and the
467 MHz GMRS interstitials under D9, and encoding either as transmit-capable would put a
transmit-enabled channel on a weather or FRS frequency. It was the last thing blocking write
support, and was deliberately left refusing rather than guessed at until this example
existed.

## 3. Everything else is carried forward

Beyond the two channel tables, this radio's image holds settings, VFO state and the
power-on messages (`0x1ED0` reads `140902N`, `WELCOME`, `N5R-20 BFB297`). None of it is
modelled. `Encode` therefore **requires a base image** and rewrites only the 128 channel
records and their names, exactly as the AnyTone and DM-32UV codecs do for their unmodelled
regions.

The protocol additionally never writes `0x0CF0-0x0D00` or `0x0DF0-0x0E00`
(`uv5r-protocol.md` §4), so those survive regardless.

## 4. Hardware verification log

| Date | Fact | Result |
|---|---|---|
| 2026-08-22 | Channel record and name table layout, 128 entries | **verified** — all 47 used channels decode to frequencies matching their names |
| 2026-08-22 | BCD frequency encoding, LSB first, unit 10 Hz | **verified** |
| 2026-08-23 | CTCSS as tenths of a Hz | **verified** — channel 44 `KD0SSP` shows 225.7 storing 2257, channel 100 `W9SL` shows 77.0 storing 770 (supersedes a 2026-08-22 claim resting only on six values in the image being standard tones) |
| 2026-08-23 | `0x08` is RX tone, `0x0A` is TX tone | **verified** — both CTCSS channels show the tone under TX with RX off; no image could have settled this |
| 2026-08-23 | Memories are numbered from zero on the display | **verified** — slots 44 and 100 appear as channels 44 and 100 |
| 2026-08-22 | Low-power bit (0x0E b0), wide bit (0x0F b6) | **verified** — splits exactly along the GMRS 462/467 regulatory line |
| 2026-08-22 | Receive-only = `FF FF FF FF` TX field | **verified** — CHIRP-written example, 9 bytes moved image-wide |
| 2026-08-22 | Write framing, ladder step 4 | **verified** — probe landed and restored on an unused slot |
| 2026-08-22 | Full generated plug written | **verified** — 110 channels, read-back matches, NOAA and 467 MHz all receive-only |
| 2026-08-22 | DCS is a one-based index into the standard table | **verified** — D263 stored as 47 and D445 as 71, read off the radio's display |
| — | Inverted DCS | **VERIFY** (§2.1) — nothing in this radio uses it |
