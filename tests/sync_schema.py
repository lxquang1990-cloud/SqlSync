"""Đồng bộ cấu trúc SalesSrc -> SalesTgt, để các test dữ liệu bắt đầu từ cùng một cấu trúc."""
from api import *
r = quiet(post("/api/schema/compare", {"source": spec(SRC), "target": spec(TGT), "options": {}})["jobId"])
quiet(post("/api/schema/deploy", {"compareId": r["compareId"], "ids": None, "backup": "none", "rollback": False})["jobId"])
print("schema synced")
