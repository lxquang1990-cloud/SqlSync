#!/bin/bash
# Chạy toàn bộ kịch bản test ERP: A (Source mới -> Target cũ), B (thay đổi tăng dần), C (đảo chiều)
cd $(dirname $0)
SQL="/opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -P Str0ng!Pass -C -b -I"
./reset_erp.sh
echo "################ Kịch bản A"; OUT=/tmp/sqlsync/erp_A.json python3 erp_test.py | tee /tmp/sqlsync/erp_A.log | grep -E "✘|KẾT QUẢ"
docker exec -i sql14331 $SQL < scenario_b.sql > /dev/null && echo "(đã áp dụng thay đổi kịch bản B lên ErpSrc)"
echo "################ Kịch bản B"; OUT=/tmp/sqlsync/erp_B.json python3 erp_test.py | tee /tmp/sqlsync/erp_B.log | grep -E "✘|KẾT QUẢ"
./reset_erp.sh
echo "################ Kịch bản C (đảo chiều: ErpTgt -> ErpSrc)"; SWAP=1 OUT=/tmp/sqlsync/erp_C.json python3 erp_test.py | tee /tmp/sqlsync/erp_C.log | grep -E "✘|KẾT QUẢ"
