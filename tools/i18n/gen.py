import re,sys,json,os
HERE=os.path.dirname(os.path.abspath(__file__)); ROOT=os.path.abspath(os.path.join(HERE,'..','..'))
# Použitie: python3 tools/i18n/gen.py  – z riadkov rows*.py vygeneruje wwwroot/lang/*.js (kľúč = slovenský text)
sys.path.insert(0,HERE)
from rows1 import R1
from rows2 import R2
from rows3 import R3
from rows4 import R4
rows=R1+R2+R3+R4
langs=['cs','en','pl','hu','de']
seen={}
for r in rows:
    assert len(r)==6,r[0]
    seen.setdefault(r[0],r)
def js(s): return json.dumps(s,ensure_ascii=False)
for i,l in enumerate(langs,1):
    out="'use strict';\n/* [ZMENA 0.6.0 JAZYKY] Preklad rozhrania: %s. Kľúč = slovenský zdrojový text. © 2026 VIAIMAGIA.COM & Claude */\nI18N.add('%s', {\n"%(l,l)
    for sk,r in seen.items():
        if r[i]==sk: continue
        out+="  %s: %s,\n"%(js(sk),js(r[i]))
    out+="});\n"
    open(os.path.join(ROOT,'src/StudySender.Host/wwwroot/lang/%s.js'%l),'w',encoding='utf-8').write(out)
print(len(seen))
# pokrytie
src=''
for f in ['app.js','admin.js']: src+=open(os.path.join(ROOT,'src/StudySender.Host/wwwroot',f),encoding='utf-8').read()
miss=[]
for line in []:
    f,t=line.rstrip('\n').split('\t',1)
    if '${' in t or t in seen: continue
    if re.search(r"[ÁÄČĎÉÍĹĽŇÓÔŔŠŤÚÝŽáäčďéíĺľňóôŕšťúýž]",t) or (' ' in t and t[0].isupper()): miss.append(t)
print(len(miss)); print("\n".join(m[:100] for m in miss))
