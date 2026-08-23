# Retevis Ailunce HA1G — serial programming protocol

Normative for `Plugmatic.Radios.Ha1g/Protocol`. Same discipline as the other radios
(spec §3.2): facts extracted here first, implemented **from this document**, every fact
carrying `source:` / `verified:`.

**Sources**

- **A capture of the wire between CHIRP and this radio**, 2026-08-23, taken with
  `strace -f -tt -yy -xx -e trace=read,write,ioctl` on the serial fd while CHIRP performed a
  download. Ground truth: an observation of the wire, on the operator's own unit. The
  Linux equivalent of the USBPcap captures used for the UV-5R and the AnyTone.
- CHIRP is GPL-3.0 and was **not** read for code. It was installed and run; every fact below
  comes from the captured bytes. The one exception is noted inline: the driver's public
  `BAUD_RATE` class attribute was read as a starting point, and then confirmed against the
  `TCSETS` ioctl in the capture, so it does not rest on that reading.
- The vendor CPS was not used. It is Windows-only and behind an email gate, and the capture
  made it unnecessary.

CHIRP gained an HA1G driver on 2025-10-27 (chirpmyradio.com issue #10989). Before that there
was no public support for this radio at all, and there is still no published format document.

---

## 0. Before anything

Unlike the UV-5R, this radio has no volume-related failure mode: its programming port is a
dedicated multi-pin connector, not the speaker path.

The one physical trap is the **connector**. It is a proprietary waterproof Motorola-style
plug with a threaded collar, shared with the Ailunce HD1/HD2 and Retevis RT29. It must be
seated *and screwed down*; a plug resting in the socket looks connected and is not.
(source: vendor documentation and retailer listings for the shared cable.)

The cable carries a **CH340** (`1a86:7523`) in the USB shell. (verified: hw — `lsusb` on
this cable, and `TCSETS` on `/dev/ttyUSB0` in the capture.)

> A note that cost this bring-up an hour: `plugmatic dev handshake-sweep` sent 200 read-class
> probes across 5 baud rates, 4 line states and 10 known openers and got **total silence** —
> and the radio was working perfectly the whole time. The sweep's openers are all
> Baofeng/AnyTone-family; this radio ignores anything that is not its own framing. On a radio
> from an unknown protocol family, silence from that sweep is **not** evidence about the
> cable. See §7.

## 1. Transport

| Property | Value | source / verified |
|---|---|---|
| Baud | 115200-8-N-1 | capture (`TCSETS c_cflag=B115200\|CS8\|CREAD\|CLOCAL`); verified: hw |
| Flow control | none (`CLOCAL`, no `CRTSCTS`) | capture; verified: hw |
| DTR | **asserted** on open (`TIOCMBIS [TIOCM_DTR]`) | capture; verified: hw |
| RTS | **asserted** on open (`TIOCMBIS [TIOCM_RTS]`) | capture; verified: hw |
| Input flush | `TCFLSH TCIFLUSH` immediately after the line state is set | capture |
| Adapter | CH340 (`1a86:7523`) | verified: hw |

Both control lines high is worth stating plainly, because it differs from the DM-32UV's
DTR-high/RTS-low. (verified: hw.)

## 2. Frame

Every frame in both directions has the same shape. All multi-byte header fields are
**little-endian**.

```
 0      4                    12      14                 14+len   +2
+------+--------------------+-------+------------------+--------+----+
|"RDTP"| 01 00 00 00 00 00  | len   | payload[len]     | crc16  | FF |
|      | 00 00              | u16le |                  | u16le  |    |
+------+--------------------+-------+------------------+--------+----+
```

| Field | Value | source / verified |
|---|---|---|
| Magic | ASCII `RDTP` (`52 44 54 50`) | capture; verified: hw |
| Header | 8 bytes, constant `01 00 00 00 00 00 00 00` in all 118 captured frames | capture |
| Length | payload length, u16 little-endian | capture; verified: hw |
| Check | **CRC-16/ARC** over bytes `[0 .. 14+len)` — magic and header included, check and terminator excluded — stored little-endian | capture; verified: hw |
| Terminator | one `0xFF` byte | capture; verified: hw |

CRC-16/ARC is poly `0x8005`, init `0x0000`, input and output reflected, no final xor. It was
identified by fitting the standard CRC catalogue against **all 118 captured frames at once**;
no other catalogue entry, and no simple sum, matches even one range. (verified: computed
against the full capture, both directions.)

> `0xFF` is a frame terminator, not an escape-free delimiter: payload bytes may be `0xFF` and
> frequently are (erased records are all `0xFF`). Frames must be parsed by **length**, never
> by scanning for `0xFF`.

## 3. Payload

```
 0     1     2         4         6
+-----+-----+---------+---------+------------------+
| cmd | op  | index   | count   | data[...]        |
|     |     | u16le   | u16le   |                  |
+-----+-----+---------+---------+------------------+
```

| `op` | Meaning | source |
|---|---|---|
| `0x00` | write, host → radio | capture |
| `0x01` | write acknowledgement, radio → host | capture |
| `0x02` | read request, host → radio | capture |
| `0x03` | read reply, radio → host | capture |

Bit 0 means "from the radio"; bit 1 means "read". The hello (§4.1) is a **write to section
`0x00`**, which is why it uses the `0x00`/`0x01` pair rather than an opener of its own. No
other `op` value appears in either capture. Writing is §6.

## 4. Session

### 4.1 Hello

The host writes the hello frame **twice, back to back, in a single 128-byte write**.
(verified: hw — one `write(fd, buf, 128)` containing two identical 64-byte frames.)

```
host:  cmd=0x00 op=0x00 index=0 count=1
       data = "HA1G " padded with NULs to 41 bytes
radio: cmd=0x00 op=0x01 index=0 count=1
       data = 32 bytes, "HA1G -000000000000000000-PCB-01"
```

The radio took **1.07 s** to answer the hello on this unit; every later reply came within
90 ms. Allow at least two seconds for this one. (verified: hw.)

The 32-byte reply is the model fingerprint. Plugmatic matches its leading `HA1G` against
`IdentifiesAs` and archives the whole string. The remainder is a serial/PCB field that reads
as all zeros on this unit.

### 4.2 Reading a section

The codeplug is not a flat address space. It is a set of numbered **sections**, each read as
a sequence of **1024-byte blocks**; the radio reports the block count in every reply, and the
last block of a section is short.

```
host:  cmd=<section> op=0x02 index=0 count=1   data = blockIndex u16le
radio: cmd=<section> op=0x03 index=blockIndex  count=<total blocks>  data = up to 1024 bytes
```

The host learns the block count from the first reply and then walks `blockIndex` from 0 to
`count-1`. Note the asymmetry: in a **request** the `index`/`count` header fields are the
request's own (always 0 and 1) and the wanted block number travels in `data`; in a **reply**
they carry the block index and the section's total block count. (verified: hw.)

### 4.3 Sections

Read in this order, which is also the order plugmatic packs them into its image (§5).

| `cmd` | Blocks | Bytes | Contents | Modelled by plugmatic |
|---|---|---|---|---|
| `0x02` | 1 | 14 | `"RCDB"` + version word | passthrough |
| `0x03` | 1 | 68 | model, serial, firmware | passthrough |
| `0x04` | 1 | 10 | version/capability word | passthrough |
| `0x06` | 1 | 100 | general settings | passthrough |
| `0x07` | 3 | 2338 | **zones** | yes — [format §4] |
| `0x08` | 43 | 43136 | **channels** | yes — [format §3] |
| `0x0B` | 4 | 3618 | scan lists | passthrough |
| `0x0C` | 1 | 68 | unknown, all zero on this unit | passthrough |
| `0x0D` | 1 | 258 | emergency / DTMF settings | passthrough |
| `0x0F` | 1 | 770 | four "System" records | passthrough |

Total **50,380 bytes**. (verified: hw — the byte counts above are the sum of the reply data
across a complete download.)

Sizes are per firmware. Plugmatic reads the block count from the radio rather than assuming
it, and **fails loudly** if a section's total length differs from this table rather than
silently producing a differently-shaped image.

### 4.4 Teardown

```
host:  cmd=0x6F op=0x00 index=0 count=1  data = 00
```

Sent once; the radio does not reply and the host closes the port. (verified: hw — this is the
last frame of the capture.)

### 4.5 Pacing

CHIRP left ~1 s between sections and ~180 ms between blocks within a section. The radio
answered every non-hello request in 12-90 ms, so most of that is the host being polite rather
than a requirement. Plugmatic reproduces the observed pacing rather than pushing the radio
harder, because nothing in the capture establishes a floor. (source: capture timestamps.)

### 4.6 A session will not open straight after the last one closed

**Two commands run back to back fail every other time.** During bring-up, `dev identify`
succeeded, the `dev dump` immediately after it failed the handshake, the next `dev dump`
succeeded, and the one after that failed — a clean alternation, with the radio otherwise
healthy and the same code succeeding on the retry.

The radio needs a moment after teardown (§4.4) before it will answer a new hello. Plugmatic
retries the handshake four times with 1.2 s between attempts and settles 300 ms after opening
the port, which makes consecutive reads work every time.

The UV-5R has the same habit after a write session. It is worth expecting on any of these
radios rather than diagnosing from scratch. (verified: hw — three consecutive `dev dump`
runs, all clean, once the retry was in place; before it, alternating failures.)

## 5. Plugmatic's packed image

The ten sections of §4.3, concatenated in that order, with no header and no metadata —
**50,380 bytes**. Same convention as the other radios here, and deliberately not CHIRP's
`.img` container, which orders them differently and appends a base64 metadata trailer.

The hello reply (§4.1) is *not* part of the image, matching how the UV-5R's 8-byte identify
is kept out of its packed image.

## 6. Writing

Established from a second capture, 2026-08-23: CHIRP downloading from this radio and then
uploading **the same bytes straight back**. A no-op write, so the radio's contents were never
at risk, and the only purpose was to put a write on the wire. (verified: hw — a plugmatic read
immediately afterwards was byte-identical to the read immediately before.)

### 6.1 Session

```
hello                                     (§4.1, identical to a read session)
read section 0x04                         (§4.2 — the vendor tool does this before writing)
write 0x06, 0x07, 0x08, 0x0C, 0x0F        (§6.2, in this order)
teardown 0x6F                             (§4.4)
```

Reads and writes **share one session** here — the version read above happens inside the write
session — so `SeparateReadWriteSessions` stays false. That is the opposite of the AnyTone,
where a read discards every staged write. (verified: hw.)

Whether the radio *requires* the `0x04` read before it will accept writes is unknown. It costs
one frame to reproduce and this project does not find out the hard way.

### 6.2 Write framing

```
host:  cmd=<section> op=0x00 index=blockIndex count=<total blocks>  data = up to 1024 bytes
radio: cmd=<section> op=0x01 index=0         count=1                data = blockIndex u16le
```

The acknowledgement carries the accepted block index in its **data**, mirroring the read
request, which carries the wanted block index in its data. Plugmatic checks it matches and
aborts if it does not. (verified: hw — 52 acknowledgements, all sequential.)

Note this makes the op field regular: bit 0 means "from the radio", bit 1 means "read". The
hello (§4.1) is simply a **write to section 0x00**, which is why it shares the `0x00`/`0x01`
pair.

### 6.3 What is written, and what is not

Five of the ten sections are written. **The other five are never sent.**

| `cmd` | Read | Written | Note |
|---|---|---|---|
| `0x02` | 14 | — | radio's own identity |
| `0x03` | 68 | — | radio's own identity |
| `0x04` | 10 | — | read before writing, never written |
| `0x06` | 100 | 100 | |
| `0x07` | 2338 | **3202** | 864 bytes of zero padding beyond what it reads |
| `0x08` | 43136 | 43136 | |
| `0x0B` | 3618 | — | scan lists |
| `0x0C` | 68 | 68 | |
| `0x0D` | 258 | — | emergency / DTMF |
| `0x0F` | 770 | **842** | 72 bytes of zero padding |

Every written section begins with **exactly the bytes the read returned**; the two longer ones
append zeros. (verified: hw — byte-compared across the whole capture.) Why the radio wants more
than it gives back is not known, and plugmatic reproduces the observed lengths rather than
theorising: `2338 + 864` happens to equal a 16-entry index table with 22 zone records, which is
suggestive and is *not* evidence.

**Sending a section the vendor tool never sends is out of bounds**, not merely unnecessary.
Addresses the vendor CPS never writes are exactly what destroyed 5,224 bytes of this operator's
AnyTone codeplug, twice. `Section.IsWritable` encodes the table above and the write path
refuses anything else (I8). [known-traps §3]

### 6.4 Pacing

**795 ms between a write acknowledgement and the next block**, with a spread of nine
milliseconds across 42 gaps. That is far too consistent to be incidental — this is a flash
write and the radio is being given time to finish one. Reads get 30 ms and are fine.

A full write is therefore about 55 seconds. Plugmatic reproduces the captured pacing rather
than tuning it down; the time is not worth the class of bug it would risk.

## 7. Safety rules (D14 / I8)

- No bootloader or firmware path appears in this document and none may be implemented. The
  vendor ships a separate firmware-update tool for this radio; it is out of scope, permanently.
- Read-class probing is unrestricted (spec §3.3). Note that the generic
  `dev handshake-sweep` cannot find this radio — its openers are all Baofeng/AnyTone-family
  and this radio ignores them silently. Silence from that sweep says nothing about the cable
  on a radio whose protocol family is not already known.
- Writes are bounds-checked against the §6.3 table: five sections are writable and the other
  five are refused outright.

## 8. Hardware verification log

| Date | Fact | Result |
|---|---|---|
| 2026-08-23 | Transport 115200-8-N-1, DTR+RTS asserted, no flow control | **verified** — `TCSETS`/`TIOCMBIS` in the capture |
| 2026-08-23 | `RDTP` framing, u16le length, `0xFF` terminator | **verified** — 118/118 captured frames parse |
| 2026-08-23 | CRC-16/ARC over `[0..14+len)`, stored little-endian | **verified** — matches 118/118 frames; no other catalogue entry matches |
| 2026-08-23 | Hello sent twice in one write; 32-byte model reply | **verified** — `HA1G -000000000000000000-PCB-01` |
| 2026-08-23 | Section/block read scheme, 1024-byte blocks | **verified** — 10 sections, 50,380 bytes |
| 2026-08-23 | Teardown `cmd=0x6F op=0x00` | **verified** — final frame of the capture |
| 2026-08-23 | A new session needs a pause after the previous one | **verified** — alternating handshake failures without a retry, three clean reads with one |
| 2026-08-23 | The whole protocol, through plugmatic's own stack | **verified** — three `dev dump` runs byte-identical to each other *and* to the sections recovered from the CHIRP capture |
| 2026-08-23 | Firmware on this unit | `v01.01.13.001` (from CHIRP's saved image metadata) |
| 2026-08-23 | Write framing, acknowledgement, section list and pacing | **verified** — from a no-op upload capture; a read either side was byte-identical |
| 2026-08-23 | The whole write path, through plugmatic's own stack | **verified** — `dev writeback` wrote the radio's own image back and the post-write read matched |
| 2026-08-23 | A generated 24-channel plug written and read back | **verified** — `dev writeplug`, post-write image matches what was sent |
