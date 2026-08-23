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

Then check the channel actually carries what you are asking about. Asking whether a *DMR*
channel shows a CTCSS tone wastes the operator's time and makes you look like you are not
reading your own data. (Done once. The channel was analog and merely shared a callsign with a
DMR repeater, which made the question look wrong even though the data was right.)

Find the candidates from the image rather than guessing: decode it, group analog channels by
raw tone word, and pick channel names whose values are diagnostic.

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
