#!/usr/bin/env python3
"""Turn a USBPcap capture of MCP-D75 into the TH-D75A session it represents.

The generic extractor prints the bulk byte stream; this understands the radio's
own framing on top of it -- the line-oriented commands, the `R`/`W` block
transfers with their acknowledgements, and the address runs each direction
actually touches. That last part is the point: which addresses the vendor tool
is willing to *write* is the fact that decides what plugmatic may write.
"""
import argparse, sys, collections
from pathlib import Path
sys.path.insert(0, str(Path(__file__).parent))
import usbpcap_extract as ux


def frames(path, device=None):
    return ux.bulk_stream(path, device)


def parse(stream):
    """Walk the byte stream as the radio's framing, not as packets."""
    # Reassemble each direction into a stream with timestamps kept per chunk.
    events = []
    buf = {'TX': bytearray(), 'RX': bytearray()}
    times = {'TX': [], 'RX': []}
    for ts, _dev, direction, payload in stream:
        buf[direction] += payload
        times[direction] += [ts] * len(payload)

    def take(d, n):
        if len(buf[d]) < n:
            return None
        out = bytes(buf[d][:n]); del buf[d][:n]
        t = times[d][0]; del times[d][:n]
        return t, out

    # The radio has two personalities and the framing differs between them, so the
    # walk has to know which one it is in. Before `0M PROGRAM` everything is a
    # CR-terminated ASCII line -- and `RT 260824113303` starts with the same byte as
    # a block-read opcode, which silently turns the whole parse into rubbish if the
    # mode is not tracked.
    clone = False

    # The host drives, so walk the TX stream and consume the matching RX.
    while buf['TX']:
        b = buf['TX'][0]
        if clone and b == 0x52:                        # 'R' addr[3] len[1]
            got = take('TX', 5)
            if not got: break
            ts, req = got
            addr = int.from_bytes(req[1:4], 'big')
            ln = req[4] or 256
            hdr = take('RX', 5)
            data = take('RX', ln) if hdr else None
            events.append(('READ', ts, addr, ln, data[1] if data else b''))
            take('TX', 1); take('RX', 1)               # the ack pair
        elif clone and b == 0x57:                      # 'W' addr[3] len[1] data
            got = take('TX', 5)
            if not got: break
            ts, req = got
            addr = int.from_bytes(req[1:4], 'big')
            ln = req[4] or 256
            payload = take('TX', ln)
            ack = take('RX', 1)
            events.append(('WRITE', ts, addr, ln,
                           payload[1] if payload else b'',
                           ack[1] if ack else b''))
        elif clone and b == 0x06:
            got = take('TX', 1); take('RX', 1)
            events.append(('ACK', got[0], None, None, b''))
        else:                                          # a CR-terminated line
            nl = buf['TX'].find(b'\r')
            if nl < 0: break
            ts, line = take('TX', nl + 1)
            reply = b''
            rnl = buf['RX'].find(b'\r')
            if rnl >= 0:
                reply = take('RX', rnl + 1)[1]
            elif len(buf['RX']) == 1:
                reply = take('RX', 1)[1]
            events.append(('LINE', ts, line, reply, b''))
            if line.startswith(b'0M PROGRAM'):
                clone = True
    return events


def runs(addrs_lens):
    """Collapse (addr, len) pairs into contiguous runs."""
    out = []
    for a, l in sorted(addrs_lens):
        if out and a == out[-1][1]:
            out[-1][1] = a + l
        else:
            out.append([a, a + l])
    return out


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('capture')
    ap.add_argument('--device', type=int)
    ap.add_argument('--frames', action='store_true', help='list every frame')
    args = ap.parse_args()

    ev = parse(frames(args.capture, args.device))

    print('=== line-oriented commands ===')
    for e in ev:
        if e[0] == 'LINE':
            print(f'  {e[1]:9.3f}ms  {bytes(e[2])!r:24} -> {bytes(e[3])!r}')

    reads = [(e[2], e[3]) for e in ev if e[0] == 'READ']
    writes = [(e[2], e[3]) for e in ev if e[0] == 'WRITE']
    print(f'\n=== {len(reads)} reads, {len(writes)} writes ===')

    for label, items in (('READ', reads), ('WRITE', writes)):
        if not items: continue
        r = runs(items)
        total = sum(b - a for a, b in r)
        print(f'\n{label}: {len(items)} frames, {len(r)} contiguous runs, {total} bytes total')
        print(f'  block sizes: {sorted(collections.Counter(l for _, l in items).items())}')
        for a, b in r[:40]:
            print(f'    0x{a:06X} - 0x{b:06X}   ({b-a} bytes)')
        if len(r) > 40:
            print(f'    ... {len(r)-40} more runs')

    acks = collections.Counter(bytes(e[5]) for e in ev if e[0] == 'WRITE')
    if acks:
        print(f'\n=== write acknowledgements ===\n  {dict(acks)}')

    if args.frames:
        print('\n=== frames ===')
        for e in ev:
            if e[0] in ('READ', 'WRITE'):
                print(f'  {e[1]:9.3f}ms {e[0]:5} 0x{e[2]:06X} len {e[3]:3}'
                      + (f' ack {bytes(e[5]).hex()}' if e[0] == 'WRITE' else ''))
            elif e[0] == 'LINE':
                print(f'  {e[1]:9.3f}ms LINE  {bytes(e[2])!r} -> {bytes(e[3])!r}')


if __name__ == '__main__':
    main()
