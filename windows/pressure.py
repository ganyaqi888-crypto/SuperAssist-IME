"""Probe the actual server. Run with --suite FILE for a local, tab-separated reference set."""
import os, struct, tempfile, subprocess, time, statistics, concurrent.futures, argparse, uuid
from pathlib import Path

def sized(s):
    b=s.encode()
    return struct.pack('<H',len(b))+b
class Server:
    def __init__(self,exe,profile):
        self.p=subprocess.Popen([str(exe),str(Path(profile)/uuid.uuid4().hex)],stdin=subprocess.PIPE,stdout=subprocess.PIPE,env=dict(os.environ,LOCALAPPDATA=profile,APPDATA=profile))
        self.sid=0
        try:
            self.command(1)
            self.command(12)
        except BaseException:
            self.close()
            raise
    def command(self,op,data=b'',partial=False):
        frame=struct.pack('<4sBBI',b'CIP1',2,op,self.sid)+data
        self.p.stdin.write(struct.pack('<I',len(frame))+frame)
        self.p.stdin.flush()
        length=self.p.stdout.read(4)
        if len(length)!=4: raise RuntimeError(('server stopped',op,self.p.poll()))
        reply=self.p.stdout.read(struct.unpack('<I',length)[0])
        if reply[:7]!=b'CIP1\x02'+bytes([7 if partial else 0,op]): raise RuntimeError((op,reply[:20]))
        self.sid=struct.unpack_from('<I',reply,8)[0]
        return reply
    def learn(self,seq,code,word):
        return self.command(13,struct.pack('<I',seq)+sized('')+sized(word)+sized(code)+sized(code))
    def drain(self):
        end=time.monotonic()+12
        while not self.command(14)[7]:
            if time.monotonic()>end: raise TimeoutError('history not drained')
            time.sleep(.025)
    def close(self):
        self.p.stdin.close()
        if self.p.wait(timeout=10): raise RuntimeError('backend process failed')
    def probe(self,code,times):
        for ch in code:
            data=struct.pack('<IIBBII',ord(ch),0,195,1,0xffffffff,0)
            start=time.perf_counter_ns()
            reply=self.command(2,data)
            times.append((time.perf_counter_ns()-start)/1e6)
        self.command(9)
        pos=19
        def read():
            nonlocal pos
            length=struct.unpack_from('<H',reply,pos)[0]
            pos+=2
            value=reply[pos:pos+length]
            pos+=length
            return value
        if reply[18]!=1:return []
        read();read();pos+=18
        candidates=[]
        for _ in range(reply[pos-1]):
            candidates.append(read().decode())
            read()
        return candidates

def exercise(exe,rows,cycles=1):
    times=[]
    with tempfile.TemporaryDirectory() as d:
        srv=Server(exe,d)
        try:
            for _ in range(cycles):
                result=[]
                for group,ident,code,word in rows:
                    candidates=srv.probe(code,times)
                    if not candidates: raise ValueError(('no candidates',ident,code))
                    if cycles>1 and word not in candidates[:5]:raise AssertionError((code,candidates))
                    result.append((group,ident,code,word,candidates[0],str(int(word in candidates[:5]))))
        finally:srv.close()
    return result,times

def stats(t):
    t.sort()
    print(len(t),'keys; median, P95, P99, max ms:',*(round(t[int((len(t)-1)*q)],4) for q in (.5,.95,.99,1)))

def check_history(exe):
    code,word='jinglianlingsui','精炼灵髓'
    with tempfile.TemporaryDirectory() as d:
        directory=Path(d)/'SuperAssist-Windows'
        def write(i):
            s=Server(exe,d)
            try:
                for j in range(1,51):
                    s.learn(j,code,word)
                    s.learn(j,code,word)
                s.drain()
            finally:s.close()
        with concurrent.futures.ThreadPoolExecutor(max_workers=5) as pool:
            list(pool.map(write,range(5)))
        files=list(directory.glob('*.tsv'))
        history={f:f.read_bytes() for f in files}
        assert history[directory/'correction-history.tsv']==f'{code}\t{word}\t250\n'.encode()
        assert history[directory/'confirmed-phrases.tsv']==f'{code}\t{word}\n'.encode()
        s=Server(exe,d)
        try:
            s.learn(1,'yanzhengma','验证码')
            s.learn(2,'shurufa','123456')
            s.drain()
            assert history=={f:f.read_bytes() for f in directory.glob('*.tsv')}
            for typed in [code,code[:-2]+'i']:
                top=s.probe(typed,[])
                assert top[0]==word,(typed,top)
        finally:s.close()
        (directory/'input-features.ini').write_text('learning=0\n')
        s=Server(exe,d)
        try:
            s.learn(1,code,word)
            s.drain()
        finally:s.close()
        assert history=={f:f.read_bytes() for f in directory.glob('*.tsv')}
        print('500 confirmations, duplicate sequence protection, restart, omission and learning-off passed')
if __name__=='__main__':
    parser=argparse.ArgumentParser()
    parser.add_argument('--suite',type=Path)
    parser.add_argument('--output',type=Path)
    parser.add_argument('--exe',type=Path,default=Path(__file__).resolve().parent/'payload/core_private_server.exe')
    parser.add_argument('--cycles',type=int,default=100)
    opts=parser.parse_args()
    if opts.cycles<1:parser.error("cycles must be positive")
    if opts.suite:
        rows=[line.split('\t') for line in opts.suite.read_text('utf-8-sig').splitlines() if line.strip()]
        result,t=exercise(opts.exe,rows)
        print('first',sum(v[3]==v[4] for v in result),'top5',sum(int(v[5]) for v in result),'of',len(rows))
        if opts.output: opts.output.write_text(''.join('\t'.join(v)+'\n' for v in result),encoding='utf8')
        stats(t)
    else:
        rows=[('basic','test',code,word) for code,word in [('nihao','你好'),('zhongguo','中国'),('shuru','输入'),('gongzuo','工作'),('xiexie','谢谢'),('zaijian','再见'),('mingtian','明天')]]
        with concurrent.futures.ThreadPoolExecutor(max_workers=5) as pool:
            runs=list(pool.map(lambda _:exercise(opts.exe,rows,opts.cycles),range(5)))
        assert all(r[-1]=='1' for run,_ in runs for r in run)
        stats([v for _,t in runs for v in t])
        check_history(opts.exe)
