import sys, pickle, statistics as st
sys.argv=[sys.argv[0], sys.argv[1]]
import sim
from sim import *
STRATS = {
 "B oai as impl C16":      lambda: Stateless("oai_impl", 16),
 "C oai fixed C16":        lambda: Stateless("oai_fixed", 16),
 "D diff auto c300":       lambda: DiffSession("auto", 300),
 "D diff auto c300 +850":  lambda: DiffSession("auto", 300, extra=850),
 "F dynlast W40 C8":       lambda: Stateless("dynlast", 8, 40),
 "F dynlast W40 C16":      lambda: Stateless("dynlast", 16, 40),
 "F dynlast W40 C40":      lambda: Stateless("dynlast", 40, 40),
 "F dynlast W30 C30":      lambda: Stateless("dynlast", 30, 30),
 "F dynlast W60 C30":      lambda: Stateless("dynlast", 30, 60),
}
res={}
for prov, read in (("gemini",.1),("gemini",.25),("openai",.1),("anthropic",.1)):
    print(f"\n== {prov} read={read}")
    for name,mk in STRATS.items():
        acc=[run(mk(),prov,seed=sd,read=read) for sd in (3,4,5)]
        r=acc[0]; cost=st.mean(a['cost_per_call'] for a in acc); sd=st.pstdev(a['cost_per_call'] for a in acc)
        res[(prov,read,name)]=dict(r,cost_per_call=cost,sd=sd); a=r['attr']
        print(f"{name:22} prompt {r['prompt_per_call']:6.0f} cached {r['cached_share']:.3f} cost {cost:6.0f}±{sd:3.0f} | "+" ".join(f"{k}:{a.get(k,0):4.0f}" for k in ("tools","static","chat1","history","dynamic","delta","steps")))
print("out tokens/call", r['out_per_call'])
pickle.dump(res,open(f"{S}/res3.pkl","wb"))
