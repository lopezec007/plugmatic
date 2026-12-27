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
| `dm32uv-rf` | Baofeng DM-32UV running [RadioFoundry](https://github.com/radiofoundry/radiofoundry) firmware | yes | yes |
| `d878uv` | AnyTone AT-D878UV | yes | yes |
| `uv5r` | Baofeng UV-5RA | yes | yes |
| `ha1g` | Retevis Ailunce HA1G | yes | yes |
| `thd75a` | Kenwood TH-D75A | yes | yes |

Each of these has a quirk that is not in its codeplug — a volume setting, a boot key
sequence, a power control that no codeplug field reaches. See
[Radio-specific notes](#radio-specific-notes) before programming one for the first time.

The TH-D75A is the first radio here with **D-Star** and no DMR, the first tri-band one, and
the first with limits its memory records simply cannot hold.

## Install

### 1. Install the .NET 10 SDK

plugmatic is built with .NET 10 (LTS). You need the **SDK**, not just the runtime.

**Linux.** Ubuntu 24.04 and newer carry it in their own feed:

```sh
wget https://packages.microsoft.com/config/debian/13/packages-microsoft-prod.deb -O packages-microsoft-prod.deb
sudo dpkg -i packages-microsoft-prod.deb
rm packages-microsoft-prod.deb
sudo apt update && sudo apt install -y dotnet-sdk-10.0
```

On Ubuntu 22.04, add the backports PPA first (`sudo add-apt-repository ppa:dotnet/backports`).
Debian, Fedora, RHEL and openSUSE have their own packages — see
[Install .NET on Linux](https://learn.microsoft.com/dotnet/core/install/linux).

For a distro without a package, or to install without root, use Microsoft's script:

```sh
curl -L https://dot.net/v1/dotnet-install.sh -o dotnet-install.sh
chmod +x ./dotnet-install.sh
./dotnet-install.sh --channel 10.0
```

That installs into `~/.dotnet` and **does not touch your PATH**, which is its own
"command not found" a minute later. Add this to `~/.profile` or `~/.bashrc`:

```sh
export DOTNET_ROOT=$HOME/.dotnet
export PATH=$PATH:$DOTNET_ROOT:$DOTNET_ROOT/tools
```

**Windows.** With winget:

```console
winget install Microsoft.DotNet.SDK.10
```

Or download the installer from
[dotnet.microsoft.com/download/dotnet/10.0](https://dotnet.microsoft.com/download/dotnet/10.0).
Both put `dotnet` on PATH for you. Confirm with `dotnet --version`, which should print `10.`
or higher.

### 2. Build it

```sh
git clone <this repo> && cd plugmatic
dotnet publish src/Plugmatic.Cli -c Release -r linux-x64 --self-contained -p:PublishSingleFile=true
dotnet publish src/Plugmatic.Cli -c Release -r win-x64  --self-contained -p:PublishSingleFile=true
```

Each writes a self-contained binary — no .NET needed on the machine that runs it — to:

```
src/Plugmatic.Cli/bin/Release/net10.0/linux-x64/publish/plugmatic
src/Plugmatic.Cli/bin/Release/net10.0/win-x64/publish/plugmatic.exe
```

Working from source instead: `dotnet build`, then `dotnet run --project src/Plugmatic.Cli -- <args>`.

### 3. Put it on your PATH

`dotnet publish` builds; it does not install. Until you do this step, `plugmatic <command>`
is `command not found`.

**Symlink it — do not copy the binary out on its own.** Despite `PublishSingleFile`, two
native libraries are *not* bundled into the executable and sit beside it in `publish/`:
`libe_sqlite3.so` (the repeater cache) and `libSystem.IO.Ports.Native.so` (serial access).
A lone copy of the binary starts, prints `--version` and passes `doctor`, then dies with
`DllNotFoundException: Unable to load shared library 'e_sqlite3'` the first time you run
`fetch` or `build`. A symlink resolves back to the publish directory, so the sidecars are
still found:

```sh
mkdir -p ~/.local/bin
ln -s "$PWD/src/Plugmatic.Cli/bin/Release/net10.0/linux-x64/publish/plugmatic" ~/.local/bin/plugmatic
```

That same `DllNotFoundException` also appears when the sidecars are missing from `publish/`
itself, which happens if the publish ran with different flags than the ones above. The error
names the directory it searched — check it, and if `libe_sqlite3.so` is not there, re-run the
publish command exactly as written rather than copying files in by hand:

```sh
ls src/Plugmatic.Cli/bin/Release/net10.0/linux-x64/publish/   # expect libe_sqlite3.so here
```

If `plugmatic` is still not found, `~/.local/bin` is probably not on your PATH. On Debian and
Ubuntu `~/.profile` adds it only *if the directory already existed at login*, so after
creating it you need to log out and back in, or `source ~/.profile`.

Windows has the same trap — `e_sqlite3.dll` sits beside `plugmatic.exe` rather than inside
it — so add the `publish` directory itself to your PATH rather than copying the .exe out.

### 4. Python, for RepeaterBook data

`fetch` and `build` reach RepeaterBook through the **[`repeaterbook`](https://pypi.org/project/repeaterbook/)
PyPI package**, run as a subprocess. This is not a convenience: since 2026-03-03 RepeaterBook's
export API is closed to unapproved clients, and your `rbuapp_` token is bound to one approved
application. plugmatic is not that application, so its own HTTP client is refused with
`auth_missing` no matter which header carries the token. The `repeaterbook` package *is* an
approved client, so the sanctioned route is to let it make the call under your token and hand
the result back. Its application identity is deliberately left at the package's defaults.

```sh
python3 -m venv .venv
.venv/bin/pip install repeaterbook
```

plugmatic prefers the project's own `.venv` and falls back to `python3` on PATH. `read`,
`write` and `diff` never need any of this — only the two commands that go to the network do.

## Quick start

```sh
plugmatic doctor                      # environment check with fix-it hints
plugmatic ports                       # find the programming cable (CH340/FTDI/Prolific)
plugmatic config set dmr.id 1234567   # your DMR ID — without it, DMR channels are RX-only
plugmatic config set dmr.callsign AB0CD

plugmatic read  --radio dm32uv                       # backup = a read run
plugmatic build --location 80525 --radius 64km       # generate (no hardware touched)
plugmatic write --radio dm32uv --plug <run-dir>      # program (auto pre-write backup)
```

`plugmatic doctor` is the one to run first on a new machine: it reports the cable, serial
group membership, and which source answered for each credential, without printing values.

### Credentials

Two keys, both optional in the sense that `read`/`write`/`diff` never touch them, and both
read from — in order — the **environment**, the project **`.env`**, then the OS **credential
store**. `.env` beats the credential store, so a key you have just written into the file in
front of you is the one that gets used.

| Key | Needed for | Get one at |
|---|---|---|
| `RB_TOKEN` | `fetch`, `build` — analog ham and GMRS | [repeaterbook.com/user/api_apps.php](https://www.repeaterbook.com/user/api_apps.php) |
| `BM_API_KEY` | optional; per-repeater static talkgroups | BrandMeister SelfCare — see below |

**Getting a RepeaterBook token.** Sign in to RepeaterBook, go to
[**API Applications**](https://www.repeaterbook.com/user/api_apps.php) under your account,
and register an application. Approval is manual and not instant. The token you are issued
looks like `rbuapp_…` and is tied both to your account and to that one approved application —
which is why plugmatic goes through the `repeaterbook` package rather than calling the API
itself (see [step 4](#4-python-for-repeaterbook-data)). Without a token plugmatic degrades
gracefully to RadioID's DMR data plus the fixed GMRS and NOAA channels.

**Getting a BrandMeister key**, if you want one at all — see [Repeater data
sources](#repeater-data-sources) for why it currently changes nothing. In
[BrandMeister SelfCare](https://brandmeister.network/), click your callsign or avatar, then
**Profile Settings** → **Security Settings** → **API Keys** → **Add**. Note that a
BrandMeister key grants full access to your SelfCare account, including any repeater sysop
functions you hold, so treat it accordingly.

Copy [.env.example](.env.example) to `.env` — it is gitignored — or use the credential store:

```sh
plugmatic config set repeaterbook.token rbuapp_...
plugmatic config set brandmeister.apikey eyJ...
plugmatic config list                              # secrets show as <set>, never printed
```

`plugmatic doctor` then reports which source answered:

```
[ok  ] RepeaterBook token configured (from .env (/home/you/plugmatic/.env))
[ok  ] BrandMeister key configured (from .env (/home/you/plugmatic/.env))
```

Responses are cached in SQLite for 7 days; `--offline` uses only the cache and never opens
a socket. On Windows the credential store is DPAPI-encrypted under your user profile.

### Location and radius

`--location` takes a ZIP, a lat/long pair, or a UTM reference; `--format` forces the reading
if one is ambiguous.

Distances are in kilometres everywhere: the profile, the flag, the tables `fetch` prints.

| `--radius` | Means |
|---|---|
| `100km` | 100 km |
| `100` | 100 km — the suffix is optional |

**The default is 100 km**, which comes from the profile's `radiusKm` key rather than the
flag, so a profile is the place to change it permanently. `--radius` overrides the profile
for one build. (A `mi` suffix is still converted if you type one. A profile that still has
the old `radiusMi` key is refused, with the line to replace it with.)

**The radius is a circle, not a state.** RepeaterBook and RadioID answer by state, so
plugmatic asks for every state the circle reaches and keeps what is within the distance:

```
Resolved 80525 -> 40.5384, -105.0547 (Fort Collins, CO)
Searching Colorado, Wyoming, Nebraska
```

Cheyenne and Laramie are in a Fort Collins build at 100 km; before this, only Colorado was
asked. A state is chosen when one of its ZIP centroids is within the radius plus 50 km —
the margin is for repeaters on mountains a long way from a post office — so a state can be
listed and contribute nothing, as Nebraska does here. Each state is cached separately, and
`--offline` needs every one of them to have been fetched once. US states only: a radius
that crosses into Canada or Mexico stops at the border.

A wider radius runs into the radio's shape before it runs out of channels, and `build` says
so in `warning:` lines printed ahead of its notes:

```
warning: zone 'Fort Collins' has 86 channels, 6 more than the 80 this radio holds in a zone,
         so it was split by repeater into 2: Fort Colli W0QEY (80), Fort Colli N0SZ (6). To
         keep it whole, lower maxTalkgroupsPerRepeater or drop a talkgroup in the profile.
warning: this radio holds 68 zones; 69 place zones were combined into 62 (named "first place
         +N"). Channel names and memory positions are unchanged. A smaller radius gives every
         place its own zone.
```

Neither loses a channel and both leave a valid plug; they are warnings because the zone list
is no longer the one the profile describes. The first is governed by channels per repeater,
the second by how many towns are in range.

It also reaches the second user of a frequency pair. Where a far repeater has the same pair
and the same tone as a nearer one — or on DMR the same color code, slot and talkgroup — the
radio could not tell a channel for it from the one already made, so it gets none of its own:
its town's zone lists the nearer repeater's channel, and a note names both. Two DMR repeaters
on one pair with different color codes are different channels and each gets its own.

### Profiles

A profile is one YAML file holding the whole build: search radius, which generators run, DMR
talkgroups, and your own channels. **Your profiles go in `~/Plugmatic/config/profiles/`**, as
`<name>.yaml`. plugmatic looks there first, then in a `profiles/` directory beside the binary,
then in `./profiles` relative to wherever you ran the command.

```sh
plugmatic build --location 80525 --profile evening      # ~/Plugmatic/config/profiles/evening.yaml
plugmatic build --location 80525 --profile ./my.yaml    # or any path
plugmatic build --location 80525                        # no --profile: see below
```

With no `--profile`, plugmatic loads the profile named **`colorado-default`** if a file by
that name exists in any of those directories, and otherwise falls back to a small built-in.
So the way to make your settings apply to every build without typing `--profile` is to name
your file `colorado-default.yaml` in `~/Plugmatic/config/profiles/`.

Every talkgroup in a profile needs its **own name**. The name is what a channel points at and
the only thing the radio shows when a call comes in, so two talkgroups sharing one give you a
pair of channels per repeater that look identical and key different talkgroups. plugmatic
refuses the build and says which two:

```
1 problem(s) in the talkgroups of profile 'colorado-default':
  talkgroups 4000 and 9990 are both named 'Parrot' — the name is all the radio shows, so two
  talkgroups cannot share one; rename one of them
```

(Names that are distinct in the file and collide only after being cut to a narrow radio's
name width are not your mistake, and are disambiguated with a note instead.)

Channels can also live apart from the profile, in `~/Plugmatic/config/channels.yaml` or a
`--channels <path>` file; all sources are merged. `--no-channels` skips them for one build.

Validate before you build — it needs neither radio nor network, and checks against **every**
radio the channels target, so "this name is too wide for the UV-5RA" surfaces before you
build for one:

```sh
plugmatic channels check --profile evening
plugmatic channels example        # a commented channel template to paste into a profile
```

`radios: [all]` means *every radio that can*: one that cannot reach the frequency or has no
such modulation is skipped with a warning, and so is a radio plugmatic has no codec for yet.
Naming a radio outright makes the same incompatibility an error. Zones merge by name, so a
channel asking for `zone: GMRS` lands with the standard GMRS 1-22 rather than in a zone of
its own. See [docs/user-channels.md](docs/user-channels.md) for the full field list.

#### Template profile

Also shipped as [profiles/template.yaml](profiles/template.yaml) — copy it to
`~/Plugmatic/config/profiles/` and edit.

```yaml
name: template

# ---------------------------------------------------------------- search area
radiusKm: 100                # kilometres, like every other distance here.
maxChannels: 1000            # hard cap on generated channels

# ---------------------------------------------------------------- what to generate
analogHam: true              # FM repeaters from RepeaterBook
digitalHam: true             # DMR repeaters from RadioID.net
dStarHam: true               # D-Star repeaters. Independent of digitalHam: the two modes
                             # share no hardware. Radios without D-Star ignore it.
gmrs: true                   # GMRS 1-22 + GMRS repeaters. RX-only unless `config gmrs-tx enable`
noaa: true                   # NOAA WX zone, always RX-only
hamCalling: true             # national calling frequencies, band by band, in their own zone

# ---------------------------------------------------------------- naming and zones
nameStyle: callsign          # callsign ("W0ABC Colorado") | frequency ("775 Colorado")
namingTemplate: "{khz} {call}"   # tokens: {call} {city} {mhz} {khz}. Must fit 16 chars.
zoneStrategy: by-town        # by-town | by-repeater | by-network

# ---------------------------------------------------------------- analog receive
rxTone: none                 # none = carrier squelch (default) | downlink = decode the
                             # repeater's published downlink tone where it publishes one.

# ---------------------------------------------------------------- DMR
maxTalkgroupsPerRepeater: 8  # caps talkgroup fan-out per repeater

talkgroups:                  # slot is the preference used when a repeater publishes no hint
  - { name: Local 2, id: 2, slot: 2 }
  - { name: Colorado, id: 3108, slot: 1 }
  - { name: TAC 310, id: 310, slot: 1 }
  - { name: Parrot, id: 9990, private: true, slot: 2 }

# ---------------------------------------------------------------- your own channels
channels:

  # Plain simplex. Only name, rx, radios and zone are required.
  - name: 2m Calling
    shortName: 2mCall        # used where `name` is too wide (the UV-5RA shows 7 characters)
    rx: 146.520
    radios: [all]
    zone: Personal

  # Analog repeater: an offset instead of an explicit tx, and different tones each way.
  - name: Club Repeater
    shortName: CLUB
    rx: 447.775
    offset: -5 MHz           # or give `tx:` outright; both is allowed only if they agree
    tone:
      tx: { type: ctcss, tone: 103.5 }
      rx: { type: ctcss, tone: 100.0 }
    power: high              # extralow | low | medium | high | turbo (clamped down if absent)
    bandwidth: narrow        # wide (25 kHz, default) | narrow (12.5 kHz)
    radios: [all]
    zone: Personal

  # DMR. The dmr: block replaces the tone: block, and everything in it is required.
  - name: KB0VGD Local
    rx: 447.325
    offset: -5 MHz
    dmr:
      colorCode: 1
      timeSlot: 2
      talkgroup: { name: Local 2, id: 2, type: group }   # group (default) | private
    radios: [d878uv, dm32uv]      # naming radios makes an incompatibility an error, not a skip
    zone: Fort Collins            # joins the generated Fort Collins zone

  # GMRS with DCS tones, merged into the standard GMRS zone.
  - name: Family GMRS
    shortName: FAM
    rx: 462.7125
    txTone: D263N            # shorthand spelling; DCS codes are octal, so no 8 or 9
    rxTone: D263N
    power: high
    bandwidth: wide
    radios: [all]
    zone: GMRS

  # Receive-only, and not FM: a shortwave time signal.
  - name: WWV 10 MHz
    shortName: WWV 10
    rx: 10
    modulation: am           # fm (default) | am | usb | lsb | cw
    bandwidth: wide
    power: extralow
    txEnabled: false
    radios: [thd75a]         # the only radio here that receives it
    zone: NIST

  # Odd split, explicit squelch and admit criteria.
  - name: Odd Split
    shortName: OddSpl
    rx: 147.510
    tx: 147.555
    squelch: 3               # 0-15, default 3
    admit: channel-free      # always (default) | channel-free | tone
    radios: [all]
    zone: Personal
```

### Runs and rollback

Every hardware operation creates a run directory under `~/Plugmatic/radios/dm32uv/`
with the binary artifacts, decoded YAML, a full transfer log, and a manifest. To roll
back to any earlier state:

```sh
plugmatic write --radio dm32uv --image ~/Plugmatic/radios/dm32uv/<run>/pre-write.bin
```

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

### GMRS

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

## Radio-specific notes

Each of these is a thing the codeplug cannot express, so plugmatic cannot set it for you.

### Baofeng UV-5R: turn the volume all the way up

**Turn the UV-5R's volume all the way up before programming it.** On the UV-5R family the
programming data shares the speaker path, and at low volume the radio can be completely
silent on the wire — not a slow read or a garbled one, but no answer at all.

This is [CHIRP](https://chirpmyradio.com/)'s long-standing advice, and credit to them for
it: plugmatic spent three sessions unable to get a single byte out of a UV-5RA, sweeping 40
baud and control-line combinations with the *correct* handshake among them the whole time.
The radio answered on the first attempt once the volume was turned up.

If a UV-5R stays silent, check the volume before you check anything else.

### Baofeng DM-32UV on RadioFoundry firmware: a different radio

A DM-32UV whose firmware has been replaced with
[RadioFoundry](https://github.com/radiofoundry/radiofoundry) is `--radio dm32uv-rf`, not
`dm32uv`. The cable is the same and nothing else is: the firmware speaks its own protocol,
keeps its own codeplug in a different layout, and leaves Baofeng's untouched lower in the
flash. `--radio dm32uv` gets no answer from it at all.

Where this stands: the driver is written from RadioFoundry's published specifications and
has been taken up the whole bring-up ladder on one radio
([docs/formats/dm32uv-rf-protocol.md](docs/formats/dm32uv-rf-protocol.md) §9). Test channels
and then the bring-up test plug were written and read off the radio's screen — tones, all
five power levels, bandwidth, offsets, receive-only, DMR channels — and a full generated
plug was written and read back. `read`, `build`, `diff` and `write` all work. That evidence
is for the RadioFoundry build it was gathered on (commit `59fa5a15`); the layout can change
between builds, and the radio says which one it runs at every identify. Things to know:

- **Your old codeplug did not come with you.** Backups under `~/Plugmatic/radios/dm32uv/`
  are images of Baofeng's codeplug and cannot be written to `dm32uv-rf`; `build` a plug for
  it instead. The limits differ too, and the next two points are the ones a plug shows.
- **Zones hold 80 channels, not 64, and there are 68 of them, not 250.** A town is still
  split by repeater when it has more channels than a zone holds, but fewer towns do: in a
  Fort Collins build Denver (79 channels) is one zone again, and Fort Collins (95) is
  still two. Past 68 zones, neighbouring towns are combined as on any radio.
- **No scan lists, and no 16-channel cap on a scan.** RadioFoundry scans the zone you are
  in — every channel of it, in order — so each zone is its own scan list and `build`
  generates none. A channel can be left out of its zone's scan from the radio's channel
  editor; plugmatic keeps that setting and never sets it.
- **RX group lists hold contacts, not bare talkgroup IDs.** Every list member needs a
  contact of the same name, or the plug is refused.
- **If every write is refused,** the radio's settings region still holds stock data. Run
  "Prepare Radio" in RadioFoundry's own Codeplug Editor once; plugmatic will not erase that
  region for you.
- **RadioFoundry's own settings are backed up and never written** — display, audio, key
  assignments. Restoring an old image does not roll them back.
- The radio must be at its Home screen, not in update mode. plugmatic never restarts it;
  the firmware reloads a written codeplug on its own.

### Kenwood TH-D75A: power is a key, not a codeplug field

Every other radio here stores transmit power per memory channel, so plugmatic can cap the
467 MHz GMRS interstitials at the step nearest their 0.5 W class. The TH-D75A stores power
**per band** — it is the PWR key — and no codeplug can set it. plugmatic says so after a
write instead of implying a cap it cannot enforce.

A stock TH-D75A also transmits only on 144-148, 222-225 and 430-450 MHz while receiving from
0.1 MHz up, so its **GMRS** channels are generated receive-only: it hears them and cannot key
them. (NOAA is receive-only on every radio regardless, under I4.) The build says so and points
at the modification below, because that limit is one you can lift and the others are not.

#### If you have done the extended-transmit (MARS/CAP) mod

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

### Ailunce HA1G: amateur transmit is a boot key sequence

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
# or, until the cable is next unplugged:
sudo chmod a+rw /dev/ttyUSB0
```

Group membership is fixed when a session starts, so the change does nothing for
terminals already open. On a systemd desktop it can also survive a logout: the
per-user service manager may outlive the session, and terminals it launches inherit
its old groups. If `plugmatic doctor` still fails the `dialout` check after logging
back in, it will say that you are in the group but the terminal is not. Then either
reboot, or run `newgrp dialout` for a shell that has the group now.

If ModemManager grabs the port: `sudo systemctl stop ModemManager`.

## Windows notes

The cable appears as a `COMx` port (CH340 driver from Windows Update). Pass it
explicitly if more than one port exists: `--port COM5`. Credentials are stored
DPAPI-encrypted under your user profile.

## Repeater data sources

- **RadioID.net** (no key needed): DMR repeaters, color codes, embedded static
  talkgroups. Works out of the box.
- **RepeaterBook** (primary for analog ham + GMRS): requires an approved app token, reached
  through the `repeaterbook` PyPI package — see [Credentials](#credentials) and
  [step 4](#4-python-for-repeaterbook-data). Without a token, plugmatic degrades gracefully
  to RadioID's DMR data and the fixed GMRS/NOAA channels.
- **BrandMeister** (optional): `BM_API_KEY`. Adds per-repeater static talkgroups with the
  timeslots that repeater actually uses, instead of the profile's defaults. In a Colorado
  build that is 23 of 41 DMR repeaters carrying 91 static talkgroup assignments.

  As of 2026-08-22 the endpoint this uses — `/v2/device/{id}/talkgroup` — answers
  **identically with no key, with a valid key, and with a bogus one**, and a key minted
  today carries `scopes: []`. Setting it identifies you to BrandMeister; it does not
  unlock anything. Static talkgroups work without it.

### When a repeater does not make it into the plug

Two different things get reported, and the difference is worth reading:

```
note: W0SKY 927.975000: its input 902.037500 is a valid pair, but outside this radio's
      transmit bands (136-174, 400-480 MHz); skipped. The source is fine — the radio has
      no transmitter in that band.
unusable W1VAN 146.200000: the source's offset '-25.000' puts the input at 121.200000 MHz,
      outside the 2 m band its output is in.
```

The first is a 33 cm machine on a dual-band handheld: nothing is wrong and nothing can be
fixed. The second is a listing whose offset field is simply wrong — plugmatic will not invent
a transmit frequency for it, so nothing is programmed and you can add the channel by hand
(with your own `offset:`) if you know the machine.

RadioID's offset field is free text typed by each repeater's owner, and roughly one Colorado
row in twenty is in the wrong units, the wrong sign, or nonsense. plugmatic reinterprets
exactly one case — a bare `+600` on 2 m, which is kHz written where MHz was meant — and only
when the kHz reading lands on that band's standard split. It says so when it does:

```
note: W1VAN 147.165000: the source's offset '+600' is kHz, not MHz; read as +0.600 MHz,
      giving an input of 147.765000. Check it against the repeater's own listing before you
      transmit.
```

Everything else is refused rather than repaired. `-5.000` on a 2 m output would read as a
5 kHz split — in band, plausible-looking and wrong — and that is precisely the kind of number
nobody should transmit on because a program guessed it.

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
doc in CI. The RadioFoundry variant has its own pair of documents and its own double
(FakeRadioFoundry); its protocol is hardware-verified and and so is its codeplug format, anchored on the screen with the bring-up test plug. See [docs/hardware-checklist.md](docs/hardware-checklist.md) for the
bring-up ladder.

## Attribution

ZIP centroid data © GeoNames (CC-BY 4.0). RepeaterBook access is via the
[`repeaterbook`](https://pypi.org/project/repeaterbook/) PyPI package, the approved client
through which plugmatic makes those calls. Protocol documentation sources credited in
[NOTICE](NOTICE).
