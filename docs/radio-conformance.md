# Radio conformance suite

Every registered radio runs the same set of checks. A new radio inherits them the moment it
is added to `RadioSetup.RegisterAll()` — that is the whole point. Each check below was
written because something went wrong on one radio, and none of them should have to be found
a second time.

```
dotnet test --filter "Conformance"
```

## The one that matters most: hardware anchors

Twice, an encoder and a decoder have agreed with each other and both been wrong.

- The AnyTone's CTCSS table was missing its leading 62.5 Hz entry. 71 channels were
  programmed one tone low.
- The UV-5R stores DCS as a **one-based index** into the standard table, not as octal
  digits. A channel written as D047 came out as D263.

Both survived a byte-exact round trip, because a round trip only proves the two directions
are inverses — never that either one matches the radio. Both were caught by a person reading
the radio's screen.

A **hardware anchor** is that observation, kept:

```csharp
new("CTCSS", "index 12", "97.4",
    () => ToneCodec.Decode(1, 12, 0).ToString(), "W0QEY Local, this unit, 2026-08-22"),
```

`Actual` is a delegate, so the anchor drives the codec as it stands today rather than as it
stood when the note was written. Reintroduce either historical bug and the suite says so:

```
d878uv: CTCSS index 12 should display as 97.4, but the codec now says '100.0'.
uv5r:   DCS 47 should display as D263N, but the codec now says 'D047N'.
```

**Two anchors per lookup table**, because one cannot tell an off-by-one apart from a wrong
table — which is exactly how the AnyTone shipped 71 wrong channels. A radio with
`SupportsWrite` and fewer than two must record the gap in `KnownAnchorDebts` with what is
missing and why. Debts are not exemptions: a separate test deletes nothing for you, but it
fails if a debt is still listed after the anchors arrive.

An anchor may **never** be derived from the table it checks. A test enforces that by
rejecting `Verified` text saying "derived", "computed" or "assumed".

## What else is checked, and what each prevents

| Check | The bug it exists to prevent |
|---|---|
| Power steps ordered low→high in both level and watts | `PowerLevel`'s ordinal *is* the ordering `NearestPower` uses; a table out of order makes it and `PowerNearestWatts` silently wrong |
| Every power step survives a round trip | Decode mapped raw 2 and 3 both to `High`, so the encoder could not tell a Turbo record from a correct one and left 25 channels on Turbo |
| Power selection never returns a step the radio lacks | — |
| A receive-only channel comes back receive-only | I4 and D9 only mean something if the codec can express "does not transmit" |
| Re-encoding a real image preserves every modelled field | Stated semantically, not byte-wise — see below |
| Encoding is idempotent | A codec that churns rewrites the radio on every no-op write |
| Memory positions preserved | The UV-5R numbers channels by position; the first codec compacted 40-46 and 50-55 into 0-12 |
| A generated plug encodes and decodes back to itself | The other direction: can this radio carry what the builder produces |
| Generated plug validates; nothing breaks a frequency rule | I4, D9 and the band-plan modulation rules, against *this* radio's bands and power steps |
| Every generated name and zone fits the display | 7-character radios exist |
| The standard channels are present | "GMRS and NOAA are in there" must not depend on the radio |
| Capabilities internally consistent | Receives wherever it transmits; digital radios have contacts; zoned radios have a per-zone limit |

## Why "preserves every modelled field" and not byte-identity

A codec is allowed to **normalise** what it finds:

- The DM-32UV rewrites a tone-less channel's `0x0000` to the radio's own `0xFFFF` "no tone"
  sentinel, and sets the per-member digital flag its scan lists need — without which the
  radio will not scan DMR members at all.
- The AnyTone repairs an out-of-range zone selection, which otherwise stops the radio
  resolving a channel and locks up the menu.

Both are deliberate and hardware-verified, and both are asserted byte-for-byte in *that
radio's own* tests, where the knowledge lives. What must hold everywhere is that nothing the
IR models changes. Normalising is fine; losing a channel, a tone or a talkgroup is not.

## Images

The image-backed checks need a real read from the radio, found under
`~/Plugmatic/radios/<model>/**/*.bin` by matching `IRadioCodec.ImageSize`. A real image is a
far stronger fixture than anything synthetic — it carries the unmodelled bytes, the erased
slots and the odd factory values a hand-built one never would. The DM-32UV's two
normalisations above were invisible until a real image was round-tripped for the first time,
because the existing test used an image our own encoder had produced.

Without one, those checks skip. `ConformanceCoverage` prints which radios are covered so a
green run cannot quietly mean less than it looks like:

```
d878uv   image 1,669,942 bytes  anchors 2  write yes
dm32uv   image 1,048,576 bytes  anchors 0  write yes
uv5r     image 6,464 bytes      anchors 2  write yes
```
