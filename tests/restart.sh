#!/bin/bash
# Build (nếu cần) và chạy lại SqlSync ở http://localhost:5080
cd "$(dirname "$0")/../src/SqlSync.Web" || exit 1
mkdir -p /tmp/sqlsync/shots
fuser -k 5080/tcp >/dev/null 2>&1; sleep 1
dotnet build -v q -nologo || exit 1
nohup dotnet run --no-build --no-launch-profile > /tmp/sqlsync/app.log 2>&1 &
for _ in $(seq 1 60); do curl -fs -o /dev/null http://localhost:5080/ && { echo "SqlSync: http://localhost:5080"; exit 0; }; sleep 0.5; done
echo "SqlSync không khởi động được"; tail -20 /tmp/sqlsync/app.log; exit 1
