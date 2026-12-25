#!/bin/bash
# Chạy toàn bộ test. Cần: docker compose up -d --wait, và SqlSync đang chạy (./restart.sh).
# Exit code khác 0 nếu có test không đạt. Đặt SKIP_UI=1 để bỏ qua Playwright.
cd "$(dirname "$0")" || exit 1
mkdir -p /tmp/sqlsync/shots
fail=0
# check <tên> <regex phải có> <lệnh...>
check() {
  local name="$1" want="$2"; shift 2
  local out rc; out=$("$@" 2>&1); rc=$?
  if [ $rc -eq 0 ] && grep -qE "$want" <<<"$out" && ! grep -qE "✘|Traceback|FAIL" <<<"$out"; then echo "✔ $name"
  else echo "✘ $name (exit $rc)"; tail -25 <<<"$out"; fail=1; fi
}
fresh() { ./reset.sh >/dev/null; }

fresh; check "Schema + data, Source → Target" "data after: IDENTICAL" python3 e2e.py
fresh; check "Schema + data, đảo chiều"       "data after: IDENTICAL" env SWAP=1 python3 e2e.py
fresh; check "Snapshot, script folder, review, project, filter" "after folder deploy diffs: \[\]" python3 feat.py
fresh; check "Lọc WHERE và chọn từng dòng (API)" "Customers after: ~ 2 \+ 1 - 1" python3 rows_api.py
check "ERP: FK vòng, index, stored procedure (A/B/C)" "Kịch bản C" bash erp/run_all.sh
check "Độ tin cậy: IDENTITY, drift, temporal, masking, sp_rename…" "RELIABILITY: ([0-9]+) / \1 đạt" python3 reliability.py
check "5.0: quy tắc cột, môi trường, lịch sử, dòng lệnh" "RELIABILITY: ([0-9]+) / \1 đạt" python3 v5_test.py
v4/reset_v4.sh >/dev/null; check "Rename, UDT, quyền, backup, rollback" "24 / 24" python3 v4/v4_test.py
if [ -z "$SKIP_UI" ]; then
  fresh; check "UI: so sánh, wizard, project"  "errors: \[\]" node ui_compare.js
  fresh; check "UI: chọn bảng"                 "errors: \[\]" node ui_tables.js
  fresh; check "UI: tải lại danh sách"          "bad: 0" node ui_reload.js
  fresh; python3 sync_schema.py >/dev/null
  check "UI: giữ kết quả sau F5, cảnh báo Target đã đổi" "bad: 0" node ui_session.js
  fresh; check "UI: môi trường, lịch sử, tiếng Anh" "bad: 0" node ui_v5.js
  fresh; python3 sync_schema.py >/dev/null
  check "UI: chọn dòng"                        "errors: \[\]" node ui_rows.js
fi
[ $fail -eq 0 ] && echo "TẤT CẢ ĐẠT" || echo "CÓ TEST KHÔNG ĐẠT"
exit $fail
