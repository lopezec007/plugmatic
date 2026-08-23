---
name: add-radio
description: Add support for a new radio model to plugmatic — protocol bring-up from captures, codec reverse-engineering, capabilities, and the hardware ladder. Use when adding, bringing up, or debugging support for a radio plugmatic cannot yet program, or when a codec produces channels the radio displays wrongly.
---

# Adding a radio

Three radios are supported: `dm32uv`, `d878uv`, `uv5r`. Each took days, and each shipped at
least one bug that a later radio then repeated. This exists so the fourth one does not.

Read `references/known-traps.md` before writing any codec code. It is the reason this skill
exists; the phase list below is the easy part.

## The failure mode this is built around

**An encoder and a decoder agreeing with each other proves nothing.** Twice now both
directions have been wrong together, and a byte-exact round trip passed the whole time:

- The AnyTone's CTCSS table was missing its leading 62.5 Hz entry. 71 channels went out one
  tone low.
- The UV-5R stores DCS as a one-based index into the standard table, not as octal digits. A
  channel written as D047 was programmed as D263.

Only a person reading the radio's screen can break that tie. That is what **gate 7** is, and
it is not optional. See `references/anchors.md`, including how much evidence a given radio
actually needs — it depends on whether the encoding is a table lookup or a computation.

## Non-negotiables

- **Facts, never code.** CHIRP and qdmr are GPL-3.0. Protocol and format *facts* may be
  taken from them or from captures and written into `docs/formats/<model>-*.md` in your own
  words; no code is copied, translated or ported. This project is 0BSD. [spec §3.2, D5]
- **Never commit captures.** They contain the operator's callsign, DMR ID and full codeplug.
  Keep them outside the repo; `.gitignore` blocks `*.pcapng*`.
- **No bootloader or firmware commands, ever.** [D14]
- **Probing is read-class only.** Write-class frames are sent only as byte-exact replays of
  captured traffic or as a numbered ladder step. [spec §3.3]
- **Each gate is evidence, not vibes.** Do not advance because something "should" work.

## Transmit power is per-radio, and so are the watts

Two facts have to be established for every radio and neither has a default:

1. **Which steps the radio actually has.** Two, three, four — they differ. The HA1G has Low
   and High. The DM-32UV has Low, Medium and High. The AnyTone adds Turbo. Asking for a step
   a radio lacks is fine and is clamped, but *claiming* one it lacks is a lie the suite cannot
   detect.
2. **The nominal wattage of each step.** These are approximate manufacturer figures and are
   never a claim about what the radio radiates. They exist because `PowerNearestWatts` picks a
   step by them: the GMRS 467 interstitials are rated 0.5 W, and getting the figures wrong is
   how one of those ends up on a 5 W step.

`RadioCapabilities.PowerSteps` is `required` for this reason. It used to carry a default
four-step 1/2.5/5/7 W table, which any new radio would have inherited in silence — a plausible
set of numbers written in the same voice as a measured one. Never restore it.

Where the facts come from, in order of preference: the radio's own display (the step list is
right there in the channel or menu, and it is a `HardwareAnchor` like any other lookup); the
vendor's published specification; a review that measured it. Record the source in the format
doc. Where the codec's power field is a single bit, that is two steps and no amount of vendor
marketing makes it three — the format constrains the answer and should be cross-checked
against it.

## Gates

Each gate produces evidence and unlocks the next. `<m>` is the model name.

| # | Gate | Evidence |
|---|---|---|
| 0 | Intake | Model string, USB VID:PID, baud, DTR/RTS, and *where the protocol facts come from*. No code. |
| 1 | Registered, build-only | Project scaffolded, capabilities declared — **including the transmit power steps and each one's nominal wattage** (§ below; there is no default and there must not be one), `SupportsWrite => false`. `dotnet test --filter Conformance` green; `plugmatic build --radio <m> --location 80525` produces a validated plug with no radio attached. |
| 2 | Identify | `plugmatic dev identify --radio <m>` returns and archives a model string. [ladder 1] |
| 3 | Read ×3 | `plugmatic dev dump --radio <m>` three times, byte-identical. First run tagged `factory-golden`. Volatile regions recorded in the format doc. [ladder 2] |
| 4 | Decode | `plugmatic dev decode <image.bin> --radio <m>` gives a sane IR. Cross-check against the vendor CPS's own file for the same radio state. [ladder 3] |
| 5 | Encode | Conformance passes with a real image present: modelled fields preserved, encoding idempotent, memory positions kept. |
| 6 | No-op write | `plugmatic dev writeback <read-run-dir>` — write back the exact image just read. Radio behaves identically. Validates framing, checksums and teardown at zero semantic risk. [ladder 4] |
| 7 | **Anchors** | **Ask the operator to read values off the radio's display** — tones, and the **power step list**. Record as `HardwareAnchor`. This is where the historical bugs would have been caught. |
| 8 | Single channel | Encode one channel, write, confirm on the radio's screen, read back. [ladder 5] Then write `profiles/new-radio-tests.yaml`, which carries every characteristic worth anchoring on purpose rather than hoping the local repeaters supply it. Use `plugmatic dev writeplug`, which is not gated on `SupportsWrite`. |
| 9 | Full plug | `SupportsWrite => true`. Full generated plug written and read back. [ladder 6] |
| 10 | Documented | `docs/formats/<m>-protocol.md`, `<m>-format.md`, and a `docs/deviations.md` entry per surprise. |

Between gates 6 and 8 the radio can be written via `dev` commands, which are not gated on
`SupportsWrite` — only `plugmatic write` is. So `SupportsWrite` flips at gate 9, and any
anchor still missing at that point is recorded as a debt in `KnownAnchorDebts` rather than
silently skipped.

## Where to stop and ask the operator

You cannot do these. Ask, then wait.

- **Gate 7, always.** Ask for two readings per lookup table, on channels whose values are
  diagnostic — `references/anchors.md` explains how to choose them. Give the operator the
  channel's **address, not just its name**: the zone and whereabouts in it, and the channel
  number the way the radio's own display numbers it. Finding the channel is the expensive
  half of the errand. Ask for **both tone fields**, transmit and receive — a swapped pair is
  invisible to every test in the suite. And *check the channel is analog before asking about
  its CTCSS tone*.
- **Before the first write to a slot that holds real data.** Say what will change.
- **When a read returns nothing.** On a UV-5R this is almost always the volume control, not
  the protocol. Three sessions were lost to that once.
- **When two sources disagree.** Do not average them or pick the prettier one.

## What the harness already checks for you

`docs/radio-conformance.md`. Registering a radio in `RadioSetup.RegisterAll()` subscribes it
to every check, each of which exists because of a specific past bug — power-step ordering and
round-tripping, receive-only survival, memory-position preservation, idempotence, semantic
preservation of a real image, name widths, and per-radio validation of a generated plug.

Do not restate those checks in new per-radio tests. Add a per-radio test only for something
true of *that* radio alone — its byte-level normalisations, its protocol quirks.

## References

| File | Read it when |
|---|---|
| `references/known-traps.md` | Before writing any codec code. Every one of these cost real time. |
| `references/protocol-recipe.md` | Gates 2-3: captures to handshake to framing. |
| `references/format-recipe.md` | Gates 4-5: finding a field in an image. |
| `references/anchors.md` | Gate 7, and any time a codec's tables need trusting. |
