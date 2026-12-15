# Retevis Ailunce HA1G — codeplug format

Normative for `Plugmatic.Radios.Ha1g/Format`. Transport and the section map are in
[ha1g-protocol.md](ha1g-protocol.md); this document covers what is *inside* the sections.

**Sources**

- A full download from the operator's own unit, 2026-08-23 (protocol §8).
- **Offline differentials**: the saved image was loaded into CHIRP, exactly one field was
  changed, the image was saved again, and the bytes were diffed. That is the format recipe's
  differential method with the file standing in for the radio — no hardware involved, so it
  is cheap enough to run twenty times. Every field below marked `diff:` was found this way.
- CHIRP's *decode output* for the same image, as a second opinion. CHIRP's source was not read.

> **What a differential does and does not prove.** It shows what *CHIRP* believes a byte
> means. Where its reading and ours agree that is two independent decoders, which is worth
> a great deal — but it is still not the radio. Every lookup table here is unanchored until
> a human reads it off the display (gate 7); see §7.

---

## 1. Image

The ten sections of protocol §4.3 concatenated in `cmd` order, no header, no metadata:
**50,380 bytes**.

| Offset | Length | `cmd` | Contents |
|---|---|---|---|
| `0x00000` | 14 | `0x02` | `"RCDB"` + version — passthrough |
| `0x0000E` | 68 | `0x03` | model / serial / firmware — passthrough |
| `0x00052` | 10 | `0x04` | version word — passthrough |
| `0x0005C` | 100 | `0x06` | general settings — passthrough |
| `0x000C0` | 2338 | `0x07` | **zones** — §4 |
| `0x009E2` | 43136 | `0x08` | **channels** — §3 |
| `0x0B1E2` | 3618 | `0x0B` | scan lists — passthrough |
| `0x0C004` | 68 | `0x0C` | all zero on this unit — passthrough |
| `0x0C048` | 258 | `0x0D` | emergency / DTMF — passthrough |
| `0x0C14A` | 770 | `0x0F` | four "System" records — passthrough |

**Passthrough means passthrough.** Plugmatic rebuilds only the channel and zone sections and
copies every other byte forward verbatim. The alternative — rebuilding wholesale — would
discard the operator's settings, alarm text and scan lists on every write. [format-recipe:
"unmodelled bytes"]

## 2. Volatile regions

None found. Three consecutive downloads were byte-identical across all 50,380 bytes
(protocol §8 / gate 3), so `Compare` masks nothing.

## 3. Channels — section `0x08`

```
 0x0000  count            u16le   number of allocated channels
 0x0002  index[1027]      u16le   record indices of the allocated channels, 0xFFFF padding
 0x0808  record[1027]     40 B    channel records
```

`0x0002 + 2*1027 = 0x0808`, and `0x0808 + 40*1027 = 43136` — the section length exactly.
(verified: hw — arithmetic closes on the observed section size.)

### 3.1 Allocation is the index table, not the record

The head of the section is a **count plus a list of record indices**. A record is live only
if its index appears in that list.

This matters: on the unit read here, `count` was 35 while records 35-52 still held complete,
plausible-looking data — names `Channel-33` through `Channel-50`, valid frequencies, sane
flags. They are deleted channels the radio never scrubbed. A decoder that walks records and
treats "not blank" as "present" reads 53 channels off a radio that has 35.

> Same shape as the AnyTone's erased-flash trap, arriving from the other direction: there,
> stale bytes leaked *into* a new record; here, stale records look like live ones. The rule
> both times is that the radio's own allocation structure is the authority, never the record's
> contents. (verified: hw — deleting a memory in a differential rewrote `count` and replaced
> that entry with `0xFFFF`, and left the record itself untouched. `diff: delete memory 32`.)

Adding a channel appends its record index to the list and increments `count`.
(`diff: new memory in empty slot 40`.)

### 3.2 Record indices and channel numbers

Records `0`, `1` and `2` are **VFO A, B and C** — named `VFO-A`/`VFO-B`/`VFO-C` on this unit
— not memories. Memory *n* is record *n + 2*.

The radio numbers its memories **from 1** on the display: memory 1 is `GMRS-01`, which is
record 3. (verified: CHIRP reports `memory_bounds = (1, 256)` for this driver and maps
`GMRS-01` to memory 1; the record at index 3 is `GMRS-01`.)

> Get this wrong in a *question* and the operator reads the wrong channel. The UV-5R bench
> card asked for "channel 45" when the radio calls it 44 and was wrong twice on one card.
> Any operator-facing string must say the number the radio's own display shows, and any zone
> or channel we ask about must be given by address, not just name. [anchors.md]

`Channel.MemoryIndex` carries the record index so a restore keeps the operator's numbering.

### 3.3 Record

40 bytes. All multi-byte fields **little-endian except the tone words**, which are
big-endian — see §3.5.

| Offset | Size | Field | Evidence |
|---|---|---|---|
| `0x00` | 14 | Name, space- or NUL-padded | `diff: name` rewrote 12 bytes at `0x00` |
| `0x0E` | 1 | Always `0x00` on this unit | observation |
| `0x0F` | 1 | Flags — §3.4 | `diff: power`, `diff: mode` |
| `0x10` | 4 | RX frequency, **Hz**, u32le | `diff: freq`; `GMRS-01` = `C424921B` = 462,562,500 |
| `0x14` | 4 | TX frequency, **Hz**, u32le | `diff: duplex/offset` moved these bytes |
| `0x18` | 2 | **RX** tone word — §3.5 | `diff: tmode=Tone` *cleared* this and set `0x1B` |
| `0x1A` | 1 | **Squelch level**, 0 = always open, 1-9 | `diff: rxsqlmode` — 0/1/9 wrote `00`/`01`/`09` |
| `0x1B` | 2 | **TX** tone word — §3.5 | as above |
| `0x1D` | 1 | bits 0-5 **time-out timer** in units of 5 s; bits 6-7 **TX permission** — §3.6 | `diff: tottime`, `diff: totpermissions` |
| `0x1E` | 1 | bit 7 VOX, bit 6 compander, bit 5 scramble, bits 3-4 talkaround/reversal | `diff:` one per bit — unmodelled, preserved |
| `0x1F` | 1 | Zero on every record seen | unmodelled, preserved |
| `0x20` | 1 | bit 7 auto-scan | `diff: autoscan` — unmodelled, preserved |
| `0x21` | 1 | Alarm-system index; `0xFF` = none | `diff: alarmlist=OFF` wrote `FF` |
| `0x22` | 1 | DTMF-system index; `0x0F` = none | `diff: dtmfsignalinglist=OFF` wrote `0F` |
| `0x23` | 5 | Zero on every record seen | unmodelled, preserved |

Frequencies are **plain Hz in a u32**, not BCD. `GMRS-01`'s `C4 24 92 1B` is `0x1B9224C4` =
462,562,500 Hz = 462.5625 MHz, which is GMRS channel 1 exactly. (verified: hw — all 32
allocated memories decode to their correct GMRS/repeater frequencies.)

**Receive-only lives in `0x1D`, not in the frequency field.** There is no all-`0xFF`
transmit sentinel here as there is on the UV-5R; see §3.6.

### 3.4 Flags byte `0x0F`

| Bit | Meaning | Evidence |
|---|---|---|
| 0 (`0x01`) | Set on every record seen, including VFOs | observation — meaning unknown |
| 1 (`0x02`) | **Wide (25 kHz FM)**; clear = narrow (12.5 kHz) | `diff: mode=NFM` cleared exactly this bit |
| 3 (`0x08`) | **High power**; clear = low | `diff: power=Low` cleared exactly this bit |
| 6,7 (`0xC0`) | Set on `GMRS-09`..`GMRS-14` only | unknown, preserved |

Observed values: `0x0B` (wide/high) on the 462 MHz channels and repeater pairs, `0x01`
(narrow/low) and `0xC1` on the 467 MHz interstitials, `0x03` (wide/low) on VFO B and C.
Consistent with the FCC Part 95E classes for those channels, which is a reassuring
cross-check but not evidence about the bits.

> **`AM` and `NFM` encode identically here.** Setting mode to `AM` in a differential produced
> exactly the same byte as `NFM` — both just clear bit 1. Either AM lives somewhere else in
> the record or CHIRP's driver does not really write it. Plugmatic declares FM only and does
> not generate AM channels, so nothing depends on the answer today; recorded because a
> decode that collapses two states is the shape of the AnyTone power bug. [known-traps §1]

### 3.5 Tone words — the trap

Two bytes, **big-endian**, at `0x18` (RX) and `0x1B` (TX). The top two bits are a type field
and the remainder is the value:

| Top bits | Type | Value field |
|---|---|---|
| `00` | no tone (word is `0x0000`) | — |
| `01` (`0x4000`) | CTCSS | low 14 bits = **tenths of a hertz** |
| `10` (`0x8000`) | DCS, normal | low 9 bits = the octal code |
| `11` (`0xC000`) | DCS, **inverted** | low 9 bits = the octal code |

Worked against every value seen:

| Word | Decodes as | Where it came from |
|---|---|---|
| `0x43E8` | 100.0 Hz | `diff: rtone=100.0` — `0x3E8` = 1000 |
| `0x429E` | 67.0 Hz | `diff: rtone=67.0` — bottom of the table |
| `0x49ED` | 254.1 Hz | `diff: rtone=254.1` — top of the table |
| `0x8013` | D023N | `diff: dtcs=23` — `0x013` = 0o023 |
| `0x81EC` | D754N | `diff: dtcs=754` — `0x1EC` = 0o754, top of the table |
| `0x80B3` | D263N | **factory data** — channel `RU-HIGH` |
| `0x8125` | D445N | **factory data** — channel `RU-LOW` |
| `0xC0B3` | D263**I** | `diff: dtcs_polarity` |

The DCS field is a straight base-8 number, so `SelectiveCall.Value` — which already holds the
octal code as an integer — maps to the low 9 bits with no conversion. The CTCSS field is
tenths of a hertz, which is exactly `SelectiveCall.Value` for CTCSS. Both directions are
**arithmetic, not a table lookup**, which is the stronger case: there is no per-entry freedom
for a shifted table to hide in. [anchors.md, "how much evidence a radio actually needs"]

#### Polarity is bit 14, and that is not where the DM-32 keeps it

On the DM-32UV the DCS polarity flag is bit 9, directly above the 9-bit code, and `0x8000` is
the "this is DCS" marker. Here `0x8000` is *also* the DCS marker but polarity is **bit 14**,
sharing the two-bit type field with CTCSS.

This is worth stating loudly because the DM-32's polarity bit was written down as `0x8000` on
a guess, sat unchallenged in three radios' worth of documentation, and inverted the meaning of
every DCS channel until somebody built a channel specifically to attack it. The value here is
**not** inherited from that: it comes from a differential that changed polarity and nothing
else, and moved exactly one byte. It is still unanchored against the radio's display — see §7.

#### Which field is transmit

`0x1B` is the **transmit** tone and `0x18` is the **receive** tone. The evidence is the
`tmode=Tone` differential: CHIRP's `Tone` means "send a tone, do not squelch on one", and it
set `0x1B` while *clearing* `0x18`.

That test matters more than it looks. Every channel in this operator's codeplug carries the
same value in both fields, so a swapped pair would round-trip byte-exactly, pass every
conformance check, and transmit the wrong thing — the failure the anchors document calls out
by name. The gate 7 question must ask what **both** fields show, not just one.

### 3.6 TX permission — where receive-only lives

The top two bits of `0x1D` are a four-state permission field. The rest of the byte is the
time-out timer in units of five seconds (`0x24` = 36 = 180 s, the factory value).

| Bits 6-7 | Meaning | Plugmatic |
|---|---|---|
| `0` | Transmit always allowed | `TxPermit.Allowed`, `AdmitCriterion.Always` |
| `1` | Transmit only on a CTCSS/DCS match | `AdmitCriterion.ToneOrColorCode` |
| `2` | Transmit only when the channel is free | `AdmitCriterion.ChannelFree` |
| `3` | **Receive only** | `TxPermit.Inhibited` |

(verified: differential — each of the four values moved exactly one byte, `0x1D`, leaving the
timer bits untouched: `0x24` → `0x24`/`0x64`/`0xA4`/`0xE4`.)

This is load-bearing. **NOAA weather channels must be receive-only** (I4), unconditionally;
without this field plugmatic could not represent them and could not carry this radio at all.

The GMRS 467 interstitials are a different case and are **not** receive-only: they transmit at
whichever step is closest to their 0.5 W rating (D9, revised 2026-08-22), which on this radio
is Low. That is what §5.2's wattages are for.

Decode is deliberately many-to-one here and that is safe: state 3 decodes to
`TxPermit.Inhibited` with the admit criterion reset to `Always`, because "what would this
channel's admit rule be if it could transmit" is not a question the record answers. Encode
sends `Inhibited` back to 3 regardless of admit, so the round trip is stable and idempotent.

### 3.7 Defaults for a record that was never used

A slot that has never held a channel is all zeros, and zero is *not* a good default for every
field: `0x1D` would mean a five-second time-out timer, and `0x21`/`0x22` would attach the
channel to alarm system 0 and DTMF system 0 rather than to none.

Fresh records are therefore initialised from the radio's own factory values rather than
blanket-zeroed — the lesson the AnyTone's erased-flash trap taught, applied before it could
bite: timer `0x24` (180 s), alarm `0xFF` (none), DTMF `0x0F` (none), everything else zero.
[known-traps §2]

Channels that came from a read carry their own `RawRecord`, so their unmodelled bytes travel
with the channel even if it lands in a different slot. That is deliberate: inheriting the
bytes of whatever *used* to occupy the target slot is precisely the AnyTone bug.

## 4. Zones — section `0x07`

```
 0x0000  count        u16le   number of zones
 0x0002  index[16]    u16le   zone record indices, 0xFFFF padding
 0x0022  zone[16]     144 B   zone records
```

`0x22 + 144*16 = 2338` — the section length exactly. (verified: hw.)

Zone record:

| Offset | Size | Field |
|---|---|---|
| `0x00` | 14 | Name, space-padded |
| `0x0E` | 2 | Member count, u16le |
| `0x10` | 128 | Member **record indices**, u16le, `0xFFFF` padding — up to **64** |

Members are channel *record* indices, the same numbering as §3.2, so a zone member is
`MemoryIndex`, not the display channel number. (verified: hw — zone `RU` lists `0x21`,`0x22`
= records 33,34 = `RU-HIGH`,`RU-LOW`; deleting `RU-LOW` in a differential dropped `0x22` and
decremented the count.)

The four zones on this unit are `5W 20kHz`, `0.5W 12.5kHz`, `5W 20kHz Rptr` and `RU`.

### 4.1 A zone's count can over-run its own member list

`5W 20kHz` declares **18** members and has **15**. Entries 16-18 are `12589`, `25966` and
`28506` — not record indices at all; the bytes spell `-1neZo`, leftover text from some earlier
codeplug sitting in the member array.

Plugmatic repairs this: decode keeps only members that name an allocated record, and encode
writes the repaired count and clears the slots past it. That is a deliberate normalisation and
`Ha1gCodecTests` asserts it byte for byte.

It is also not optional. Writing the count back as 18 leaves the zone selector resolving three
members that are not channels — the same shape as the AnyTone's stale zone position, which
locked its menu out with "No Valid Chan!". (verified: hw — present in this unit's factory
codeplug.)

## 5. Capabilities, and where they are uncertain

| Capability | Value | Basis |
|---|---|---|
| Channels | **250** | conservative — see below |
| Zones | 16 | §4, arithmetic closes |
| Channels per zone | 64 | §4 |
| Name length | **13** | §5.3 |
| Power steps | **Low 0.5 W, High 5 W** | §5.2 |
| Digital | none | analog-only radio |
| Modes | FM only | §3.4 — AM is unresolved |
| Scan lists | 0 (not generated) | section `0x0B` is passthrough for now |

**Channel count is genuinely disputed and is not averaged.** Retevis' own product page says
256 (30 GMRS + 226 user), CHIRP's driver exposes `(1, 256)`, and Miklor's review says 250
(1-30 fixed, 31-250 programmable). The record array physically holds 1024 slots, so the limit
is firmware, not format, and nothing in the image settles it. Plugmatic declares **250**,
the lowest claim, because being low wastes slots and being high generates channels the radio
may drop. Resolving it is a gate 8 question. [see §7]

### 5.3 Name length is 13, and the radio's own data settled it

The name field is **14 bytes** in both the channel record (§3.3) and the zone record (§4).
CHIRP's driver reports 12, and a 12-character channel name was confirmed on the display.

12 is nonetheless **wrong**, and the radio proved it: its own factory zone table contains
`5W 20kHz Rptr`, which is **13** characters. Declaring 12 made the validator reject the
operator's own codeplug — plugmatic could read the radio but not write back what it had just
read, which is a contradiction that can only mean the capability is wrong.

13 is therefore the declared limit: the widest name this radio is actually known to carry.
Whether the 14th byte is usable is untested, and whether the display shows all 13 is untested —
both would be inferences, and a capability that has just been caught being an inference does
not get replaced with another one.

> **The general lesson, which is cheap and was not being applied:** a codec that cannot
> re-encode the radio's own codeplug has a bug, and capability limits are as capable of being
> that bug as the byte layout is. The conformance suite round-trips a real image through
> `Encode`/`Decode`, but it never runs the *validator* over what it decoded — so a too-narrow
> limit sails through until somebody tries to write. Doing that at gate 4 would have caught
> this the moment the first image was read.

### 5.1 The amateur TX unlock, and what a write does to it

This radio ships transmitting on GMRS only. Amateur transmit is enabled by a **boot key
sequence**: hold **PTT and 8** with the radio off, then power it on. (source: operator, who
performed it; the same sequence is described by third-party guides for this model.)

**The unlock does not live in the codeplug, and plugmatic must never try to set it.**

What is known:

| Fact | Evidence |
|---|---|
| Settings byte **`0x59`** reads `01` on a radio confirmed unlocked and `00` on every locked read | 26 images across one session: `00` in the 19 taken while transmit on 2 m did not work, `01` in the 7 taken after the unlock sequence was applied |
| The band limits at identity `+0x32`/`+0x36` read **136-480 MHz regardless** | unchanged across locked and unlocked reads — they describe the hardware, not the lock |
| Writing a codeplug does **not** clear the unlock | a plug was written to the unlocked radio, `0x59` still read `01` afterwards, and the operator then transmitted on 2 m from a generated channel |
| Restoring an **old image** applies that image's lock state | restoring `factory-golden`, captured while the radio was locked, left the radio locked |

`0x59` is the **candidate**, not a finding: one lock-to-unlock transition has been observed, and
one transition cannot distinguish "this is the flag" from "this is something the unlock
sequence also happens to set".

Its neighbour `0x58` was the original candidate and has been **ruled out**, which is worth
recording because it is the more instructive half. It read `02` immediately after the unlock
and `00` an hour later, with the radio transmitting on 2 m throughout — so it tracks something
transient and was only ever a passenger. Two bytes changed together at the unlock; assuming
both meant the unlock would have been exactly the kind of plausible reading this project keeps
having to retract. It survived one extra observation and the other did not.

#### Why nothing needs implementing, and why nothing should be

Plugmatic already does the right thing by construction. Section `0x06` is **passthrough**: the
write flow takes a fresh pre-write backup (D7, no flag to skip it), `Encode` copies that image
and rewrites only the channel and zone sections, and the write sends `0x06` back byte for byte.
Whatever encodes the lock state in that section therefore survives a write **because the radio
was in that state when the backup was taken**.

That is the whole of the correct behaviour, and it is worth being explicit about the half that
must not be built: plugmatic **preserves** the lock state and must never **assert** it. Writing
`02 01` into a radio that was not unlocked would be forging an unlock its operator never
performed — on a byte whose meaning rests on a single observation, on a radio that is not FCC
certified for the bands in question. Preserving what the operator did is support; manufacturing
it is not.

#### The one case that catches people

`plugmatic write --image <old>.bin` and `dev writeback <old-run>` write that image's settings
section, including its lock state. Restoring a backup taken while the radio was locked will
**lock the radio**, and the symptom is confusing: the channels are all correct and amateur
transmit silently stops working. That is exactly what happened here, and it cost a long
diagnostic detour.

Re-apply the unlock with PTT + 8 at power-on. A normal `plugmatic write --plug` is unaffected,
because it always builds on a backup taken seconds earlier.

### 5.1.1 Band limits

The identity section (`cmd 0x03`) holds the radio's frequency range as two `u32` little-endian
values in Hz: `+0x32` = 136,000,000 and `+0x36` = 480,000,000 on this unit. They are the only
two frequency-shaped values anywhere in the image outside the channel records, out of all
50,380 bytes. (verified: hw.)

They read the same locked or unlocked, so they describe what the hardware can tune rather than
what it may transmit on — which also means an earlier claim here, that a stock and an unlocked
radio are "indistinguishable over the wire", is unproven in both directions and has been
withdrawn. `cmd 0x03` is one of the five sections plugmatic never writes.

### 5.2 Power steps: two, and where the watts come from

| Step | Nominal | Encoding |
|---|---|---|
| Low | 0.5 W | §3.4 flags bit 3 **clear** |
| High | 5 W | §3.4 flags bit 3 **set** |

Three independent things agree, which is the bar this needs:

1. **The format allows only two.** Power is a single bit (§3.4). A third step would need a
   second bit and there is no candidate — a differential that changed power moved bit 3 alone.
2. **The radio's display says two.** The operator confirmed the radio offers Low and High
   only, and that a channel asking for ExtraLow shows as **Low**. That is the step list read
   off the radio, and it is recorded as a `HardwareAnchor`.
3. **The vendor's published figures are 5 W high / 0.5 W low**, and a bench review measured
   4.9 W on the GMRS channels and 0.5 W on the FRS ones.

The wattages are approximate manufacturer figures and are never a claim about what this radio
radiates. They matter because `PowerNearestWatts` picks a step *by* them: the GMRS 467 MHz
interstitials are rated 0.5 W, and this radio's Low is 0.5 W, so they land correctly. A radio
whose lowest step were 1 W would put them on that instead — which is the right answer there,
and only because the figure is right.

> Miklor's review describes the radio as having "Low, Normal, High". Not averaged and not
> quietly dropped: it disagrees with the single-bit encoding, with the vendor specification and
> with the operator's own reading of the menu, so it loses. Recorded here so the next person
> does not have to re-litigate it.

## 6. What is still unknown

- **Write framing.** Protocol §6 — the capture is a download only, so the write opcode is
  unknown and `SupportsWrite` is false.
- **AM.** §3.4 — `AM` and `NFM` produce identical bytes, so plugmatic declares FM only.
- **Flags bits 0, 6 and 7.** §3.4 — preserved, never set by plugmatic.

## 7. Anchors

**Nine, all read off this radio by its operator on 2026-08-23**, and `SupportsWrite` is true.
The last one to arrive was the safety-critical one, and it is why the flag was held back for
two rounds after the write protocol already worked.

| Table | Reading | Where |
|---|---|---|
| DCS code | **263** | channel 31 `RU-HIGH`, zone `RU` |
| DCS code | **445** | channel 32 `RU-LOW`, zone `RU` |
| CTCSS | **67.0**, transmit field, receive off | channel 1 `CTC 67.0 T` |
| CTCSS | **254.1**, transmit field, receive off | channel 2 `CTC 254.1 T` |
| Tone fields | receive **123.0**, transmit **100.0** | channel 4 `Csplit` |
| DCS polarity | **754 inverted** | channel 8 `DCS 754I T` |
| TX permission | **refuses to transmit** | channel 3 `GMRS RXONLY`, keyed |
| TX permission | **transmits** | channel 4 `GMRS 1`, keyed |
| Power steps | two only; a request for ExtraLow shows **Low** | channel 11 `PWR ExtraLow` |

Name width was confirmed at the same time — channel 11's 12-character name displays in full —
but is a capability rather than a lookup, so it lives in §5 and not in the anchor list.

Five came from `profiles/new-radio-tests.yaml` and two from a purpose-built diagnostic plug.
None was obtainable from the codeplug the radio arrived with: it had no CTCSS tone, no inverted
DCS code, no channel whose two tone fields differed, and no receive-only channel. That is the
entire argument for the fixture, demonstrated on its first radio.

Three are worth calling out.

**Channel 4 `Csplit`** was the first channel that ever existed on this radio with two
*different* tones — the only shape that can catch a swapped transmit/receive pair, which
round-trips byte-exactly and passes every test while transmitting the wrong thing.

**Channel 8** closed the DCS polarity bit that went unverified across three radios here,
because no repeater within about 100 km publishes an inverted code.

**The TX-permission pair was deliberately tested on GMRS**, not on the amateur bands. This
radio's amateur transmit depends on a boot-time unlock (§5.1), so a ham channel that refuses to
key proves nothing at all — it might be the permission field or it might be the unlock. Two
GMRS channels, one blocked and one allowed, have no such ambiguity. Getting this wrong would
have meant NOAA weather channels transmitting.

The DCS *code* anchors deliberately assert three octal digits rather than `D263N`: the polarity
reading came from channel 8, and back-porting it onto channels nobody reported a polarity
indicator for would be inventing half a reading.

### Open

| What | Missing | Stakes |
|---|---|---|
| Channel count | 250 vs 256 (§5) | Low — the conservative figure only wastes six slots |

## 8. Hardware verification log

| Date | Fact | Result |
|---|---|---|
| 2026-08-23 | Section sizes and record arithmetic | **verified** — both channel and zone sections close exactly on their observed lengths |
| 2026-08-23 | Frequency = u32le Hz | **verified** — all 32 allocated memories decode to correct GMRS/repeater frequencies |
| 2026-08-23 | Allocation is the index table | **verified** — 35 allocated, 53 non-blank records |
| 2026-08-23 | Tone word layout | **differential** — CTCSS at both table ends, DCS at both table ends, polarity, TX/RX discrimination |
| 2026-08-23 | Flags bit 1 = wide, bit 3 = high power | **differential** |
| 2026-08-23 | Decode of a real image | **verified** — 32 channels and 4 zones, matching what CHIRP reads from the same bytes |
| 2026-08-23 | Zone member counts can over-run their lists | **verified** — §4.1, in this unit's own codeplug |
| 2026-08-23 | DCS codes, against the display | **verified** — channels 31 and 32 read as 263 and 445 by the operator |
| 2026-08-23 | CTCSS at both table ends, DCS polarity, transmit/receive field discrimination, power step list, name width | **verified** — read off the display from the bring-up fixture (§7) |
| 2026-08-23 | Receive-only is **stored** by the radio | **verified** — `0xE4` on three channels, `0x24` elsewhere, unchanged across a write and read |
| 2026-08-23 | Receive-only is **honoured** by the radio | **verified** — `GMRS RXONLY` refused to key while `GMRS 1` transmitted, on the same band |
| 2026-08-23 | Band limits at identity `+0x32`/`+0x36`, 136-480 MHz | **verified** — the only frequency-shaped values in the image outside the channel records, and unchanged across three writes |
| 2026-08-23 | Amateur TX is a boot-key unlock (PTT + 8 at power-on), not a codeplug field | **verified** — operator re-applied it and 2 m transmit returned |
| 2026-08-23 | A `--plug` write preserves the unlock | **verified** — unlocked radio, plug written, settings `0x58`/`0x59` still `02 01` |
| — | That `0x58`/`0x59` *is* the unlock flag | **candidate only** — one observation, confounded by VFO and TX activity in the same read |
| 2026-08-23 | TX permission field, including receive-only | **differential** — all four states, one byte each |
| — | Write framing | **UNKNOWN** — protocol §6 |
