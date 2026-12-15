# Your own channels

Plugmatic generates channels from repeater directories, plus the fixed GMRS and NOAA sets.
A **user channel file** adds your own on top: a simplex frequency you and a friend use, a
club repeater the directories do not carry, a GMRS channel with the tones your family uses.

The natural home is a `channels:` section in your **profile**, which keeps the whole build —
settings, talkgroups and channels — in one file:

```yaml
# profiles/colorado-default.yaml
radiusKm: 100
gmrs: true
channels:
  - name: Home Simplex
    rx: 146.520
    radios: [all]
    zone: Personal
```

```
plugmatic channels check                        # validate: no radio, no network
plugmatic build --radio uv5r --location 80525
```

Channels can also live in a separate file, for a list kept apart from the profile:
`--channels <path>`, or `~/Plugmatic/config/channels.yaml`, which is picked up automatically.
Both sources are read and merged. `--no-channels` skips them for one build, and
`plugmatic channels example` prints a commented template.

The profile's own settings are parsed leniently — an unknown key is ignored — but its
`channels:` section is not. A misspelled key there is an error, the same as in a channel file.

## The shape of the file

```yaml
channels:
  - name: Club Repeater      # required
    shortName: CLUB          # used where `name` is too wide for the display
    rx: 447.775              # required. MHz unless a unit is given: "447775 kHz" works
    tx: 442.775              # optional; defaults to rx (simplex)
    offset: -5 MHz           # optional alternative to tx; signed
    tone:
      tx: { type: ctcss, tone: 103.5 }
      rx: { type: dcs, tone: "023", polarity: normal }
    power: high              # optional; extralow|low|medium|high|turbo, default high
    txEnabled: true          # optional; default true
    bandwidth: wide          # optional; wide (25 kHz, default) | narrow (12.5 kHz)
    modulation: fm           # optional; fm (default) | am | usb | lsb | cw
    squelch: 3               # optional; 0-15, default 3
    admit: channel-free      # optional; always (default) | channel-free | tone
    radios: [all]            # required. "all", or a list of models
    zone: Personal           # required on radios that have zones
```

A DMR channel replaces the tone block with a `dmr:` block. Everything in it is required
once the block is present:

```yaml
  - name: KB0VGD Local
    rx: 447.325
    offset: -5 MHz
    dmr:
      colorCode: 1
      timeSlot: 2
      talkgroup: { name: Local 2, id: 2, type: group }   # type: group (default) | private
      rxGroupList: RX All                                # optional; defaults to the generated list
    radios: [d878uv, dm32uv]
    zone: Fort Collins
```

### Tones

Two spellings, both accepted; using both for the same direction is an error rather than
something resolved silently.

| Form | Example |
|---|---|
| Block, explicit type | `tone: { tx: { type: ctcss, tone: 103.5 } }` |
| Shorthand, self-describing | `txTone: "103.5"` / `rxTone: D023N` |

CTCSS tones are in Hz and must be one the radios actually offer. DCS codes are **octal**, so
the digits 8 and 9 never appear in one; write them as `023`, `D023N` or `D023I`. Polarity is
a DCS notion only.

By default a generated analog channel decodes nothing on receive (carrier squelch) — see the
`rxTone` profile option. A user channel gets exactly the RX tone you write and nothing else.

### Frequencies and offsets

Bare numbers are MHz. `kHz`, `MHz` and `Hz` suffixes are accepted, which is what makes
`offset: -600 kHz` read naturally next to `rx: 145.750`.

Give `tx`, or `offset`, or neither (simplex). Giving both is allowed **only if they agree**;
if they disagree you are told what each one implies and what offset would have matched.

## How it merges

**Zones merge by name, case-insensitively.** `zone: GMRS` puts your channel in the same zone
as the standard GMRS 1-22 rather than in a second zone beside it. Same for a generated city
zone: `zone: Fort Collins` joins the one plugmatic already built.

Ordering, on a radio **with** zones:

| | |
|---|---|
| Zone order | your zones, then Ham Calling, then GMRS, then towns A-Z, then NOAA |
| Within a zone of your own | the order you wrote them in |
| Within GMRS / NOAA | your channels first, then service order (GMRS 1..22, WX1..WX7) |
| Within a town zone | alphabetical, your channels taking their place in it |

On a radio **without** zones — the UV-5RA — the memory list *is* the interface, so the same
grouping is expressed by position instead:

| | |
|---|---|
| Memory order | yours (file order), Ham Calling, GMRS (1..22), everything else A-Z, NOAA |

Your channels lead the list there whichever zone they asked for: where memory position is the
only handle you have on a channel, "mine are the low numbers" is worth more than filing one
of them under GMRS. Zoned radios keep provider order in memory, because there you navigate
the zone list and memory position is not visible.

**Your channels are never what gets cut.** On a radio whose memory is smaller than the
repeater list, the budget truncates distant repeaters; your channels and the fixed GMRS and
NOAA sets are reserved first.

**Your channel wins a collision** — by name *or* by being the same channel. If you define
`GMRS 5`, the standard GMRS 5 is not generated. If you define `Home Simplex` on 146.520, the
standard `2m FM Call` is not generated either, because under a different name it is still the
same channel and two entries you cannot tell apart is the wrong answer. A note says which,
and why. Nothing is silently renamed or silently dropped.

**Talkgroups de-duplicate by ID.** If your channel names talkgroup 3108 "CO Statewide" and
the profile already has 3108 as "Colorado", the existing contact is used and you are told —
two contacts for one ID makes the radio's caller display depend on which it finds first.

## What is checked

`plugmatic channels check` reports everything wrong with the file in one pass, so you are
not shown six errors, told to fix them, and then shown four more.

### Errors — the file is wrong

Radio-independent:

- missing `name`, `rx`, `radios`, or any `dmr` field once the block exists
- an unknown key (a misspelled `frequency:` is an error, not something quietly dropped)
- `tx` and `offset` that disagree
- a tone type that does not match the tone (`type: ctcss` with `D023N`, and the reverse)
- a CTCSS tone or DCS code that is not on the standard lists — with the nearest one named
- a DCS code containing an 8 or a 9
- tones or `bandwidth` on a DMR channel, where neither means anything
- a duplicate channel name, out-of-range colour code / timeslot / talkgroup ID / squelch
- a **modulation the rules forbid on that frequency** — CW on a GMRS channel, phone on 30m,
  anything but USB on the 60m channels, anything but AM in the aviation band. Only where the
  regulations fix the emission; voluntary band plans are not enforced, because "144.200 is
  the SSB calling frequency" is a convention worth following and a terrible thing to fail on

Per radio:

- a name too wide for the display, telling you the limit — never a silent truncation
- a missing `zone` on a radio where zones are how a channel is reached
- the frequency-class rules that apply to any channel however it was authored: NOAA stays
  receive-only (I4), and the GMRS interstitials stay inside their power class (D9)
- a radio you **named outright** that cannot carry the channel — see below

### Warnings — a radio cannot come along

`radios: [all]` means *every radio that can*. A radio that cannot reach the frequency, has no
such modulation, is analog-only, or cannot represent an inverted DCS code is skipped for that
channel with a warning, and everything else still builds. That is the point of writing `all`
rather than a list.

Naming a radio outright means you meant that radio, so the same incompatibility is an
**error** — you asked for something it cannot do.

```
warning: 'WWV 2.5 MHz': not programmed on dm32uv — RX 2.500000 MHz is outside its
         range (136-174, 400-480 MHz); it has no AM (this radio does FM)
```

Two more warnings:

- **A radio plugmatic cannot program yet.** `radios: [thd75a]` is not a typo to reject: the
  file may describe a radio you own that this build has no codec for. Those channels wait in
  the file, reported once per model rather than once per channel, and every other radio
  builds normally.
- **A power step the radio lacks.** `power: extralow` on a radio whose lowest is `low` uses
  `low` and says so. Power is the one incompatibility with a sensible fallback — you asked
  for as little as possible, and the nearest step is what you meant.

A file saying `radios: [all]` is checked against every registered radio, which is the only
way "does this fit on the UV-5RA" gets asked before you build for one.

## Not covered

Deliberately absent, because the IR does not model them and guessing would write something
into a radio that nobody chose: per-channel time-out timer, APRS, roaming, encryption,
tuning step, and DTMF/2-tone/5-tone signalling. Say so if you need one and it can be added
to the model properly.
