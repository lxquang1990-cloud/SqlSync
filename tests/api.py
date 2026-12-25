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

# COLLECT=<file>: ghi lại mọi thông điệp server trả về (dùng để kiểm tra bản dịch, xem i18n_check.js)
import os
if os.environ.get("COLLECT"):
    _load = json.load
    def _walk(o, k=""):
        if isinstance(o, dict):
            for a, b in o.items(): yield from _walk(b, a)
        elif isinstance(o, list):
            for x in o: yield from _walk(x, k)
        elif isinstance(o, str) and k in ("message", "error", "details", "warnings", "log", "reason", "before", "now"): yield o
    def _spy(f, *a, **kw):
        r = _load(f, *a, **kw)
        with open(os.environ["COLLECT"], "a") as w:
            for x in _walk(r): w.write(json.dumps(x, ensure_ascii=False) + "\n")
        return r
    json.load = _spy
