"""Exercise the real offline backend only with synthetic text, without TSF registration."""
import os, subprocess, struct, tempfile, concurrent.futures, time, statistics
from pathlib import Path

def run(_):
    with tempfile.TemporaryDirectory() as d:
        exe=Path(__file__).resolve().parent/'payload/core_private_server.exe'
        env=dict(os.environ,LOCALAPPDATA=d,APPDATA=d)
        p=subprocess.Popen([str(exe),str(Path(d)/'session')],env=env,stdin=subprocess.PIPE,stdout=subprocess.PIPE)
        sid=0
        def send(op,data=b''):
            nonlocal sid
            frame=struct.pack('<4sBBI',b'CIP1',2,op,sid)+data
            p.stdin.write(struct.pack('<I',len(frame))+frame)
            p.stdin.flush()
            n=p.stdout.read(4)
            if len(n)!=4:raise ValueError(('backend stopped',op,p.poll()))
            reply=p.stdout.read(struct.unpack('<I',n)[0])
            if reply[:7]!=b'CIP1\x02\0'+bytes([op]):raise ValueError((op,reply[:20]))
            sid=struct.unpack_from('<I',reply,8)[0]
            return reply
        try:
            send(1)
            if b'130' not in send(12):raise ValueError('unexpected build')
            times=[]
            for cycle in range(20):
                for code,expected in [('nihao','你好'),('zhongguo','中国'),('shuru','输入'),('gongzuo','工作'),('xiexie','谢谢')]:
                    for ch in code:
                        key=struct.pack('<IIBBII',ord(ch),0,195,1,0xffffffff,0)
                        t=time.perf_counter_ns()
                        resp=send(2,key)
                        times.append((time.perf_counter_ns()-t)/1000000)
                    if expected.encode() not in resp:raise ValueError((code,resp[:140]))
                    send(9)
            send(10)
            return times
        finally:
            p.stdin.close()
            p.wait(timeout=10)
            if p.returncode: raise ValueError(('process',p.returncode))
with concurrent.futures.ThreadPoolExecutor(max_workers=5) as pool:
    durations=sorted(sum(pool.map(run,range(5)),[]))
print(len(durations),'keys, median/P95/max ms',statistics.median(durations),durations[int(.95*len(durations))],max(durations))
