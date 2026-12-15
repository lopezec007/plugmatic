# Known traps

Every one of these happened. Each is written as *how it lied to you*, because that is the
part that generalises — the specific offset never repeats, the shape of the deception does.

Grouped by what was deceiving you.

---

## 1. Your own code agreed with itself

The most expensive category. Tests pass, the round trip is byte-exact, and the radio is
wrong. Only a display reading catches these.

### The table was shifted (AnyTone, CTCSS)
The CTCSS table was taken to be the standard 50-tone set. AnyTone's has **62.5 Hz in front**,
51 entries. Every index was one low, so all 71 toned channels were programmed one tone low.
Encode and decode shared the table, so they agreed perfectly.

> **Generalises to:** any lookup table. A shared table makes encode and decode consistent
> *with each other* no matter how wrong it is. Anchor it (gate 7).

### The field was an index, not a value (UV-5R, DCS)
The tone field was read as octal digits. It is a **one-based index** into the 104-code DCS
table. Raw 47 decoded as D047; the radio shows D263 — the 47th code. Writing D047 would have
programmed D263.

> **Generalises to:** any small integer field. "It looks like the value" and "it is an index
> that happens to look like the value in the low range" are indistinguishable without a
> reading from the high range. Pick an anchor with a large value.

### Many-to-one decode hid a distinct state (AnyTone, power)
Decode mapped raw 2 and 3 both to `High`. The encoder's "this record already says the right
thing" check then judged a Turbo record correct and left it. 25 channels stayed on Turbo.

> **Generalises to:** any decode that collapses states. If decode is not injective, a
> read-modify-write encoder cannot tell a wrong record from a right one. Model the extra
> state even if nothing generates it. Conformance now checks this.

### The spare bit was assumed to be the flag (AnyTone, DCS polarity)
The DCS word is a 9-bit octal code in a u16. `0x8000` was written down as the inverted-polarity
bit for no reason other than being the only spare bit left, and that assumption sat in the
format doc, the codec and the debt list for three radios without ever being tested — because no
repeater within about 100 km publishes an inverted code, so no codeplug ever contained one.

It is bit 9, directly above the code. The effect of the error was total inversion of meaning:
the record that *was* inverted decoded as `D445N`, the record that was *not* decoded as
`D445I`, and asking for an inverted code programmed a normal one on the air. Encode and decode
shared the constant, so the round trip was byte-exact throughout.

> **Generalises to:** a plausible reading written down in the same voice as a verified one.
> Grep your own format docs for facts with no `verified:` marker and no capture behind them —
> those are guesses wearing the same clothes as findings. This one was found only because
> somebody built a channel specifically to attack it.

> **The tell you get for free:** when a display reading contradicts the codec, *re-read the
> image before theorising*. The byte came back `0x8125` unchanged, which proved the radio had
> stored and ignored the bit rather than normalising it — that one check separated "our
> encoding is wrong" from "our write path is wrong" in a single step.

### The default was a set of plausible numbers (all radios, power steps)
`RadioCapabilities.PowerSteps` shipped with a default: four steps at 1/2.5/5/7 W. Every radio
added so far happened to override it, so it never did any harm — and it was one forgetful
bring-up away from doing plenty. A two-step radio that did not declare would have claimed four
steps and invented a wattage for each, `NearestPower` would have handed back a level the radio
does not have, and `PowerNearestWatts` would have chosen between figures nobody had checked.
The 467 MHz GMRS interstitials are rated 0.5 W and are picked *by wattage*; a wrong figure puts
one of them on a 5 W step.

Nothing in the suite could have caught it. Encode and decode would have agreed, the round trip
would have been byte-exact, and the conformance check on power ordering would have passed —
because a made-up table can be perfectly well ordered.

> **Generalises to:** any per-radio capability with a default. A default is a claim, and an
> inherited claim is one nobody made. `PowerSteps` is now `required` and has no default; the
> step list is checkable on the radio's own display, so it is anchored like a lookup table.
> Grep for other `{ get; init; }` capability defaults before trusting one — `Modes` and
> `RxBands` are the same shape, and are defensible only because their defaults are the
> *narrowest* possible answer rather than a plausible-looking one.

### The enum ordinal was also a wire value (DM-32 + AnyTone, power)
Both codecs wrote `(int)ch.Power` straight to the radio. Adding `ExtraLow` at the bottom of
`PowerLevel` — required, because the ordinal is the low-to-high ordering `NearestPower`
depends on — would have silently renumbered every channel's power on two radios.

> **Generalises to:** never cast a domain enum to a wire value. Map explicitly in both
> directions. Conformance checks every declared power step survives a round trip.

---

## 2. The radio remembered something you didn't write

State that outlives a codeplug replacement. The plug is correct; the radio misbehaves.

### Erased flash inherited into new records (AnyTone)
The encoder read-modify-writes a slot. A channel written into a slot that had never held one
kept `0xFF` in every unmodelled field — including whatever drives auto-scan, so selecting a
generated GMRS channel started scanning.

> **Detection:** find a sentinel rule from the radio's own data. Across all 84 records of
> that radio's codeplug, *only* offsets 0x1B and 0x1C ever held `0xFF`, so `0xFF` anywhere
> else means the slot is erased. Reset such a record to the radio's defaults before writing.
> Blanket-zeroing would have destroyed real unmodelled data.

### A per-slot index survived the plug (AnyTone, zone selection)
`0x02500100` holds, per zone, the currently-selected *position within that zone's member
list*. It survives replacement, so a slot that used to hold a 40-channel zone leaves
"position 30" for whatever lands there next → **"No Valid Chan!"** with the menu locked out.

> **Generalises to:** any index into a list whose length you just changed. Repair
> unconditionally, not only when members changed — two zones kept identical members and still
> carried a stale position from two plugs back.

### A bitmap survived the plug (AnyTone, hidden zones)
`0x024C1360` bits marked zones hidden from the selector. Set by a previous codeplug, they hid
whichever new zones inherited those slots.

> **Generalises to:** model the flag in the IR so a restore preserves it and a generated plug
> clears it. Forcing it clear would lose it on restore.

---

## 3. The write did not do what the ACK said

### Writes were staged until END (AnyTone)
Frames ACK immediately but are **staged**; `END` commits. Worse: **any read discards
everything staged**. A probe that wrote and then read back to check found stale bytes *and
destroyed its own write* — which produced a whole session's worth of wrong conclusions.

> **Generalises to:** never verify a write by reading in the same session until you know the
> session semantics. Verify in a fresh session.

### Half of each bank was a mirror (AnyTone)
Bank stride `0x40000`, but only `0x20000` is real storage; the upper half mirrors it. Writing
the mirrored half destroyed live data — twice, 5,224 bytes of the operator's own codeplug.
Recovered byte-exactly only because CPS capture frames could be replayed.

> **Generalises to:** establish which addresses are *writable* before writing any of them.
> `IsWritable` belongs in the layout, and the transfer log should be auditable afterwards.

### Records were re-ordered on the way out (AnyTone, slots)
`AssignSlots` reused already-allocated slots first and filled gaps after, producing
`[0..51, 100..131, 52..99, …]`, while decode enumerates bitmaps in index order. Every item
past the first gap was written to one slot and read from another.

> **Caught by the pre-write gate, not in the field.** Sort the slot selection; the *set* is
> unchanged, only the IR→slot mapping order.

---

## 4. The fixture was weaker than you thought

### A synthetic image cannot find a normalisation
The DM-32's round-trip test used an image *its own encoder* produced. The first round trip of
a **real** image showed two fields changing on every record. Both turned out to be legitimate
(a no-tone sentinel, a hardware-verified digital-member flag) — but the test was structurally
incapable of telling you either way.

> **Generalises to:** always test against a real read. It carries the unmodelled bytes,
> erased slots and odd factory values a hand-built fixture never will.

### Channels were renumbered (UV-5R)
The codec compacted a plug with channels at 40-46 and 50-55 into 0-12. On a radio that
numbers channels by position, that renumbers every one of them.

> `Channel.MemoryIndex`, set at decode and honoured at encode. Conformance checks it.

---

## 5. It wasn't the software

### The volume control (UV-5R)
Three sessions and a 40-combination baud × DTR/RTS sweep were spent on a radio that answered
nothing. The handshake had been correct the entire time. **The UV-5R's programming data
shares the speaker path; at low volume it does not reply at all.** (Credit: CHIRP.)

> Before debugging a silent radio: volume to maximum, cable fully seated, battery charged.
> `plugmatic doctor` says this, and so should you, before the operator loses an evening.

### The adapter
One bring-up stalled on a bad USB-C-to-A adapter. A cable proven on another radio proves the
USB side, not the pinout at the radio end.
