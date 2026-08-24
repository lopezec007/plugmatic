# Kenwood TH-D75A — codeplug format

Established from an image read off this unit, cross-checked field by field against the radio's
own `ME` reports (§4) and against an independent decode of the same bytes. All 76 occupied
memories agree on frequency, offset, duplex, modulation, bandwidth and both tone fields.

Unit: TH-D75A, firmware 1.03, `TY K,4`.

---

## 1. Shape

A flat address space of **500,480 bytes** (`0x07A300`), transferred as 1,955 blocks of 256
bytes. No sections, no banks, no mirrored halves — plugmatic's image is exactly the bytes the
radio sends, in address order.

## 2. Volatile regions

One region is masked in `Compare`: the **two live VFO records at `0x000300`-`0x000350`**, in
the same 40-byte shape as a memory.

Bounded by evidence, which matters because masking is how a real write failure gets hidden.
Five consecutive reads with the radio idle are byte-identical, so nothing was masked on read
evidence alone. The mask went in only when the first full-plug write came back with nine
differing bytes, all inside those two records: an offset the radio cleared, a tuning step and
modulation it recomputed, and tone bytes it reset — with no operator action. Its extent is
what the radio itself reports: `FO 0` and `FO 1` are these two records byte for byte, and
`FO 2` onwards answer `N`.

Other regions do move with use — a status log carrying the battery voltage, and the list of
APRS stations heard on the air, both around `0x015000`. **They need no mask**, because they sit
inside the 14.2% of the image that nothing ever writes (protocol §6.3). A read taken 25 minutes
after another, with the radio in use between, differs by 211 bytes across those and the VFO.

### 2.1 A one-time reset is not a volatile region

The bytes between the VFO records and `0x0003B4` — per-band selection state — are deliberately
**not** masked, and the distinction is worth keeping straight.

Changing the codeplug's *contents* disturbs a byte or two there once, and `plugmatic write`
reports it. Two separate writes have done so: `0x000353` flipped `01`→`00` when a full profile
replaced the operator's own channels, and `0x00038A`-`0x00038B` moved when seven channels were
removed from that profile. Both times, writing the **same** plug again verified clean. So this
is not a region that drifts; it is the radio noticing that the memory it was parked on has
moved or gone, and adjusting — correct behaviour, and worth seeing rather than hiding.

The test that separates the two cases is cheap and should be the first thing tried: **write the
same image twice**. A volatile region differs both times; a one-time reset differs only on the
write that caused it. Masking the second kind would suppress exactly the signal that says a
codeplug replacement disturbed something.

That signal is not hypothetical. The AnyTone's "No Valid Chan!" bug was this same family of
per-slot selection state — and there the radio did *not* reset it, so a stale index survived
into a new codeplug and locked the menu out. This radio cleaning up after itself is the good
outcome, and the warning is how you know it happened.

## 3. Tables

| Table | Base | Stride | Count |
|---|---|---|---|
| Per-memory band/group | `0x2000` | 4 | 1000 |
| Channel records | `0x4000` | see §3.1 | 1000 |
| Channel names | `0x10000` | 16 | 1000 |
| Group (zone) names | `0x14800` | 16 | 30 + a fixed `Weather` |

### 3.1 Channel records are page-aligned, not a flat array

**Six 40-byte records per 256-byte page, then 16 bytes of padding.** A record never straddles
a page.

```
offset(n) = 0x4000 + (n / 6) * 256 + (n % 6) * 40
```

This is the most dangerous fact in the format, because the obvious wrong answer is *right for
the first six memories*. A flat stride of 40 agrees exactly through memory 5 and diverges at
memory 6, where it lands 16 bytes early — inside the previous record's callsign fields. It
does not fail; it produces channels that look like data. Found by searching for known
frequencies and noticing the run of `0xFF` at `0x40F0` that a flat layout has no explanation
for.

### 3.2 Names

16 bytes, NUL-padded, flat — 16 divides the page size so no padding is needed. A memory's name
is not in its record.

### 3.3 Band and group

Four bytes per memory:

| Offset | Meaning |
|---|---|
| 0 | band index — `0` VHF, `1` 220 MHz, `2` UHF, `4` below 30 MHz; **`0xFF` = memory empty** |
| 1 | always `0x00` |
| 2 | group index, `0`-`29` |
| 3 | always `0xFF` |

Located by an **offline differential**: changing one memory's group in a decoder's in-memory
image and diffing the bytes moved exactly one byte, and moving a second memory moved the byte
four along. No radio was involved, which is the cheapest possible way to find a field.

Byte 0 doubles as the in-use marker and is what the codec tests; the record itself is also
`0xFF`-filled when empty. All 999 assigned memories matched the mapping.

Groups default to `index / 100` and the operator reassigns from there — this unit has
memories 0-1 in group 1, 8-22 in group 2, 23-43 in group 3, 100-129 in group 4 and 130-131
in group 5, with the untouched remainder still following the default.

## 4. The channel record (40 bytes)

| Offset | Size | Field |
|---|---|---|
| 0 | 4 | receive frequency, u32 LE, Hz |
| 4 | 4 | offset **magnitude**, u32 LE, Hz |
| 8 | 1 | high nibble tuning step, low nibble split step |
| 9 | 1 | high nibble modulation (§4.2), low nibble unmodelled |
| 10 | 1 | tone-mode bits and duplex direction (§4.6) |
| 11 | 1 | CTCSS index, transmit |
| 12 | 1 | CTCSS index, receive |
| 13 | 1 | DCS index |
| 14 | 1 | high nibble cross-mode, low nibble constant `0xC` |
| 15 | 8 | UR call — the destination, `CQCQCQ` for a normal call |
| 23 | 8 | RPT1 — repeater callsign + module letter, or `DIRECT` |
| 31 | 8 | RPT2 — gateway callsign + `G`, or `DIRECT` |
| 39 | 1 | always `0x00` |

The transmit frequency is **computed**, not stored: the record holds the offset's magnitude
and its direction separately. A true split memory is not representable this way and none was
seen.

### 4.1 Bands

Transmit 144-148, 222-225, 430-450 MHz; receive 0.1-524 MHz on band B and 136-174 / 216-260 /
410-470 MHz on band A. [Kenwood TH-D75A published specifications, retrieved 2026-08-23]

`RxBands` declares **0.1-470 MHz**, which is the ceiling for a *memory channel* rather than
for the receiver. The two figures are both recorded here rather than averaged into one that
neither source states; plugmatic acts on the narrower claim because that is the one about the
thing it programs.

GMRS at 462/467 MHz is therefore **receive-only on a stock radio** — the first in this project
where the difference between "can receive" and "can transmit" has any effect.

### 4.1.1 The extended-transmit modification

This unit has had the MARS/CAP modification performed (resistor `R2` removed from the main
board), after which it transmits **136-174, 216-235 and 410-470 MHz** — GMRS included.
[worldwidedx.com thread 221843]

That is a fact about *one radio*, not about the model, so it is deliberately **not** in
`TxBands`. The declared bands stay the stock ones — they are what the conformance suite checks
and what the project claims a TH-D75A does — and the operator declares the modification for
their own unit with `plugmatic config extended-tx enable --radio thd75a`, which is applied on
top at build time. A stock radio must not inherit somebody else's soldering.

Note what this does *not* change: NOAA remains receive-only under I4 even though 162 MHz is now
inside the transmit range, and the band-plan rules still refuse SSB on an FM-only service.

### 4.2 Modulation

High nibble of offset 9: `0` FM, `1` **DV**, `2` AM, `3` LSB, `4` USB, `5` CW, `6` NFM.
Confirmed against the radio's own `ME` field for every occupied memory.

The low nibble carries at least two more bits (set on the sub-30-MHz memories and on the
narrow-FM ones) that plugmatic does not model and preserves verbatim.

### 4.3 Power is not here — and that has consequences

**The record has no transmit-power field.** All 40 bytes are accounted for above, the radio's
own `ME` and `FO` reports have 23 and 22 fields with no power among them, and `PC <band>`
reports power *per band* — it answered `0` for one band and `3` for the other.

Power on this radio is the PWR key, not part of a codeplug. Four steps, 5 / 2 / 0.5 / 0.05 W
[Kenwood published specification; the radio confirms four indices exist].

**The index runs high to low**, which is the opposite of the obvious guess and would have been
wrong at both ends at once — asking for the lowest power would have transmitted at the highest:

| `PC` index | Step | Watts |
|---|---|---|
| 0 | H | 5 |
| 1 | M | 2 |
| 2 | L | 0.5 |
| 3 | EL | 0.05 |

Anchored at both endpoints on this unit's display: band A showing **H** reported `PC 0,0` and
band B showing **EL** reported `PC 1,3`. The two middle entries are ordering rather than
observation, which the anchor notes say out loud.

The consequence reaches past the codec. `PowerSteps` exists so a *channel* can be given a
power, and the D9 rule that caps the 467 MHz GMRS interstitials at their 0.5 W class works by
choosing a step per channel. On this radio that cap **cannot be programmed**. The validator
therefore skips the D9 power checks when `PowerIsPerChannel` is false; the builder emits a
warning naming the steps to use by hand whenever it generates transmit-enabled GMRS on such a
radio; and the radio carries a `PostWriteNote` saying the same. A green validator must not
imply a guarantee the format cannot provide. See `docs/deviations.md`.

### 4.4 CTCSS is a zero-based index

Offsets 11 and 12 are indices into the plain 50-tone EIA table starting at **67.0 Hz** — no
leading 62.5 (the AnyTone has one, and the missing offset put 71 channels one tone low).

Confirmed at seven points against the radio's own reports: 6↔82.5, 8↔88.5, 12↔100.0,
13↔103.5, 15↔110.9, 18↔123.0, 20↔131.8. Two of those — index 6 on memory 042 and index 20 on
memory 039 — are **also confirmed on the display** and are kept as anchors.

### 4.5 DCS is a zero-based index, and no polarity bit exists

Offset 13 is an index into the standard 104-code table. Index 46 is D263 and index 70 is D445
— memories 130 and 131, whose stored indices the radio reports as `046` and `070`.

**This is the UV-5R trap exactly**, and the reason it is called out here is that small indices
are indistinguishable from values: index 6 could be read as "D006" without anything looking
wrong. Only a large index separates the two readings, which is why both anchors for this table
are above 45. Both were confirmed on the display 2026-08-24.

All eight bits are consumed by the index and offset 10's remaining bits are accounted for as
tone-mode and duplex, so **there is nowhere for an inverted-polarity flag to live**.
`SupportsInvertedDcs` is false: a channel asking for D023I is refused rather than programmed
as D023N.

### 4.6 Tone mode is a bitmask, and tone squelch transmits

Offset 10:

| Bit | Meaning |
|---|---|
| `0x80` | CTCSS transmitted |
| `0x40` | CTCSS tone squelch |
| `0x20` | DCS, both directions |
| `0x10` | cross mode; offset 14's high nibble says which |
| `0x03` | duplex — `0` simplex, `1` `+`, `2` `-` |

> **Tone squelch is not receive-only.** `0x40` means the radio sends the tone *as well as*
> gating its squelch on it. Decoding it as receive-only cost thirteen of this operator's
> repeater channels their uplink tone in the first cross-check — a plug that lists correctly,
> passes every structural test, and opens no repeater at all. It was caught only by comparing
> against the radio's own account of its memories, which is the entire argument for doing that
> comparison.

Both CTCSS bytes are populated on every record whether or not they are in use, so which bytes
to believe is decided by the mode bits and never by their contents. Under tone squelch both
bytes carry the same index on every record here, so no *image* can tell a swapped
transmit/receive pair apart — and a swap round-trips byte-exactly while transmitting the wrong
tone. Cross mode is the one mode where the two differ, and memory 037 `KB0VJJ VHF BH` settled
it on the display 2026-08-24: **offset 11 is transmit** (88.5) and offset 12 is receive
(123.0).

**Cross mode** is also the escape hatch for anything else asymmetric, and offset 14's high
nibble says which of four arrangements applies:

| Index | Meaning |
|---|---|
| 0 | DCS out, nothing required in |
| 1 | CTCSS out, DCS in |
| 2 | DCS out, CTCSS in |
| 3 | CTCSS out, a different CTCSS in |

Index 3 is the anchored one above. The other three come from the same four-entry table and were
confirmed by round-tripping a constructed record through an independent decoder; nobody has read
one off the display, which is recorded as an anchor debt.

Index 0 is not a curiosity. A DCS code *sent but not required on receive* is ordinary on
repeaters, and the plain `0x20` bit cannot express it because it applies both ways — using it
there gates the operator's receive on a code the repeater may never send, producing a channel
that looks correct and sounds dead. The builder generates such channels, so this case is
reached on any real plug.

### 4.7 Fields plugmatic preserves rather than decides

Two per-memory fields are operator preferences with no derivable rule, carried through untouched
from the record being replaced:

- **Tuning step** (offset 8, high nibble). The operator's own image agrees with "smallest step
  that divides the frequency" only 25 times in 76 — which is what a preference looks like. A
  record plugmatic creates from nothing uses that smallest dividing step, so the dial always
  lands back on the channel.
- **The offset field on a simplex memory** (offsets 4-7). Inert when the duplex nibble is zero,
  and the radio keeps whatever was last set there — every GMRS simplex channel in this
  operator's image carries a dormant 5 MHz.

Both were found by diffing a re-encode of a real image against the original, which is the only
check that sees them: 72 bytes differed, all of them the second kind. Zeroing that offset
decoded identically and passed every semantic check while quietly discarding the shift the
operator gets back the moment they switch the memory to duplex. A re-encode is now
**byte-identical**, and a test asserts it.

### 4.8 No channel can be marked receive-only

The record has no transmit-inhibit field. All 40 bytes are accounted for, the radio's own `ME`
report has no field that varies with it, and CHIRP's driver offers no `off` duplex for this
model — its convention for exactly this.

The consequence would have been **I4**. NOAA weather channels are receive-only by rule, and on
a stock TH-D75A that holds by accident — 162 MHz is outside its 144-148 MHz transmit range and
the hardware refuses. On a unit with the extended-transmit modification (§4.1.1) it does not:
that reaches 136-174 MHz, so a generated weather memory would be one the operator could key.

That case is closed by §4.9 rather than by a warning. What remains is narrower: an operator's
own listen-only channel, which this radio cannot honour. `SupportsTransmitInhibit` is false, the
conformance checks that would assert it stand down, and the `PostWriteNote` says so. A green
validator must not imply a guarantee the format cannot provide.

### 4.9 The radio has its own weather channels, so plugmatic writes none

Past the 30 user groups sits a **fixed `Weather` group** at group index 30 — visible in the
group-name table at `0x0149E0`, where the user groups default to `GRP-0`…`GRP-29`. The operator
cannot reassign it, and it never transmits.

plugmatic therefore generates **no NOAA channels and no NOAA zone** for this radio, and skips
NOAA frequencies from an operator's own channel file too, with a note pointing at the built-in
group.

This is the better answer rather than merely the tidier one. §4.8 means a generated weather
memory on a modified unit would be transmittable, and no codeplug field can prevent it. Not
generating the memory removes the hazard instead of describing it — and the operator loses
nothing, because the channels are already in the radio and are the ones that cannot key.

`RadioCapabilities.HasBuiltInWeatherChannels` carries this, so the conformance check that
normally *requires* NOAA channels inverts for such a radio and requires their absence.

## 5. D-Star

Every memory carries three 8-byte callsign fields, whether or not it is a DV channel; on an
FM memory they read `CQCQCQ` / `DIRECT` / `DIRECT`.

### 5.1 Addresses

Eight characters: a callsign left-aligned in the first seven, and a **module letter in the
eighth**.

| Band | Module |
|---|---|
| 2 m | `C` |
| 70 cm | `B` |
| 23 cm | `A` |
| gateway | `G` |

So `W0QEY` on 446.8125 MHz is `W0QEY  B` in RPT1 and `W0QEY  G` in RPT2. The interior padding
is load-bearing — `W0QEYB` is a different string and addresses nothing.

RPT1 keys the repeater; RPT2 routes the call out through its gateway to the network. Without
RPT2 the contact stays local to that one machine, which is why the builder writes both or
neither and the validator rejects one `DIRECT` beside a real callsign.

### 5.2 Where the repeaters come from

RepeaterBook's export carries `D-Star` and `D-Star Service` columns that plugmatic previously
ignored — 14 D-Star machines in the Colorado data, all `DV`. `DD` is 128 kbit data on 23 cm
and is not claimed. A D-Star repeater outside the three banded above gets no module letter and
is skipped with a note rather than given a guessed one.

## 6. What is not modelled

Settings, the VFO and call channels, APRS configuration and station log, the D-Star callsign
lists (`MYCALL`/`URCALL`/`RPTCALL`), the position log, and the special program-scan limit
channels. These are carried in the image and not represented in the IR.

## 7. Encoding

Onto a base image, always — there is no such thing as a TH-D75A image built from nothing.
14.2% of it is never written by anything, most of the rest is settings the codec does not
model, and even a channel record carries fields that belong to the operator (§4.7). The
hardware write path always has the same-run pre-write read to hand (D7).

A re-encode of a real image is **byte-identical**, which is a stronger claim than the shared
conformance check makes of any other radio here and is the check that caught §4.7.

An erased slot is completely uniform and is reproduced exactly: the record is 40 bytes of
`0xFF`, the name is 16 zeros, and the flags are `FF 00 <group> FF` — the group survives an
erase, so clearing a memory leaves it alone. All 924 empty slots of a real image are
byte-identical, which is what makes that safe to assert.
