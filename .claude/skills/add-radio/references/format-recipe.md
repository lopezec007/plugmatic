# Finding a field in an image (gates 4-5)

## Method: differential

The reliable way is to change exactly one thing and see what moves.

1. Read the image (`plugmatic dev dump --radio <m> --out a.bin`).
2. Change one setting in the vendor CPS — one channel's tone, one power level — and write it
   with the CPS.
3. Read again into `b.bin`. `plugmatic dev diffbin a.bin b.bin` shows what moved.
4. The bytes that moved are that field, plus whatever the radio touches on every write.

Step 4's second half is why you take **three reads with no changes** at gate 3: it tells you
which regions are volatile on their own, so you can discount them.

This is how the UV-5R's receive-only encoding was established. Setting two channels to
duplex=off moved exactly 9 bytes: two TX frequency fields to `FF FF FF FF`, plus one
unrelated settings byte. That is an answer; guessing would not have been.

### The radio's own menu counts as a CPS

Step 2 does not need the vendor software. If the setting is reachable from the front panel,
**change it there** — no Windows, no CPS install, and the operator is already holding the
radio. Plugmatic never writes, so nothing it does can confuse the result.

This is the fastest tool in the whole kit for a field whose meaning you cannot guess. The
AnyTone's DCS polarity flag was found this way in one step, after a whole cycle of writing a
test channel and reading the display had only managed to prove the *previous* guess wrong:

```
plugmatic read --radio <m>                    # before
  … change the one setting on the radio …
plugmatic read --radio <m>                    # after
plugmatic dev diffbin <before>/read.bin <after>/read.bin
```

> `@ 0x00000D (1 bytes differ)` — one byte in 1,669,942. The TX DCS word went `0x8125` →
> `0x0325`: bit 15 cleared, **bit 9 set**, code untouched. Polarity is bit 9. It also cleared
> the standing hypothesis (signalling mode 3 at `0x09`) in the same breath, because that byte
> did not move.

Change **one** setting. A diff with two edits in it is two diffs you now have to separate, and
the radio may touch bytes of its own on any write.

## Reading a record

Once you have a record's offset and stride, most fields fall out quickly: BCD frequencies,
ASCII names, small enums for power and bandwidth. Watch for:

- **Names** — fixed-width, terminator varies (`0x00`, `0xFF`, or padding of either). Decode
  should stop at both.
- **Frequencies** — BCD, and the nibble order is not always what you expect. The UV-5R stores
  them LSB-first.
- **Tone fields** — the trap. See `known-traps.md` §1: an index and a value look identical in
  the low range.
- **Allocation** — some radios use a bitmap, some infer "present" from the record itself
  (`FF FF FF FF` frequency = empty), and some number channels by **position**, in which case
  the position is data and must be preserved (`Channel.MemoryIndex`).

## Unmodelled bytes

You will not model everything, and you must not destroy what you have not modelled.

- **Read-modify-write** a slot, keeping the original bytes (`RawRecord`), *or*
- **Rebuild wholesale** and accept that unmodelled bytes are lost.

The AnyTone does the first, which is why erased flash leaked into new records; the DM-32 does
the second, which is why a real image showed two fields being normalised. Both are defensible;
neither is free. Whichever you choose, write down which it is in the format doc.

If you read-modify-write, you need a **sentinel rule** for "this slot was never used". Derive
it from the radio's own data — on the AnyTone, only two offsets across all 84 records ever
held `0xFF`, so `0xFF` anywhere else means erased. Do not guess it.

## What "correct" means

The conformance suite defines it, and you get it for free by registering the radio:

- Re-encoding a real image **preserves every modelled field**. It may *normalise* bytes — a
  no-tone sentinel, a repaired index — but may not lose a channel, a tone or a talkgroup.
- Encoding is **idempotent**: whatever the first pass settles, the second leaves alone.
- Memory positions survive.
- A generated plug encodes and decodes back to itself.

Byte-level expectations that are true only of *this* radio — its specific normalisations —
go in that radio's own test file, with the evidence. Do not put them in the shared suite, and
do not restate the shared checks per radio.

## Writing it down

`docs/formats/<model>-format.md` and `<model>-protocol.md`, with a `verified:` marker per
fact. Flip it only on evidence: a capture, a diff, or a display reading. `VERIFY` left in
place is a feature — the UV-5R's inverted-DCS encoding is still `VERIFY`, and `Encode`
refuses rather than guessing, which is the correct behaviour for an unknown that would
otherwise put a transmit-enabled channel somewhere it should not be.
