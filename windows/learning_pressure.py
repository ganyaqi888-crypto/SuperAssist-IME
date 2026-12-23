"""Exercise live, independent Rime sessions with one shared isolated history."""
import argparse
import concurrent.futures
import struct
import tempfile
import time
import threading
from pathlib import Path
from pressure import Server, sized, stats

def unpack(reply):
    pos = 16
    def read():
        nonlocal pos
        size, = struct.unpack_from('<H', reply, pos)
        pos += size + 2
        return reply[pos-size:pos]
    commit = read().decode()
    if not reply[pos]:
        return commit, '', '', {}
    pos += 1
    raw, pre = read().decode(), read().decode()
    pos += 18
    slots = {}
    for n in range(reply[pos-1]):
        word, meta = read().decode(), read()
        slots[word] = meta[2] if meta.startswith(b'C3') else n
    return commit, raw, pre, slots

def pick(s, code, word, seq):
    for ch in code:
        r = s.command(2, struct.pack('<IIBBII',ord(ch),0,195,1,0xffffffff,0))
    for index, char in enumerate(word):
        _, raw, pre, slots = unpack(r)
        assert raw == code and pre.startswith(word[:index]), (raw,pre)
        assert char in slots and slots[char] < 64, (code,word,slots)
        r = s.command(7, r[12:16]+struct.pack('<I',slots[char]), partial=index==0)
    assert unpack(r)[0] == word
    # This is the TSF post-commit notification, after simulated edit acceptance.
    payload = struct.pack('<I',seq)+sized('')+sized(word)+sized(raw)+sized('')
    frame = struct.pack('<4sBBI',b'CIP1',2,15,s.sid)+payload
    s.p.stdin.write(struct.pack('<I',len(frame))+frame)
    s.p.stdin.flush()
    # FIFO barrier only. Do not wait for the background writer.
    s.command(14)

def run(exe, rounds, seconds):
    if not __debug__:
        raise RuntimeError('Assertions required')
    with tempfile.TemporaryDirectory() as tmp, concurrent.futures.ThreadPoolExecutor(10) as pool:
        servers = []
        samples = [[] for i in range(10)]
        start = time.monotonic()
        try:
            for _ in samples:
                servers.append(Server(exe,tmp))
            def check(i):
                top = servers[i].probe(code,samples[i])
                assert top[:1] == [word],(step,i,word,top)
            for step in range(rounds):
                # Change winner every round. A stale entry cannot pass by accident.
                code = 'chuangkuang'
                word = ('床框','窗框')[step%2]
                author = (step//2+step%2)%10
                pick(servers[author],code,word,step+1)
                check((author+1)%10)
                servers[author].drain()
                list(pool.map(check, [i for i in range(10) if i!=(author+1)%10]))
                if step%100 == 0 or step==rounds-1:
                    print('round',step+1,'elapsed',round(time.monotonic()-start,2),'seconds',flush=True)
                time.sleep(max(0,start+seconds*(step+1)/rounds-time.monotonic()))
            for s in servers:
                s.drain()
        finally:
            for s in servers:
                s.close()
        restored = Server(exe,tmp)
        try:
            assert restored.probe(code,[])[:1]==[word]
        finally:
            restored.close()
        stats([t for series in samples for t in series])
        print('PASS',rounds,'split commits,',9*rounds,'cross-process checks, seconds',time.monotonic()-start)


def contention(exe):
    if not __debug__:
        raise RuntimeError('Assertions required')
    with tempfile.TemporaryDirectory() as tmp:
        servers = []
        barrier = threading.Barrier(10, timeout=50)
        def task(index):
            s = servers[index]
            samples, waits = [], []
            code = 'jinglianlingsui'
            rows = [('nihao','你好'), ('zhongguo','中国'), ('gongzuo','工作'),
                    ('xiexie','谢谢'), ('mingtian','明天'), (code,'精炼灵髓')]
            try:
                barrier.wait()
                for seq in range(1,501):
                    if seq%50 == 0:
                        barrier.wait()
                    for _ in range(2):
                        s.learn(seq,code,'精炼灵髓')
                    if seq%10 == 0:
                        start = time.perf_counter()
                        s.drain()
                        waits.append((time.perf_counter()-start)*1000)
                    for spelling,expected in rows:
                        top = s.probe(spelling,samples)
                        assert expected in top[:5] and (spelling!=code or top[0]==expected), (index,seq,spelling,top[:3])
                s.drain()
                return samples, waits
            except BaseException:
                barrier.abort()
                raise
        try:
            for _ in range(10):
                servers.append(Server(exe,tmp))
            with concurrent.futures.ThreadPoolExecutor(10) as pool:
                jobs=[pool.submit(task,i) for i in range(10)]
                concurrent.futures.wait(jobs)
                for job in jobs:
                    if not isinstance(job.exception(),threading.BrokenBarrierError):
                        job.result()
                runs = [job.result() for job in jobs]
            stats([v for keys,_ in runs for v in keys])
            print('Max queue drain (ms)',max(v for _,waits in runs for v in waits))
            path = Path(tmp)/'SuperAssist-Windows'/'correction-history.tsv'
            assert path.read_bytes()=='jinglianlingsui\t精炼灵髓\t5000\n'.encode()
            print('PASS ten concurrent writers, 10000 confirmations, 5000 unique')
        finally:
            for s in servers:
                s.close()

if __name__=='__main__':
    parser=argparse.ArgumentParser()
    parser.add_argument('--exe',type=Path,required=True)
    parser.add_argument('--rounds',type=int,default=100)
    parser.add_argument('--seconds',type=int,default=0)
    parser.add_argument('--contention',action='store_true')
    opts=parser.parse_args()
    if opts.contention:
        contention(opts.exe)
        raise SystemExit
    run(opts.exe,opts.rounds,opts.seconds)
