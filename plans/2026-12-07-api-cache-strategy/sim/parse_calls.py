import gzip,re,sys,statistics as st,collections,datetime
S=sys.argv[1]
pat=re.compile(r'^(\S+) .*LLM call chat=(-?\d+) turn=(\d+) step=(\d+) boot=(\d) in=(\d+) cached=(\d+) out=(\d+) total=(\d+) ms=(\d+) tools=(\d+)')
rows=[]
for line in gzip.open(f'{S}/calls.log.gz','rt',errors='replace'):
    m=pat.match(line)
    if not m: continue
    ts=datetime.datetime.fromisoformat(m[1]).timestamp()
    rows.append((ts,int(m[2]),int(m[3]),int(m[4]),int(m[5]),int(m[6]),int(m[7]),int(m[8]),int(m[9]),int(m[10]),int(m[11])))
import pickle; pickle.dump(rows,open(f'{S}/calls.pkl','wb'))
print('calls',len(rows),'span',datetime.datetime.fromtimestamp(rows[0][0]),'->',datetime.datetime.fromtimestamp(rows[-1][0]))
z=[r for r in rows if r[5]==0]; print('zero-in calls',len(z))
v=[r for r in rows if r[5]>0]
def q(a,ps=(10,25,50,75,90,99)):
    a=sorted(a); return {p:a[min(len(a)-1,int(len(a)*p/100))] for p in ps}
for name,sel in [('boot',lambda r:r[4]==1),('warm step0',lambda r:r[4]==0 and r[3]==0),('step>0',lambda r:r[3]>0)]:
    s=[r for r in v if sel(r)]
    if not s: continue
    tin=sum(r[5] for r in s); tc=sum(r[6] for r in s)
    print(f'{name:11} n={len(s):6} in q={q([r[5] for r in s])} cachedshare={tc/tin:.3f} out med={st.median([r[7] for r in s])}')
# is 'in' total prompt or uncached? check cached<=in
print('cached>in count',sum(1 for r in v if r[6]>r[5]))
# by date
by=collections.Counter(datetime.datetime.fromtimestamp(r[0]).date() for r in v)
print(sorted(by.items())[:3], '...', sorted(by.items())[-3:], 'days',len(by))
chats=collections.Counter(r[1] for r in v); print('chats',len(chats),'groups',sum(1 for c in chats if c<0), 'top',chats.most_common(8))
# steps per turn
turns=collections.defaultdict(int)
for r in v: turns[(r[1],r[2],r[4])]=max(turns[(r[1],r[2],r[4])],r[3]+1)
print('turn-steps dist',collections.Counter(turns.values()).most_common(8))
