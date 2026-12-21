import pickle,sys,re,statistics as st,collections,json
from tokenizers import Tokenizer
import glob
S=sys.argv[1]
p='/home/danial/Programming/Projects/CSharp/MADTOM/FineTuning/models/gemma-3-1b-it/tokenizer.json'
tk=Tokenizer.from_file(p); T=lambda s: len(tk.encode(s,add_special_tokens=False).ids) if s else 0
C=pickle.load(open(f'{S}/calls_text.pkl','rb'))
def q(a): a=sorted(a); return [a[int(len(a)*p)] for p in (.1,.25,.5,.75,.9)] if a else []
boots=[c for c in C if c['ctx'].get('is_bootstrap') and c['ctx'].get('step_index')==0]
warms=[c for c in C if not c['ctx'].get('is_bootstrap') and c['ctx'].get('step_index')==0]
steps=[c for c in C if c['ctx'].get('step_index',0)>0]
out={}
out['tools_tok']=q([T(c['tools']) for c in boots[:50]])
HDR=re.compile(r'^([A-Z][A-Z &\'()/-]{3,}):', re.M)
STATIC={'YOUR IDENTITY','YOUR VOICE & STYLE','CONVERSATION GUIDELINES','TOOL USE PROTOCOL','COMMUNICATION PROTOCOL','STATEFUL SESSION PROTOCOL'}
st_tok=[];dyn_tok=[];dyn_by=collections.defaultdict(list); hist_tok=[]; hist_lines=[]; line_tok=[]
for c in boots:
    sysm=c['msgs'][0]['text']; idx=[(m.start(),m.group(1)) for m in HDR.finditer(sysm)]
    s=sysm[:idx[0][0]] if idx else sysm; dsum=0
    for i,(a,h) in enumerate(idx):
        b=idx[i+1][0] if i+1<len(idx) else len(sysm); seg=sysm[a:b]
        if h in STATIC or h.startswith('STATEFUL'): s+=seg
        else:
            n=T(seg); dsum+=n; dyn_by[h].append(n)
    st_tok.append(T(s)); dyn_tok.append(dsum)
    if len(c['msgs'])>1:
        u=c['msgs'][1]['text']; hist_tok.append(T(u))
        ls=[l for l in u.splitlines() if l.startswith('[#') or re.match(r'^\[\d',l) or l.startswith('#')]
        hist_lines.append(len(ls))
        for l in ls[:60]: line_tok.append((len(l),T(l)))
out['static_sys_tok']=q(st_tok); out['dyn_snapshot_tok']=q(dyn_tok)
out['dyn_by']={h:(len(v),int(st.median(v))) for h,v in dyn_by.items()}
out['boot_user_tok']=q(hist_tok); out['boot_hist_lines']=q(hist_lines)
if line_tok:
    import numpy as np; A=np.array(line_tok,float); co=np.linalg.lstsq(np.c_[np.ones(len(A)),A[:,0]],A[:,1],rcond=None)[0]
    out['line_tok = a + b*chars']=co.round(3).tolist(); out['line_tok q']=q([t for _,t in line_tok])
# warm composition
dt=[];nt=[];cat=collections.defaultdict(list)
for c in warms:
    u=c['msgs'][0]['text']
    if '[CONTEXT DIFF]' in u:
        d=u.split('[CONTEXT DIFF]',1)[1].split('[NEW MESSAGES]',1)[0]; dt.append(T(d))
        for l in d.strip().splitlines():
            m=re.match(r'• \[([A-Z]+)',l); 
            if m: cat[m.group(1)].append(T(l))
    else: dt.append(0)
    nt.append(T(u.split('[NEW MESSAGES]',1)[1]) if '[NEW MESSAGES]' in u else T(u))
out['warm_diff_tok']=q(dt); out['warm_diff_mean']=round(sum(dt)/len(dt)); out['warm_new_tok']=q(nt); out['warm_new_mean']=round(sum(nt)/len(nt))
out['diff_cat (n, median tok)']={k:(len(v),int(st.median(v))) for k,v in sorted(cat.items(),key=lambda x:-len(x[1]))}
# steps: tool loop growth per step
g=[]
for c in steps:
    last=c['msgs'][-2:]; g.append(sum(T(m['text'])+T(m['tc']) for m in last))
out['step_added_tok']=q(g); out['n']=(len(boots),len(warms),len(steps))
print(json.dumps(out,indent=1,ensure_ascii=False))
pickle.dump({'dt':dt,'nt':nt,'dyn':dyn_tok,'static':st_tok,'stepg':g,'tools':T(boots[0]['tools']),'dyn_by':dict(dyn_by)},open(f'{S}/tokdist.pkl','wb'))
