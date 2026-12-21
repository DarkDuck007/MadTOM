import gzip,json,sys,pickle
S=sys.argv[1]; d={}
for line in gzip.open(f'{S}/spool.jsonl.gz','rt'):
    r=json.loads(line)
    if r['caller']!='stream_step' or not r['req'] or not r.get('ctx'): continue
    c=r['ctx']; k=(c.get('session_id'),c.get('turn_index'),c.get('step_index'))
    req=json.loads(r['req']); msgs=[]
    for m in req.get('messages',[]):
        cc=m.get('content')
        if isinstance(cc,list):
            t=''.join(x.get('text','') for x in cc if x.get('type')=='text'); n=sum(1 for x in cc if x.get('type')!='text')
        else: t=cc or ''; n=0
        msgs.append({'role':m.get('role'),'text':t,'nimg':n,'tc':json.dumps(m.get('tool_calls'),ensure_ascii=False) if m.get('tool_calls') else ''})
    d[k]={'ts':r['ts'],'chat':r['chat'],'prompt':r['prompt'],'cached':r['cached'],'out':r['out'],'ctx':c,'msgs':msgs,
          'tools':json.dumps(req.get('tools') or [],ensure_ascii=False)}
pickle.dump(list(d.values()),open(f'{S}/calls_text.pkl','wb')); print(len(d))
