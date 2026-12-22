"""Check real engine paging, selection and cancellation in disposable profiles."""
from pathlib import Path
import argparse
import concurrent.futures
import struct
import tempfile
from pressure import Server

RANK = struct.pack('<BBII', 195, 1, 0xffffffff, 0)

def page(reply):
    assert reply[7] and reply[18]
    p = 19
    def field():
        nonlocal p
        n, = struct.unpack_from('<H', reply, p)
        p += n+2
        return reply[p-n:p]
    field()
    field()
    _, number, _, _, more, count = struct.unpack_from('<IIIIBB', reply, p)
    p += 18
    items = []
    for i in range(count):
        text, comment = field(), field()
        items.append((text.decode(), comment[2] if comment.startswith(b'C3') and len(comment)==4 else i))
    return number, more, items

def test(args):
    path, count = args
    with tempfile.TemporaryDirectory() as tmp:
        server = Server(path, tmp)
        try:
            for turn in range(count):
                for ch in 'lu':
                    first = server.command(2, struct.pack('<II', ord(ch), 0)+RANK)
                n, more, choices = page(first)
                assert n == 0 and more and '卢' in [x[0] for x in choices[:9]], choices
                second = server.command(5)
                n, more, others = page(second)
                assert n == 1 and more and choices != others
                back = server.command(6, RANK)
                assert page(back)[0] == 0 and page(back)[2] == choices
                if turn % 3 == 0:
                    server.command(9)
                    continue
                if turn % 3 == 1:
                    reply = server.command(5)
                    label, slot = page(reply)[2][turn % 9]
                else:
                    reply = back
                    label, slot = next(x for x in choices if x[0]=='卢')
                selected = server.command(7, reply[12:16]+struct.pack('<I', slot))
                size, = struct.unpack_from('<H', selected, 16)
                assert selected[18:18+size].decode() == label
        finally:
            server.close()
    return count

if __name__=='__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('server', type=Path)
    parser.add_argument('--rounds',type=int,default=600)
    opts = parser.parse_args()
    with concurrent.futures.ThreadPoolExecutor(max_workers=5) as pool:
        print(sum(pool.map(test,[(opts.server.resolve(),opts.rounds)]*5)), 'paging cycles passed')
