"""Generate a compact dictionary-only model from the AOSP base. No downloads."""
import collections
import hashlib
import math
from pathlib import Path
import re
import struct
import sys
import shutil
import subprocess
import tempfile

root = Path(__file__).resolve().parent
payload = root / 'payload'
tools = Path(sys.argv[1]).resolve()
for name, pin in [('rime_deployer.exe','c7fe5e0de98f9989c493c35c8ea11c22cef0c0843990a5129f7f4578dac30108'),
                  ('rime.dll','61f5793a3dffd532b06cd9aef4db0314c4abcbf75d007e4b4da813bd910c7e62')]:
    if hashlib.sha256((tools/name).read_bytes()).hexdigest()!=pin:
        raise ValueError('Use the official librime 1.18.0 MSVC x64 distribution')
payload.mkdir()
out=payload/'core/rime-data/build'
out.mkdir(parents=True)
shutil.copyfile(tools/'rime.dll',payload/'core/rime.dll')
shutil.copytree(root/'licenses',payload/'licenses')
with tempfile.TemporaryDirectory() as temp:
    tmp=Path(temp)
    (tmp/'user').mkdir()
    (tmp/'build').mkdir()
    shutil.copytree(root/'data',tmp/'schema')
    subprocess.run([str(tools/'rime_deployer.exe'),'--build','user','schema','build'],cwd=tmp,check=True)
    for name in ('default.yaml','superassist_pinyin_5.schema.yaml','pinyin_simp.prism.bin','pinyin_simp.reverse.bin','pinyin_simp.table.bin'):
        shutil.copyfile(tmp/'build'/name, out/name)
        print(name,hashlib.sha256((out/name).read_bytes()).hexdigest())
(payload/'licenses/LICENSE.txt').write_bytes((root.parent/'LICENSE').read_bytes())
(payload/'licenses/NOTICE.md').write_bytes((root/'NOTICE.md').read_bytes())
(payload/'installed.desktop').write_bytes(b'1.2.0\n')
freq = collections.defaultdict(collections.Counter)
for row in (root/'data/pinyin_simp.dict.yaml').read_text(encoding='utf8').splitlines():
    parts = row.split('\t')
    if len(parts)!=3: continue
    word,code,n = parts
    if not re.fullmatch('[一-鿿]{1,8}',word) or not re.fullmatch('[a-z ]+',code) or not n.isdecimal(): continue
    if len(code.split())==len(word):
        freq[word][code] += int(n)+1
if len(freq)<30000: raise ValueError(len(freq))
strings = bytearray()
def add(text):
    at = len(strings)
    strings.extend(text.encode()+b'\0')
    return at
def quant(x):
    return max(-32768,min(32767,round(1024*x)))
tokens, pairs, triples, keys, arcs, terms = [bytearray() for _ in range(6)]
# All probabilities come from the base dictionary. No training history or bundled N-grams.
names = ['</s>','<s>']+sorted(freq)
total = sum(sum(v.values()) for v in freq.values())
by_code = collections.defaultdict(list)
initials = collections.defaultdict(list)
for i,word in enumerate(names):
    weight = sum(freq[word].values()) or 1
    prior = quant(math.log(weight/total))
    tokens.extend(struct.pack('<IIhhhh',add(word)|(1<<30),int(i>1),prior,prior,0,prior))
    for code,n in freq[word].items():
        spelling = code.replace(' ','')
        if len(spelling)>32: continue
        penalty = quant(math.log(n/weight))
        by_code[spelling].append((n,i,penalty,len(word)))
        if 2<=len(word)<=5:
            k = ''.join(s[0] for s in code.split())
            initials[k].append((n,i,penalty,0x8000|len(word)))
tokens.extend(struct.pack('<IIhhhh',0,1,0,0,0,0))
# Keep one terminal transition and the format's end sentinels.
pairs.extend(struct.pack('<IhhIIhhI',0,0,0,0,0,0,0,1))
triples.extend(struct.pack('<IhH',0,0,0))
for code in sorted(by_code.keys() | initials.keys()):
    main=sorted(by_code[code], reverse=True)[:32]
    extra=sorted(initials[code], reverse=True)[:16]
    keys.extend(struct.pack('<IIHH',add(code),len(arcs)//8,len(main),len(extra)))
    for _,i,penalty,flags in main+extra:
        arcs.extend(struct.pack('<IhH',i,penalty,flags))
# Select common three-to-five syllable entries algorithmically.
reserved = (root/'src/smart_pinyin.h').read_text(encoding='utf8').split('reserved[]={')[1].split('};')[0]
latin = set(re.findall(r'"([a-z]+)"',reserved))
for code in sorted(initials):
    if len(code)<3 or len(code)>5 or code in latin: continue
    if re.search('[aeiouv]',code): continue
    terms.extend(struct.pack('<III',add(code),add(names[max(initials[code])[1]]),1))
blocks = (tokens,pairs,triples,keys,arcs,terms,strings)
data = b'CYSM25M1'+struct.pack('<7I',*map(len,blocks))+b''.join(blocks)
(payload/'SuperAssist.Smart.1127.bin').write_bytes(data)
digest=hashlib.sha256(data).digest()
(root/'src/smart_digest.h').write_text("""#pragma once
namespace superassist::recovery::smart {
inline constexpr wchar_t modelFile[]=L"SuperAssist.Smart.1127.bin";
inline constexpr unsigned modelSize=%d;
inline constexpr unsigned char modelSha[32]={%s};
}
"""%(len(data),','.join(map(str,digest))),encoding='ascii')
print('Indexed',len(freq),'entries, model SHA256',digest.hex())
