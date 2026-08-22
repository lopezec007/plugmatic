# Baofeng UV-5RA — codeplug format

**Status: capabilities only.** The memory layout has not been verified against this radio
(see `uv5r-protocol.md` — it has not answered a handshake), so `Uv5rCodec` implements
`Capabilities` and refuses `Encode`/`Decode`. Everything below is what the *builder* needs,
and every row of it is a published figure for the UV-5R family rather than a hardware
observation.

## 1. Limits

| Property | Value | source / verified |
|---|---|---|
| Memories | 128 | UV-5R family documentation; verified: **no** |
| Zones | **none** — the radio has no zone concept | as above |
| Digital | **none** — analog FM only | as above |
| Contacts / group lists / scan lists | none | as above |
| Channel name field | 7 characters | as above |
| TX bands | 136-174 MHz, 400-520 MHz | as above |

These drive `plugmatic build --radio uv5r`, which is why they are worth having before the
protocol: a plug can be generated and reviewed with no radio attached.

## 2. What the builder does with them

- **No DMR.** `RadioCapabilities.SupportsDigital` is false, so no digital channels, contacts
  or group lists are generated at all.
- **No zones.** `MaxZones` of 0 means zone grouping still runs (it orders the channel list)
  but no zones are emitted, and scan lists follow zones so none are emitted either.
- **128-channel budget.** The fixed GMRS (22) and NOAA (7) channels are reserved before
  repeaters are added, so the standard frequencies land regardless of how many repeaters are
  in range; repeaters are nearest-first and fill what is left.
- **7-character names.** Every generated name is fitted to the radio's field, including the
  uniquifying fallbacks. NOAA drops its prefix rather than truncating — `WX3`, not a seventh
  copy of `NOAA WX`.

For Fort Collins that yields 110 channels: 81 repeaters, 22 GMRS, 7 NOAA.

## 3. Safety carried over

NOAA is receive-only by construction (I4) and the 467 MHz GMRS interstitials stay
receive-only regardless of the GMRS acknowledgment (D9) — both enforced in the builder and
covered by tests, not left to this radio's codec.
