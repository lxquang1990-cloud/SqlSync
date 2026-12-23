import json, sys, time, urllib.request
B="http://localhost:5080"
SRC={"server":"localhost,14331","database":"SalesSrc","auth":"sql","user":"sa","password":"Str0ng!Pass"}
TGT={"server":"localhost,14332","database":"SalesTgt","auth":"sql","user":"sa","password":"Str0ng!Pass"}
def post(p, body):
    r=urllib.request.Request(B+p, data=json.dumps(body).encode(), headers={"Content-Type":"application/json"})
    try: return json.load(urllib.request.urlopen(r))
    except urllib.error.HTTPError as e: print(e.read().decode()); raise
def get(p): return json.load(urllib.request.urlopen(B+p))
def wait(jid):
    n=0
    while True:
        j=get(f"/api/jobs/{jid}?log={n}"); n=j["logCount"]
        for l in j["log"]: print("   ", l)
        if j["status"]!="running":
            if j["status"]!="done": print("JOB", j["status"], j["error"]); 
            return j
        time.sleep(0.5)

def spec(c, kind="db", path=None): return {"kind":kind,"conn":c,"path":path}
def quiet(jid):
    while True:
        j=get(f"/api/jobs/{jid}?log=99999")
        if j["status"]!="running":
            if j["status"]!="done": raise Exception("JOB "+j["status"]+": "+str(j["error"]))
            return j["result"]
        time.sleep(0.3)
