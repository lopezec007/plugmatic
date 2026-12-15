# Hardware anchors (gate 7)

An anchor is a fact a human read off the radio's display, kept as a test.

```csharp
new("CTCSS", "index 12", "97.4",
    () => ToneCodec.Decode(1, 12, 0).ToString(), "W0QEY Local, this unit, 2026-08-22"),
```

`Actual` is a delegate so the anchor exercises the codec *as it stands today*. Reintroduce
either historical bug and the suite names it:

```
d878uv: CTCSS index 12 should display as 97.4, but the codec now says '100.0'.
uv5r:   DCS 47 should display as D263N, but the codec now says 'D047N'.
```

## Why a round trip is not enough

A round trip proves encode and decode are **inverses**. It says nothing about whether either
matches the radio. Both AnyTone CTCSS and UV-5R DCS were self-consistent and wrong, and both
passed byte-exact round-trip tests for weeks.

## How much evidence a radio actually needs

This is the part worth thinking about rather than applying by rote.

**Table lookups need two anchors, minimum.** If the field is an index into a table, being
right at one index tells you nothing about any other — a whole table can be shifted, and one
anchor near the shift can even coincidentally agree. This is exactly the AnyTone case.

**Computed encodings are pinned much harder by a single anchor.** The DM-32's tone word is
BCD (CTCSS) and packed octal (DCS) — arithmetic, with no per-entry freedom. One correct
reading constrains the whole function. A second is still worth having, but as confirmation
rather than coverage.

The gate requires two per table on any radio with `SupportsWrite`, calibrated for the worse
case. Where a radio is a computed encoding and you have one solid anchor, record the reason
in `KnownAnchorDebts` rather than pretending the risk is the same.

## Choosing what to ask for

Pick values that fail loudly under the errors you are actually worried about.

| Worry | Ask for a value where |
|---|---|
| Table shifted by one | Two readings far apart in the table — an off-by-one is not visible at one point alone |
| Index vs. value confusion | A **large** index. Small ones look like the value they index (raw 23 → D023 either way); raw 47 → D263 does not |
| BCD nibble ordering | Four **distinct, non-zero** digits. `0x0885` (0,8,8,5) survives several mis-readings; `0x1035` does not |
| Packed-field masking | A digit near the top of its field's range |
| Polarity / sign bits | A value that actually uses them — no repeater in range used inverted DCS, so that bit is still untested on every radio here |
| A capability with a default | Ask the radio. The **power step list** is on the display — how many steps does the menu offer, and what are they called? A default four-step table is four claims nobody made |
| Two fields swapped | Ask what the **other** field says. Every codeplug seen here puts the tone in TX with RX zero, so a swapped pair round-trips byte-exactly, passes the whole suite, and transmits no tone. "225.7 under TX, RX off" settles it; "225.7" alone does not |

**Not every anchor is a tone.** Anything the display shows and the codec computes can be
anchored the same way, and the ones worth doing are the facts that no test can reach:

- **Power steps** — how many the radio offers and what it calls them. This is a capability
  with no default (see SKILL.md), so it is entirely a claim until somebody reads the menu.
  A channel asking for a step the radio lacks should show the nearest one it has, which
  checks the clamp at the same time.
- **Which field is transmit** — a pair of offsets rather than a table, but it fails the same
  way and nothing else can see it. Needs a channel with *different* values in the two fields;
  a channel with the same tone in both cannot answer it however carefully you look.
- **Receive-only** — press PTT. Safety-critical on NOAA, which is receive-only
  unconditionally under I4, and one button. (Not the GMRS 467 interstitials — those transmit,
  power-capped to their 0.5 W class. Check the validator before repeating a claim like that
  from a README.)

Then check the channel actually carries what you are asking about. Asking whether a *DMR*
channel shows a CTCSS tone wastes the operator's time and makes you look like you are not
reading your own data. (Done once. The channel was analog and merely shared a callsign with a
DMR repeater, which made the question look wrong even though the data was right.)

Find the candidates from the image rather than guessing: decode it, group analog channels by
raw tone word, and pick channel names whose values are diagnostic.

### Or stop depending on what the operator's repeaters happen to contain

`profiles/new-radio-tests.yaml` is a fixture that puts the variety there on purpose: both ends
of the CTCSS table, the first and last DCS codes, an inverted code, all five power steps, both
offset directions, receive-only, and a name at the width limit — 28 channels in six small zones
with every repeater generator switched off, so nothing has to be hunted for.

Build and write it at gate 8 and every anchor you need is one zone away:

```
plugmatic build --radio <m> --location <zip> --profile profiles/new-radio-tests.yaml
plugmatic write --radio <m> --plug <run-dir>
```

This exists because the DCS inverted-polarity bit went untested across three radios for one
reason: no repeater within about 100 km publishes an inverted code, so no generated codeplug ever
contained one. Waiting for coverage to arrive by chance is how a gap survives three bring-ups.

Its rule for admitting a channel is that the result must be **visible on the radio's screen** —
a field the display never shows cannot be anchored, so a channel testing one spends a memory
slot for nothing. Each channel states its expected reading in its own name, so verifying is
"does the screen agree with the label?" rather than reading a document while holding a radio.

## Say where it is, not just what it is called

A channel name is not an address. The operator has to physically find the thing before they
can read it, and on a radio with hundreds of channels across dozens of zones that is the
expensive part of the whole errand — far more than reading a number off a screen.

Give, for every channel you ask about:

- **The zone**, on any radio that has them, and whereabouts in it. `KD0SSP` is the first of
  15 in `Lakewood`; `W9SL` is second of three in `Aurora`. Naming the neighbours helps more
  than a position index, because you can see them on screen at the same time.
- **The channel number as the radio's own display writes it.** Not your array index.
- **Which fields to look at**, named the way the radio labels them — transmit/encode tone and
  receive/decode tone, not `0x0A` and `0x08`.

Decode the zone table for this; the member lists are already in the IR.

**Prefer an anchor that is cheap to reach.** Where several channels carry an equally
diagnostic value, take the one near the top of a small zone. The AnyTone's original CTCSS
anchor was `W0QEY`, sitting 64th of 87 in `Fort Collins` — a perfectly good reading that cost
far more scrolling than it needed to.

### Off-by-one in the *question* is as expensive as off-by-one in the table

The UV-5R numbers its memories **from zero**, so slot 44 is the channel the display calls 44.
The first bench card asked for "channel 45" and "channel 101" and was wrong on both, because
the codec had two user-facing strings rendering `i + 1` and nobody had checked them against
the radio. The reading survived only because the channel names were given too.

Check the radio's display convention before writing a number in front of a person, and make
the codec's own operator-facing strings use it.

## Rules

- **Never derive an anchor from the table it checks.** A test rejects `Verified` text
  containing "derived", "computed" or "assumed". An anchor that restates the table proves
  exactly nothing, and writing one is an easy mistake to make when you want the gate green.
- **Record who read it and when.** "this unit, 2026-08-23" — anchors are evidence, and
  evidence has provenance.
- **A debt is not an exemption.** Say what is missing and which reading would close it. A
  test fails if a debt outlives its gap, so paid debts cannot be left behind.
- **Anchors are cheap to collect during gate 8.** You are already writing a single-channel
  plug and looking at the screen. Ask then.
