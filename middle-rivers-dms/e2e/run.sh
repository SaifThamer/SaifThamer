#!/usr/bin/env bash
# يشغل خادماً مؤقتاً بقاعدة وشهادة جديدتين ثم كل اختبارات المتصفح. يحتاج إلى واجهة مبنية وPostgreSQL.
#   DMS_PG=postgresql://dms:dms@localhost  (حساب بصلاحية CREATEDB)
set -euo pipefail
cd "$(dirname "$0")"
PG="${DMS_PG:-postgresql://dms:dms@localhost}"; port="${DMS_PORT:-8455}"; db="dms_e2e_$$"
[[ $PG =~ ^postgresql://([^:]+):([^@]+)@([^:/]+)(:([0-9]+))?$ ]] || { echo "صيغة DMS_PG غير صحيحة"; exit 2; }
tmp=$(mktemp -d); export RUN="$tmp"
stop() { kill "$(cat "$RUN/pid")" 2>/dev/null || true; while kill -0 "$(cat "$RUN/pid")" 2>/dev/null; do sleep .1; done; }
trap 'stop; psql "$PG/postgres" -qc "DROP DATABASE IF EXISTS $db WITH (FORCE)"; rm -rf "$tmp"' EXIT
psql "$PG/postgres" -qc "CREATE DATABASE $db"
openssl req -x509 -newkey rsa:2048 -nodes -days 2 -subj /CN=localhost -addext subjectAltName=DNS:localhost -keyout "$tmp/k.pem" -out "$tmp/c.pem" 2>/dev/null
openssl pkcs12 -export -inkey "$tmp/k.pem" -in "$tmp/c.pem" -passout pass:test -out "$tmp/server.pfx"
dotnet build ../backend/Dms.Api -c Release -v q --nologo
export DMS_ConnectionStrings__Dms="Host=${BASH_REMATCH[3]};Port=${BASH_REMATCH[5]:-5432};Database=$db;Username=${BASH_REMATCH[1]};Password=${BASH_REMATCH[2]}"
export DMS_Dms__DataDir="$tmp/data" DMS_Dms__InitialAdminPassword=Admin-Initial-1 DMS_Dms__BackupPassphrase=e2e-passphrase-1234 DMS_Dms__LoginPerMinute=1000
export DMS_Kestrel__Endpoints__Https__Url="https://localhost:$port" DMS_Kestrel__Endpoints__Https__Certificate__Path="$tmp/server.pfx" DMS_Kestrel__Endpoints__Https__Certificate__Password=test
cat > "$tmp/start.sh" <<S
cd "$PWD/../backend/Dms.Api"
nohup dotnet bin/Release/net10.0/Dms.Api.dll >> "$tmp/log" 2>&1 &
echo \$! > "$tmp/pid"
for i in \$(seq 120); do curl -sk "https://localhost:$port/api/health/live" >/dev/null && exit 0; sleep .25; done; tail -30 "$tmp/log"; exit 1
S
printf 'kill $(cat "%s/pid"); while kill -0 $(cat "%s/pid") 2>/dev/null; do sleep .1; done\n' "$tmp" "$tmp" > "$tmp/stop.sh"
bash "$tmp/start.sh"
export DMS_URL="https://localhost:$port" DMS_STOP="bash $tmp/stop.sh" DMS_START="bash $tmp/start.sh"
for t in scenario pages recovery; do echo "── $t"; node "$t.cjs"; done
