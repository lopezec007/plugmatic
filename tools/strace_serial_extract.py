#!/usr/bin/env python3
"""Pull one serial device's traffic out of an `strace -xx -yy` log.

Written for the radio bring-up rig on this machine: `strace -f -tt -yy -xx
-s 65536 -e trace=read,write,ioctl`. `-yy` annotates each fd with its path and
`-xx` hex-encodes that path too, so the device name never appears as text and a
plain grep for "ttyACM0" finds nothing. File descriptors are also recycled --
Python's own imports use fd 3 heavily -- so filtering by number alone mixes
module loads into the wire log.

Prints, in time order: TCSETS baud changes, DTR/RTS ioctls, and every read/write
on the matching device as hex.
"""
import re, sys, argparse

CALL = re.compile(
    r'^(?P<pid>\d+)\s+(?P<time>[\d:.]+)\s+'
    r'(?P<call>read|write|ioctl)\('
    r'(?P<fd>\d+)<(?P<path>[^<>]*)'
)

def unhex_path(p):
    """`-xx` renders the path as \\xNN escapes; anything else comes back as-is."""
    try:
        return bytes(int(h, 16) for h in re.findall(r'\\x([0-9a-fA-F]{2})', p)).decode('utf-8', 'replace')
    except ValueError:
        return p

def unhex_data(s):
    return bytes(int(h, 16) for h in re.findall(r'\\x([0-9a-fA-F]{2})', s))

def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('trace')
    ap.add_argument('--device', default='ttyACM0')
    ap.add_argument('--max-bytes', type=int, default=64,
                    help='hex bytes shown per transfer (0 = all)')
    args = ap.parse_args()

    for line in open(args.trace, errors='replace'):
        m = CALL.match(line)
        if not m:
            continue
        if args.device not in unhex_path(m.group('path')):
            continue
        t, call = m.group('time'), m.group('call')

        if call == 'ioctl':
            if 'TCSETS' in line:
                baud = re.search(r'c_cflag=(B\d+)', line)
                print(f'{t} IOCTL TCSETS {baud.group(1) if baud else "?"}')
            elif 'TIOCM' in line:
                op = re.search(r'(TIOCMBIS|TIOCMBIC|TIOCMGET|TIOCMSET)', line)
                bits = re.search(r'\[([^\]]*)\]', line)
                print(f'{t} IOCTL {op.group(1) if op else "?"} {bits.group(1) if bits else ""}')
            continue

        # The data argument is the second one; take everything between the
        # quotes that follow the fd annotation.
        q = re.search(r'>, "(.*)", \d+\)\s*=\s*(-?\d+)', line, re.S)
        if not q:
            continue
        data, ret = unhex_data(q.group(1)), int(q.group(2))
        if ret <= 0:
            continue
        data = data[:ret]
        shown = data if args.max_bytes == 0 else data[:args.max_bytes]
        tail = '' if len(shown) == len(data) else f' ...(+{len(data)-len(shown)})'
        print(f'{t} {call.upper():5} {len(data):5}  {shown.hex()}{tail}')

if __name__ == '__main__':
    main()
