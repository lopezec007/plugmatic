# Baofeng UV-5RA — serial programming protocol

**Status: not established.** The radio has never answered. Nothing here is implemented,
and nothing should be until it does — the same rule that governs every other radio in this
project: facts first, hardware outranks references, and no code from unverified facts.

## 1. What was tried (2026-08-22)

`/dev/ttyUSB0`, CH340 (`1a86:7523`) — the same cable and adapter that had been talking to a
DM-32UV minutes earlier, never unplugged between the two (same USB bus/device number). The
DM-32UV stopped answering at the same moment, which is consistent with the cable having been
moved to the UV-5RA.

| Swept | Values |
|---|---|
| Baud | 9600, 19200, 38400, 57600, 115200 |
| DTR × RTS | all four combinations |
| Handshake magic | the published UV-5R-family magics (classic, 2012, 2013, F4, BFB), UV-6R, BF-888S, UV-B5 |
| Bare probes | `PROGRAM`, `0x02` |

**Not one byte came back, on any combination.** 40 baud/line-state combinations for the two
most common magics, then ten different magics at 9600.

## 2. What that means

A radio that is listening replies to *something* — even a wrong magic usually produces a
NAK or garbage. Total silence across the sweep points at the link, not the protocol:

- the programming plug not fully seated (the two-pin K plug needs a firm push, and the
  ring contact is easy to leave a millimetre out — by far the most common cause);
- the radio switched off, or off frequency of the cable's expectations;
- a cable wired for a different radio family. The DM-32UV working through it proves the USB
  side and the adapter, not the pinout at the radio end.

## 3. What exists in the meantime

`plugmatic build --radio uv5r` works and needs no radio: it generates and validates a
complete plug against the radio's real limits (§`uv5r-format.md`). `read` and `write`
refuse with an explanation rather than guessing.

## 4. What to do when it answers

1. Re-run the sweep (`scratchpad/uv5r_sweep.py` pattern) and record which magic, baud and
   line state produced the ACK, plus the 8-byte identify response — that fixes the variant.
2. Write §1-§3 of this document from that, with `source:` / `verified:` on every row.
3. Implement the read path from the document, verify a full read against the radio, and
   only then consider the codec. Ladder step 4 (a mutation test, read back in a *separate*
   session where the radio requires it) gates any write.
