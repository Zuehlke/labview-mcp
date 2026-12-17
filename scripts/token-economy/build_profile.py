# build_profile.py <main.jsonl> <from-iso-utc> <to-iso-utc>: per agent wall, tool time (union), model time, requests, tokens, top tools
# The client logs a message's tool results only after the WHOLE message was written, so a shell call
# followed by a 20 kB Write in one message looks 60 s long. A call is therefore counted from the LAST
# tool_use of its message: tool time is what the model waited for, the rest is the model writing.
import json,sys,os,glob,collections,datetime
sys.stdout.reconfigure(encoding='utf-8')
main,a,b=sys.argv[1:4]
P=lambda s: datetime.datetime.fromisoformat(s.replace('Z','+00:00'))
a,b=P(a),P(b)
def union(iv):
    t=0;e=None
    for s,f in sorted(iv):
        if e is None or s>e: t+=(f-s).total_seconds(); e=f
        elif f>e: t+=(f-e).total_seconds(); e=f
    return t
def prof(f,detail=True):
    start={};iv=[];per=collections.defaultdict(lambda:[0,0,0,0,0]);us={};T=[];last={};errs=collections.Counter();slow=[]
    think=0
    for l in open(f,encoding='utf-8'):
        try:o=json.loads(l)
        except: continue
        t=o.get('timestamp');m=o.get('message')
        if not t or not isinstance(m,dict): continue
        t=P(t)
        if t<a or t>b: continue
        T.append(t)
        if o['type']=='assistant' and m.get('usage'): us[m['id']]=m['usage']
        if not isinstance(m.get('content'),list): continue
        for c in m['content']:
            if c.get('type')=='tool_use':
                n=c['name'].replace('mcp__labview__','')
                if n in('lvai_check_build_contract',): n+=':'+str(c['input'].get('mode','plan'))
                start[c['id']]=(n,m['id']); last[m['id']]=t; per[n][0]+=1; per[n][2]+=len(json.dumps(c['input']))
            elif c.get('type')=='tool_result' and c.get('tool_use_id') in start:
                n,mid=start.pop(c['tool_use_id']); s=min(last[mid],t); iv.append((s,t)); per[n][1]+=(t-s).total_seconds()
                x=c.get('content'); x=x if isinstance(x,str) else ''.join(y.get('text','') for y in x or [] if isinstance(y,dict))
                per[n][3]+=len(x)
                if c.get('is_error') or '"ok": false' in x[:3000]: per[n][4]+=1
                slow.append(((t-s).total_seconds(),n,s.strftime('%H:%M:%S')))
    if not T: return None
    g=lambda k:sum((u.get(k) or 0) for u in us.values())
    ctx=[(u.get('cache_read_input_tokens')or 0)+(u.get('cache_creation_input_tokens')or 0)+(u.get('input_tokens')or 0) for u in us.values()]
    wall=(max(T)-min(T)).total_seconds(); tool=union(iv)
    return dict(start=min(T),end=max(T),wall=wall,tool=tool,req=len(us),out=g('output_tokens'),cr=g('cache_read_input_tokens'),cw=g('cache_creation_input_tokens'),inp=g('input_tokens'),first=ctx[0],last=ctx[-1],per=per,slow=sorted(slow,reverse=True)[:6])
sub=os.path.join(main[:-6],'subagents')
tot=collections.Counter()
rows=[('ORCHESTRATOR',prof(main))]
for f in glob.glob(os.path.join(sub,'agent-*.jsonl')):
    d=json.load(open(f[:-6]+'.meta.json')).get('description','?'); rows.append((d,prof(f)))
rows=[r for r in rows if r[1]]
rows.sort(key=lambda r:r[1]['start'])
print(f"{'agent':34}{'start':>9}{'wall':>6}{'tool':>6}{'model':>6}{'req':>5}{'out k':>7}{'cread k':>9}{'cwrite k':>9}{'ctx0 k':>7}{'ctxN k':>7}")
for d,p in rows:
    print(f"{d[:33]:34}{p['start'].astimezone().strftime('%H:%M:%S'):>9}{p['wall']/60:6.1f}{p['tool']/60:6.1f}{(p['wall']-p['tool'])/60:6.1f}{p['req']:5}{p['out']/1e3:7.1f}{p['cr']/1e3:9.0f}{p['cw']/1e3:9.0f}{p['first']/1e3:7.0f}{p['last']/1e3:7.0f}")
    for k in('req','out','cr','cw','inp'): tot[k]+=p[k]
print('TOTAL',dict(tot))
allp=collections.defaultdict(lambda:[0,0,0,0,0])
for d,p in rows:
    print('\n--',d); 
    for n,v in sorted(p['per'].items(),key=lambda x:-x[1][1])[:9]: print(f"   {n[:42]:43} n={v[0]:3} {v[1]:6.0f}s in={v[2]/1e3:6.1f}k res={v[3]/1e3:6.1f}k fail={v[4]}")
    print('   slow',[(round(x[0]),x[1],x[2]) for x in p['slow']])
    for n,v in p['per'].items():
        for i in range(5): allp[n][i]+=v[i]
print('\n== ALL TOOLS')
for n,v in sorted(allp.items(),key=lambda x:-x[1][3])[:25]: print(f"   {n[:42]:43} n={v[0]:3} {v[1]:6.0f}s in={v[2]/1e3:6.1f}k res={v[3]/1e3:6.1f}k fail={v[4]}")
