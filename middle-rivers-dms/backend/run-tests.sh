#!/usr/bin/env bash
# يشغل مجموعات الاختبار بالتوازي؛ لكل مجموعة قاعدة بيانات مؤقتة خاصة بها.
# المتغير DMS_TEST_DB يحدد الاتصال (الافتراضي: Host=localhost;Username=dms;Password=dms ويحتاج صلاحية CREATEDB).
set -euo pipefail
cd "$(dirname "$0")"
dotnet build Dms.Tests -v q --nologo
fail=0; pids=()
for c in UnitTests WorkflowTests SecurityTests CommunicationTests BackupTests; do
  dotnet test Dms.Tests --no-build --nologo --filter "FullyQualifiedName~.$c." 2>&1 | grep -vE "^\s+at (System|Microsoft|Xunit|Npgsql)|VSTEST" &
  pids+=($!)
done
for p in "${pids[@]}"; do wait "$p" || fail=1; done
exit $fail
