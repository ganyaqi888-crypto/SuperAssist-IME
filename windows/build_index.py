"""Generate a compact Pinyin index from licensed word tables. No downloads."""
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
(payload/'installed.desktop').write_bytes(b'1.3.0\n')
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
# Separate the ranking data from the Rime schema. Only compiled, public
# frequency counts are used; local profiles never participate in the build.
import gzip
from itertools import product
from struct import pack
from collections import defaultdict

association = root.parent/'app/src/main/assets/association'
stats = association/'lccc-words-v1.gz'
if hashlib.sha256(stats.read_bytes()).hexdigest()!='60396cbc7f398153fceb2666b8b6a3a568aa0c5aa526357fc400de55c2782fbd':
    raise ValueError('Unrecognized LCCC word counts')
shutil.copyfile(association/'LCCC-LICENSE-and-source.md',payload/'licenses/LCCC.md')
shutil.copyfile(root/'vocabulary/NOTICE.md',payload/'licenses/Glossary.md')
base=set(freq)
reviewed=set()
for file in ('phrases.tsv','reviewed.tsv'):
    for line in (root/'vocabulary'/file).read_text('utf-8-sig').splitlines():
        if not line or line.startswith('#'):continue
        word,code,n=line.split('\t')
        if not re.fullmatch('[一-鿿]{1,8}',word) or len(code.split())!=len(word):continue
        reviewed.add(word)
        freq[word][code]=max(freq[word][code],int(n))
# Character pronunciation, resolved by frequency within the requested initial.
reading={}
for w,variants in freq.items():
    if len(w)==1:
        for code,n in variants.most_common():
            reading.setdefault((w,code[0]),code)
industry=defaultdict(list)
for file in ('original.tsv','labels.tsv'):
    for line in (root/'vocabulary'/file).read_text('utf-8-sig').splitlines():
        if not line or line.startswith('#'):continue
        word,key,_,weight=line.split('\t')
        if not (3<=len(word)==len(key)<=7): raise ValueError(word)
        industry[key].append((word,int(weight)))
        parts=[reading.get(pair) for pair in zip(word,key)]
        if all(parts):
            code=' '.join(parts)
            reviewed.add(word)
            freq[word][code]=max(freq[word][code],int(weight)*320)
# Only infer a pronunciation when every character has a clear dominant reading.
dominant={}
for char,variants in freq.items():
    if len(char)!=1:continue
    best,n=variants.most_common(1)[0]
    if n>=8 and n>=.94*sum(variants.values()):dominant[char]=best
with gzip.open(stats,'rt',encoding='utf8') as f:
    for row in f:
        if row.startswith('#'):continue
        left,right,count,total=row.rstrip().split('\t')
        for word,n in ((left,int(total)),(right,int(count))):
            if n<12 or word in freq or not 2<=len(word)<=5:continue
            if all(c in dominant for c in word):
                freq[word][' '.join(dominant[c] for c in word)]=min(1500,4+n//5)
outgoing=defaultdict(list)
context_count={}
with gzip.open(stats,'rt',encoding='utf8') as f:
    for row in f:
        if row.startswith('#'):continue
        left,right,count,total=row.rstrip().split('\t')
        if left not in freq: continue
        context_count[left]=int(total)
        if right in freq and int(count)>=5:
            outgoing[left].append((right,int(count),int(total)))
names=['</s>','<s>']+sorted(freq)
index={name:i for i,name in enumerate(names)}
if len(names)>2**18:raise ValueError('context id limit')
total=sum(sum(v.values()) for v in freq.values())
denom=sum(context_count.values())
by_code=defaultdict(list)
initials=defaultdict(list)
mixed=defaultdict(list)
evidence=[]
for i,word in enumerate(names):
    weight=sum(freq[word].values()) or 1
    prior=math.log(weight/total)
    talk=math.log((context_count.get(word,0)+1)/denom)
    alpha=.52 if len(word)==1 else .32
    score=prior if word in reviewed else alpha*prior+(1-alpha)*talk
    if word in base and word not in context_count: score=max(score,prior-1.5)
    if i<2:score=-4
    flags=(int(word in base)<<30)|(int(word in reviewed)<<31)
    tokens.extend(pack('<IIhhhh',add(word)|flags,len(pairs)//12,quant(score),quant(score),0,quant(prior)))
    for right,n,all_n in sorted(outgoing[word]):
        j=index[right]
        logp=math.log(n/(all_n+140))
        pairs.extend(pack('<IhhI',j,quant(logp),0,0))
        if len(right)==2 and n>=10:
            evidence.append((((j<<18)|i)<<3)|min(7,max(1,n.bit_length()-3)))
    for code,n in freq[word].items():
        parts=code.split()
        spelling=''.join(parts)
        if len(spelling)>32:continue
        penalty=math.log(n/weight)
        scale=score+penalty+.1*prior
        by_code[spelling].append((scale,i,quant(penalty),len(word)))
        if n<5 or penalty<-.85:continue
        k=''.join(s[0] for s in parts)
        if not re.search('[aeiouv]',k):
            bonus=1.6 if word in reviewed and len(word)>=3 else 0
            initials[k].append((scale+bonus,i,quant(penalty+bonus),0x8000|len(word)))
        if 2<=len(parts)<=5 and (n>=160 or word in reviewed):
            for split in product(*[(s,s[0]) if len(s)>1 and s[0] not in 'aeiouv' else (s,) for s in parts]):
                key=''.join(split)
                if key==spelling or len(key)<=len(parts):continue
                count=sum(x==y for x,y in zip(split,parts))
                mixed[key].append((scale,i,quant(penalty),0x2000|(count<<4)|len(word)))
tokens.extend(pack('<IIhhhh',0,len(pairs)//12,0,0,0,0))
pairs.extend(pack('<IhhI',0,0,0,1))
triples.extend(pack('<IhH',0,0,0))
for code in sorted(by_code.keys()|initials.keys()|mixed.keys()):
    main=sorted(by_code.get(code,()),reverse=True)[:32]
    extra=sorted(initials.get(code,()),reverse=True)[:(64 if len(code)==1 else 28)]
    extra+=sorted(mixed.get(code,()),reverse=True)[:10]
    keys.extend(pack('<IIHH',add(code),len(arcs)//8,len(main),len(extra)))
    for _,i,penalty,flags in main+extra:
        arcs.extend(pack('<IhH',i,penalty,flags))
reserved=(root/'src/smart_pinyin.h').read_text(encoding='utf8').split('reserved[]={')[1].split('};')[0]
latin=set(re.findall(r'"([a-z]+)"',reserved))
for code in sorted(initials.keys()|industry.keys()):
    if len(code)<3 or len(code)>7 or code in latin:continue
    result=sorted(industry.get(code,()),key=lambda x:-x[1])
    if not result and code in initials:
        result=[(names[max(initials[code])[1]],1)]
    for word,priority in result[:3]:
        terms.extend(pack('<III',add(code),add(word),priority))
(root/'context.bin').write_bytes(b''.join(pack('<Q',v) for v in sorted(evidence)))
# Candidate annotations are immutable resources mapped by Windows.
notes={word:[codes.most_common(1)[0][0],''] for word,codes in freq.items() if codes}
for row in (root/'vocabulary/gloss.tsv').read_text('utf-8-sig').splitlines():
    if row.startswith('#') or '\t' not in row:continue
    key,value=row.split('\t',1)
    if key.isascii():key=key.lower()
    notes.setdefault(key,['',''])[1]=value.lstrip('~+')[:90]
data=bytearray()
offsets=[]
for k,(p,g) in sorted(notes.items()):
    offsets.append(len(data))
    data.extend((k+'\0'+p+'\0'+g+'\0').encode())
(root/'notes.bin').write_bytes(pack('<I',len(offsets))+pack('<%dI'%len(offsets),*offsets)+data)
print('bigrams',len(pairs)//12-1,'mixed spellings',len(mixed),'annotations',len(notes))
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
