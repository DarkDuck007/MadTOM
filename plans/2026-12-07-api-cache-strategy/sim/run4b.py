import sys, statistics as st
sys.argv=[sys.argv[0], sys.argv[1]]
import sim
from sim import *
def go(label, mk, **patch):
    saved={k:getattr(sim,k) for k in patch}
    for k,v in patch.items(): setattr(sim,k,v)
    if "LINE_A" in patch:   # re-tokenize messages with the new header cost
        for c,v in sim.MSGS.items():
            sim.MSGS[c]=[(m[0],m[1],max(1,m[2]-int(saved["LINE_A"]-patch["LINE_A"])),m[3]) for m in v]
    sim.SHARED[:]=[("tools",sim.TOOLS_TOK),("static",sim.STATIC_TOK)]
    acc=[run(mk(),"gemini",seed=s,read=.1) for s in (3,4)]
    print(f"{label:46} cost {st.mean(a['cost_per_call'] for a in acc):6.0f} prompt {acc[0]['prompt_per_call']:6.0f}")
    if "LINE_A" in patch:
        for c,v in sim.MSGS.items():
            sim.MSGS[c]=[(m[0],m[1],m[2]+int(saved["LINE_A"]-patch["LINE_A"]),m[3]) for m in v]
    for k,v in saved.items(): setattr(sim,k,v)
    sim.SHARED[:]=[("tools",sim.TOOLS_TOK),("static",sim.STATIC_TOK)]
F=lambda: Stateless("dynlast",16,40); D=lambda: DiffSession("auto",300)
for nm,mk in (("F W40C16",F),("D auto c300",D)):
    go(nm+" explicit shared cache only", mk, EXPLICIT_SHARED=True)
    go(nm+" tools4k + header12 + explicit", mk, TOOLS_TOK=4000, LINE_A=12, EXPLICIT_SHARED=True)
