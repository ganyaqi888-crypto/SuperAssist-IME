"""Usage: python tools/build_continuations.py <directory with the two npm archives>"""
from pathlib import Path
import sys, tarfile, re, json, gzip, struct
root = Path(__file__).resolve().parents[1]
assets = root/'app/src/learning/assets/continuations'
assets.mkdir(parents=True, exist_ok=True)
def archive(name):
    return tarfile.open(Path(sys.argv[1])/(name+'.tgz'), 'r|gz')
with archive("opencc-js-1.0.5") as tar:
    for member in tar:
        if member.name == 'package/LICENSE':
            (assets/'opencc-js-LICENSE.txt').write_bytes(tar.extractfile(member).read())
        if member.name.endswith('/esm-lib/dict/TSCharacters.js'):
            pairs = tar.extractfile(member).read().decode().split('"')[1].split('|')
            table = str.maketrans({a:b for a,b,*_ in map(str.split,pairs) if len(a)==1})
lookup = {}
valid = re.compile('[一-鿿]{4,18}')
stop = re.compile('[，。！？；、：,.!?;:\n]')
poems = 0
with archive("chinese-poetry-2.0.1") as tar:
    for m in tar:
        if m.name == 'package/LICENSE':
            (assets/'chinese-poetry-LICENSE.txt').write_bytes(tar.extractfile(m).read())
        if not re.fullmatch(r'package/dist/(quantangshi/poet\.(song|tang)\.\d+|songci/ci\.song\.\d+|(?:shijing|chuci|lunyu|caocaoshiji|yuanqu|nalanxingde|mengxue)/[^/]+)\.json',m.name):
            continue
        data = json.load(tar.extractfile(m))
        for poem in data if isinstance(data,list) else [data]:
            if not isinstance(poem,dict): continue
            rows = poem.get('paragraphs') or poem.get('content')
            if not isinstance(rows,list) or not all(isinstance(x,str) for x in rows): continue
            parts = [s for s in stop.split(''.join(rows).translate(table).translate(str.maketrans('','','“”「」『』 '))) if s]
            poems += 1
            for a,b in zip(parts,parts[1:]):
                if valid.fullmatch(a) and valid.fullmatch(b) and a != b:
                    if a in lookup and lookup[a]!=b: lookup[a] = None
                    else: lookup[a] = b
for line in (root/'tools/continuations.txt').read_text('utf-8').splitlines():
    items=line.strip().split('|')
    for a,b in zip(items, items[1:]):
        assert 2<=len(a)<=18 and a and b
        lookup[a]=b
pages = [[] for _ in range(2048)]
for a,b in lookup.items():
    if b:
        pages[(31*ord(a[-2])+ord(a[-1]))%len(pages)].append(a+'\t'+b+'\n')
with (assets/'lines.cidx').open('wb') as out:
    out.write(b'CYL1'+bytes(4*(len(pages)+1)))
    offsets=[]
    for page in pages:
        offsets.append(out.tell())
        out.write(gzip.compress(('\n'+''.join(sorted(page))).encode(),compresslevel=3,mtime=0))
    offsets.append(out.tell())
    out.seek(4)
    out.write(struct.pack('>'+str(len(offsets))+'I',*offsets))
print(poems, 'records',sum(map(len,pages)), 'continuations',offsets[-1],'bytes')
