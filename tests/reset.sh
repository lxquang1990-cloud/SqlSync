#!/bin/bash
SQL="/opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -P Str0ng!Pass -C -b"
docker exec -i sql14331 $SQL < "$(dirname $0)/source.sql" >/dev/null && echo "source ok"
docker exec -i sql14332 $SQL < "$(dirname $0)/target.sql" >/dev/null && echo "target ok"
