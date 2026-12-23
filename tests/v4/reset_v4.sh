#!/bin/bash
D=$(dirname $0)
SQL="/opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -P Str0ng!Pass -C -b -I"
docker exec -i sql14331 $SQL < "$D/ren_src.sql" > /tmp/sqlsync/ren_src.log 2>&1 && echo "RenSrc ok" || { echo FAIL; tail -5 /tmp/sqlsync/ren_src.log; }
docker exec -i sql14332 $SQL < "$D/ren_tgt.sql" > /tmp/sqlsync/ren_tgt.log 2>&1 && echo "RenTgt ok" || { echo FAIL; tail -5 /tmp/sqlsync/ren_tgt.log; }
sed 's/RenTgt/RenTgtRef/g' "$D/ren_tgt.sql" | docker exec -i sql14332 $SQL > /dev/null 2>&1 && echo "RenTgtRef ok"
