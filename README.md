# plugmatic

Give it where you are; it programs your DMR radio. plugmatic fetches repeater data for
a location (ZIP, lat/long, or UTM), generates a complete codeplug — DMR talkgroup
channels, analog ham, GMRS (receive-only until you accept the license terms), NOAA
weather — and writes it to the radio over the programming cable. The radio's existing
codeplug is **always read and archived before any write**; there is no flag to skip it.

Supported radios, each via a natively implemented codeplug codec and serial protocol (no
factory CPS, no external tools). License: 0BSD.

| `--radio` | Radio | Read | Write |
|---|---|---|---|
| `dm32uv` | Baofeng DM-32UV | yes | yes |
| `d878uv` | AnyTone AT-D878UV | yes | yes |
| `uv5r` | Baofeng UV-5RA | yes | yes |
| `ha1g` | Retevis Ailunce HA1G | yes | yes |
| `thd75a` | Kenwood TH-D75A | yes | not yet |

Note the HA1G's amateur transmit unlock, below — it is not part of the codeplug.

The TH-D75A reads, decodes and builds; writing is held back until its upload protocol has
been captured rather than guessed. It is also the first radio here with **D-Star** and no
DMR, the first tri-band one, and the first whose transmit power is not part of a memory
channel — see below.

## Install

Prebuilt single-file binaries (from a release, or build them yourself):

```sh
dotnet publish src/Plugmatic.Cli -c Release -r linux-x64 --self-contained -p:PublishSingleFile=true
dotnet publish src/Plugmatic.Cli -c Release -r win-x64  --self-contained -p:PublishSingleFile=true
```

From source: .NET 10 SDK, then `dotnet build` / `dotnet run --project src/Plugmatic.Cli`.

## Quick start

```sh
plugmatic doctor                      # environment check with fix-it hints
plugmatic ports                       # find the programming cable (CH340/FTDI/Prolific)
plugmatic config set dmr.id 1234567   # your DMR ID — without it, DMR channels are RX-only
plugmatic config set dmr.callsign AB0CD

plugmatic read  --radio dm32uv                       # backup = a read run
plugmatic build --location 80525 --radius 40mi       # generate (no hardware touched)
plugmatic write --radio dm32uv --plug <run-dir>      # program (auto pre-write backup)
```

Your own channels — a club repeater, a family GMRS channel with its own tones — go in a
`channels:` section of your profile, alongside the rest of the build's settings. Zones merge
by name, so a channel asking for `zone: GMRS` lands with the standard GMRS 1-22 rather than
in a zone of its own:

```sh
plugmatic channels example        # a commented template to paste into your profile
plugmatic channels check          # validate: no radio, no network
plugmatic build --location 80525  # your profile's channels are merged in
```

`radios: [all]` means *every radio that can*: one that cannot reach the frequency or has no
such modulation is skipped with a warning, and so is a radio plugmatic has no codec for yet.
Naming a radio outright makes the same incompatibility an error.

See [docs/user-channels.md](docs/user-channels.md) for the full field list and what is
checked. `plugmatic channels check` validates against **every** radio the file targets, so
"this name is too wide for the UV-5RA" surfaces before you build for one.

Every hardware operation creates a run directory under `~/Plugmatic/radios/dm32uv/`
with the binary artifacts, decoded YAML, a full transfer log, and a manifest. To roll
back to any earlier state:

```sh
plugmatic write --radio dm32uv --image ~/Plugmatic/radios/dm32uv/<run>/pre-write.bin
```

## Before you read or write: Baofeng UV-5R volume

**Turn the UV-5R's volume all the way up before programming it.** On the UV-5R family the
programming data shares the speaker path, and at low volume the radio can be completely
silent on the wire — not a slow read or a garbled one, but no answer at all.

This is [CHIRP](https://chirpmyradio.com/)'s long-standing advice, and credit to them for
it: plugmatic spent three sessions unable to get a single byte out of a UV-5RA, sweeping 40
baud and control-line combinations with the *correct* handshake among them the whole time.
The radio answered on the first attempt once the volume was turned up.

If a UV-5R stays silent, check the volume before you check anything else.

## Kenwood TH-D75A: power is a key, not a codeplug field

Every other radio here stores transmit power per memory channel, so plugmatic can cap the
467 MHz GMRS interstitials at the step nearest their 0.5 W class. The TH-D75A stores power
**per band** — it is the PWR key — and no codeplug can set it. plugmatic says so after a
write instead of implying a cap it cannot enforce.

A stock TH-D75A also transmits only on 144-148, 222-225 and 430-450 MHz while receiving from
0.1 MHz up, so its **GMRS** channels are generated receive-only: it hears them and cannot key
them. (NOAA is receive-only on every radio regardless, under I4.)

### If you have done the extended-transmit (MARS/CAP) mod

Removing resistor `R2` opens transmit to 136-174, 216-235 and 410-470 MHz, which brings GMRS
into range: <https://www.worldwidedx.com/threads/kenwood-th-d74-th-d75-extended-transmit-mod.221843/>

That is a change to *your* radio, not to the model, so plugmatic does not assume it. Declare it
for your unit and it is applied on top of the stock capabilities:

```sh
plugmatic config extended-tx enable  --radio thd75a   # asks you to confirm you actually did it
plugmatic config extended-tx status  --radio thd75a
plugmatic config extended-tx disable --radio thd75a
```

With it declared, GMRS channels are generated transmit-enabled (still subject to
`config gmrs-tx`), and every build prints the reminder that **GMRS power is yours to set**:
FRS 8-14 are rated 0.5 W, this radio's power is per band, so put the band on L or EL by hand
before transmitting on those.

## Ailunce HA1G: amateur transmit is a boot key sequence

The HA1G ships transmitting on GMRS only. Amateur transmit is enabled on the radio itself —
hold **PTT and 8** with it powered off, then power on — and **that state is not stored in the
codeplug**, so plugmatic can neither set it nor restore it.

A normal `plugmatic write --plug` preserves it: every write builds on a backup read seconds
earlier, and the radio's settings are carried through untouched. The case that catches people
is a **restore**:

```sh
plugmatic write --radio ha1g --image <old>.bin     # also restores that image's lock state
```

If amateur transmit stops working after a restore, re-apply the key sequence. GMRS is
unaffected either way. plugmatic prints a reminder after every write to this radio.

## Linux serial permissions

The programming cable shows up as `/dev/ttyUSB0` owned by group `dialout`:

```sh
sudo usermod -aG dialout $USER   # then log out and back in
# or, for the current session only:
sudo chmod a+rw /dev/ttyUSB0
```

If ModemManager grabs the port: `sudo systemctl stop ModemManager`.

## Windows notes

The cable appears as a `COMx` port (CH340 driver from Windows Update). Pass it
explicitly if more than one port exists: `--port COM5`. Credentials are stored
DPAPI-encrypted under your user profile.

## Standard channels

Every build carries, alongside the repeaters it finds:

| Zone | Contents |
|---|---|
| Ham Calling | the national calling frequencies, band by band — see below |
| GMRS | GMRS 1-22, plus any GMRS repeaters in range |
| NOAA WX | WX1-7, always receive-only |

The calling table covers 160m up through 23cm, and **each radio gets only what it can
actually transmit on, in the mode the band plan calls for**. That last part is not
cosmetic: 14.285 is USB and 10.106 is CW, and generating either as FM would put a wideband
FM signal into a weak-signal segment. A VHF/UHF FM handheld therefore takes 2 of the 34 —
146.520 and 446.000 — and skips 144.200 and 432.100 even though they are in band, because
they are SSB calling frequencies. The build says so:

```
note: Ham calling frequencies: 2 of 34 programmed; 32 are outside this radio's
      transmit bands or need a mode it does not have (FM).
```

Turn them off with `hamCalling: false` in a profile.

## Repeater data sources

- **RadioID.net** (no key needed): DMR repeaters, color codes, embedded static
  talkgroups. Works out of the box.
- **RepeaterBook** (primary for analog ham + GMRS): requires an approved app token —
  request API access from RepeaterBook, then set `RB_TOKEN`. Without a token, plugmatic
  degrades gracefully to RadioID's DMR data and the fixed GMRS/NOAA channels.
- **BrandMeister** (optional): `BM_API_KEY`. Adds per-repeater static talkgroups with the
  timeslots that repeater actually uses, instead of the profile's defaults. In a Colorado
  build that is 23 of 41 DMR repeaters carrying 91 static talkgroup assignments.

  As of 2026-08-22 the endpoint this uses — `/v2/device/{id}/talkgroup` — answers
  **identically with no key, with a valid key, and with a bogus one**, and a key minted
  today carries `scopes: []`. Setting it identifies you to BrandMeister; it does not
  unlock anything. Static talkgroups work without it.

### Credentials

Each is read from, in order: the **environment**, the project **`.env`**, then the OS
**credential store** (`plugmatic config set repeaterbook.token <token>`). `.env` beats the
credential store so a key you have just written into the file in front of you is the one
that gets used. Copy [.env.example](.env.example) to `.env` — it is gitignored — and run
`plugmatic doctor`, which reports which source answered for each without printing values:

```
[ok  ] RepeaterBook token configured (from .env (/home/you/plugmatic/.env))
[ok  ] BrandMeister key configured (from .env (/home/you/plugmatic/.env))
```

Responses are cached in SQLite for 7 days; `--offline` uses only the cache and never
opens a socket.

## GMRS

GMRS channels are generated **receive-only** by default. Transmitting on GMRS requires
an FCC GMRS license; enable TX only after reading and accepting the acknowledgment:

```sh
plugmatic config gmrs-tx enable      # prints the statement; type "I ACCEPT"
```

Power and bandwidth per FCC Part 95E class are enforced automatically: the 462 interstitials
are a 5 W class, and the **467 interstitials transmit at whichever of the radio's steps is
closest to their 0.5 W rating** — they are not receive-only. **NOAA weather channels are
always receive-only** (I4); that one is unconditional and is not part of the GMRS
acknowledgment.

## Safety model

- Writes are impossible without a same-run fresh backup (`pre-write.bin`).
- The radio's reported model must match; mismatch aborts, no override.
- Generated images pass an encode/decode round-trip gate before any write.
- Post-write, the image is read back and compared.
- The protocol layer contains no firmware/bootloader sequences and refuses writes
  outside the radio's reported codeplug memory region.

## Development against the radio

`plugmatic dev` — `identify`, `dump`, `decode`, `diffbin`, `replay`, `writeback`.
The DM-32UV wire protocol and codeplug format are documented (and hardware-verified)
in [docs/formats/](docs/formats/); the FakeRadio test double executes the protocol
doc in CI. See [docs/hardware-checklist.md](docs/hardware-checklist.md) for the
bring-up ladder.

## Attribution

ZIP centroid data © GeoNames (CC-BY 4.0). Protocol documentation sources credited in
[NOTICE](NOTICE).
