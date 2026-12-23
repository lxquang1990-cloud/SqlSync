from api import *
import sys
quiet = lambda jid: wait_q(jid)
def wait_q(jid):
    while True:
        j=get(f"/api/jobs/{jid}?log=99999")
        if j["status"]!="running":
            if j["status"]!="done": print("JOB", j["status"], j["error"]); sys.exit(1)
            return j
        time.sleep(0.3)
opts=json.loads(sys.argv[1]) if len(sys.argv)>1 else {}
import os
if os.environ.get("SWAP"): SRC,TGT=TGT,SRC
r=quiet(post("/api/schema/compare", {"source":spec(SRC),"target":spec(TGT),"options":opts})["jobId"])["result"]
print("schema diff:", sum(i["status"]!="Identical" for i in r["items"]))
s=post("/api/schema/script", {"compareId":r["compareId"],"ids":None})
quiet(post("/api/execute", {"file":s["file"],"compareId":r["compareId"],"useTransaction":True})["jobId"])
r=quiet(post("/api/schema/compare", {"source":spec(SRC),"target":spec(TGT),"options":opts})["jobId"])["result"]
left=[(i["name"],i["status"],i["details"]) for i in r["items"] if i["status"]!="Identical"]
print("schema after:", left or "IDENTICAL")
r=quiet(post("/api/data/compare", {"source":spec(SRC),"target":spec(TGT),"options":{}})["jobId"])["result"]
print("data diff:", [(t["key"],t["status"]) for t in r["tables"] if t["status"]!="Identical"])
quiet(post("/api/data/apply", {"compareId":r["compareId"],"tables":None,"useTransaction":True})["jobId"])
r=quiet(post("/api/data/compare", {"source":spec(SRC),"target":spec(TGT),"options":{}})["jobId"])["result"]
left=[(t["key"],t["status"],t["message"]) for t in r["tables"] if t["status"]!="Identical"]
print("data after:", left or "IDENTICAL")
