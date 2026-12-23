#!/bin/bash
D=$(dirname $0)
SQL="/opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -P Str0ng!Pass -C -b -I"
docker exec -i sql14331 $SQL < "$D/erp_src.sql" > /tmp/sqlsync/erp_src.log 2>&1 && echo "ErpSrc ok" || { echo "ErpSrc FAIL"; tail -5 /tmp/sqlsync/erp_src.log; }
docker exec -i sql14332 $SQL < "$D/erp_tgt.sql" > /tmp/sqlsync/erp_tgt.log 2>&1 && echo "ErpTgt ok" || { echo "ErpTgt FAIL"; tail -5 /tmp/sqlsync/erp_tgt.log; }
