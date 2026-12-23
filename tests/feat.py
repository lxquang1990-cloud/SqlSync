from api import *
import os, shutil
def cmp(s, t, opts={}):
    return quiet(post("/api/schema/compare", {"source":s,"target":t,"options":opts})["jobId"])
def diffs(r): return [(i["type"],i["schema"]+"."+i["name"],i["status"]) for i in r["items"] if i["status"]!="Identical"]

# 1. snapshot
sn = quiet(post("/api/snapshot", {"source":spec(SRC)})["jobId"]); print("snapshot:", sn["name"])
r = cmp(spec(None,"snapshot",sn["path"]), spec(TGT)); print("snapshot vs target diffs:", len(diffs(r)), r["source"]["label"])
# 2. export + roundtrip
for d in ["/tmp/sqlsync/repoS","/tmp/sqlsync/repoT"]: shutil.rmtree(d, ignore_errors=True)
ex = quiet(post("/api/scripts/export", {"source":spec(SRC),"folder":"/tmp/sqlsync/repoS","clean":True})["jobId"]); print("export:", ex)
print(sorted(os.listdir("/tmp/sqlsync/repoS")))
r = cmp(spec(SRC,"scripts","/tmp/sqlsync/repoS"), spec(SRC)); print("scripts(S) vs SalesSrc diffs:", diffs(r))
# 3. deploy to scripts folder (target = scripts of SalesTgt)
quiet(post("/api/scripts/export", {"source":spec(TGT),"folder":"/tmp/sqlsync/repoT","clean":True})["jobId"])
r = cmp(spec(SRC), spec(TGT,"scripts","/tmp/sqlsync/repoT")); print("SalesSrc vs scripts(T) diffs:", len(diffs(r)))
d = quiet(post("/api/schema/deploy", {"compareId":r["compareId"],"ids":None})["jobId"]); print("deploy folder:", d)
r = cmp(spec(SRC), spec(TGT,"scripts","/tmp/sqlsync/repoT")); print("after folder deploy diffs:", diffs(r))
# 4. review on live target
r = cmp(spec(SRC), spec(TGT))
rv = quiet(post("/api/schema/review", {"compareId":r["compareId"],"ids":["Module:dbo.usp_GetCustomer","Table:dbo.Customers","Table:dbo.Products"]})["jobId"])
print("review items:", [(i["id"],i["action"],i["auto"]) for i in rv["items"]])
for w in rv["warnings"]: print("  ", w["level"], w["object"], "|", w["message"])
# 5. reports
for f in ["html","xlsx"]:
    b = urllib.request.urlopen(f"{B}/api/schema/report/{r['compareId']}?format={f}").read(); print("report", f, len(b))
# 6. project
p = {"name":"Test Prj","source":spec(dict(SRC,remember=True)),"target":spec(TGT),"schemaOptions":{"ignoreIndexes":True,"filter":{"exclude":["*.Logs"]}}}
print(post("/api/projects", p)); print(get("/api/projects"))
lp = get("/api/projects/Test%20Prj"); print("loaded pwd:", lp["source"]["conn"]["password"], "| tgt pwd:", lp["target"]["conn"]["password"], "| filter:", lp["schemaOptions"]["filter"]["exclude"])
print(open(os.path.join(os.path.dirname(os.path.abspath(__file__)), "../src/SqlSync.Web/output/projects/Test Prj.sqlsync.json")).read()[:600])
# 7. filters
r = cmp(spec(SRC), spec(TGT), {"filter":{"types":["Table"],"exclude":["*.Logs","dbo.Counters"]}}); print("filtered:", [x[1] for x in diffs(r)], len(r["items"]))
r = cmp(spec(SRC), spec(TGT), {"filter":{"include":["sales.*"]}}); print("include sales.*:", [x[1] for x in diffs(r)])
