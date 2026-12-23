from api import *
r=quiet(post("/api/schema/compare",{"source":spec(SRC),"target":spec(TGT),"options":{}})["jobId"])
quiet(post("/api/schema/deploy",{"compareId":r["compareId"],"ids":None,"useTransaction":True,"backup":"none","rollback":False})["jobId"])
d=quiet(post("/api/data/compare",{"source":spec(SRC),"target":spec(TGT),"options":{"rowFilters":{"sales.Orders":"OrderId <= 3"}}})["jobId"])
cid=d["compareId"]
o=[t for t in d["tables"] if t["key"]=="sales.Orders"][0]; print("Orders with filter:", o["sourceRows"], o["targetRows"], o["different"], o["onlyInSource"], o["onlyInTarget"], o["rowFilter"])
c=[t for t in d["tables"] if t["key"]=="dbo.Customers"][0]; print("Customers:", c["different"], c["onlyInSource"], c["onlyInTarget"], c["canSelectRows"])
up=post("/api/data/rows",{"compareId":cid,"table":"dbo.Customers","kind":"update","offset":0,"limit":100})
print("update rows:", up["total"], [(x["id"], x["source"][2]) for x in up["rows"]])
ins=post("/api/data/rows",{"compareId":cid,"table":"dbo.Customers","kind":"insert","offset":0,"limit":100})
print("insert rows:", [(x["id"], x["source"][2]) for x in ins["rows"]])
print("search 'Lê':", post("/api/data/rows",{"compareId":cid,"table":"dbo.Customers","kind":"update","q":"Lê","offset":0,"limit":100})["total"])
print("page 2 size 1:", [x["id"] for x in post("/api/data/rows",{"compareId":cid,"table":"dbo.Customers","kind":"update","offset":1,"limit":1})["rows"]])
sel={"dbo.Customers":{"update":{"base":False,"except":[up["rows"][0]["id"]]},"insert":{"base":True,"except":[ins["rows"][0]["id"]]},"delete":{"base":False,"except":[]}}}
res=quiet(post("/api/data/apply",{"compareId":cid,"tables":["dbo.Customers","sales.Orders"],"options":{"applyMode":"bulk","generateRollback":True,"disableTriggers":True,"disableForeignKeys":True,"reseedIdentity":True,"syncInserts":True,"syncUpdates":True,"syncDeletes":True,"rowSelections":sel},"useTransaction":True})["jobId"])
d2=quiet(post("/api/data/compare",{"source":spec(SRC),"target":spec(TGT),"options":{}})["jobId"])
c=[t for t in d2["tables"] if t["key"]=="dbo.Customers"][0]; print("Customers after: ~", c["different"], "+", c["onlyInSource"], "-", c["onlyInTarget"], "(kỳ vọng ~2 +1 -1)")
o=[t for t in d2["tables"] if t["key"]=="sales.Orders"][0]; print("Orders after (không lọc): ~", o["different"], "+", o["onlyInSource"], "-", o["onlyInTarget"], "(kỳ vọng chỉ còn đơn ngoài điều kiện: +1 -1)")
