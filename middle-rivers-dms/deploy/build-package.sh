#!/usr/bin/env bash
# يبني حزمة التثبيت لويندوز على جهاز متصل بالإنترنت (لينكس أو Git Bash)، ثم تُنقل إلى الخادم المعزول.
#   deploy/build-package.sh [مسار مثبت PostgreSQL]
# الناتج: out/dms-server-<الإصدار>-win-x64/
set -euo pipefail
cd "$(dirname "$0")/.."
PG_VERSION=16.16-1
version=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' backend/Dms.Api/Dms.Api.csproj)
out="out/dms-server-$version-win-x64"
rm -rf "$out"; mkdir -p "$out/prereq"
(cd frontend && npm ci --no-audit --no-fund && npm run build)
dotnet publish backend/Dms.Api -c Release -r win-x64 --self-contained true -o "$out/app" --nologo
rm -f "$out/app/appsettings.Local.json" "$out"/app/*.pdb
cp -r deploy/windows "$out/setup"
# Windows PowerShell 5.1 يقرأ العربية صحيحة فقط مع علامة BOM
rm "$out/setup/setup.iss"
for f in "$out"/setup/*.ps1; do printf '\xEF\xBB\xBF' | cat - "$f" > "$f.tmp" && mv "$f.tmp" "$f"; done
[ -d docs ] && cp -r docs "$out/docs"
pg="${1:-}"
if [ -z "$pg" ]; then
  pg="out/postgresql-$PG_VERSION-windows-x64.exe"
  [ -s "$pg" ] || curl -fL --retry 3 -o "$pg" "https://get.enterprisedb.com/postgresql/postgresql-$PG_VERSION-windows-x64.exe"
fi
cp "$pg" "$out/prereq/"
echo "الحزمة جاهزة: $out"

# ملف تثبيت واحد؛ يحتاج إلى Inno Setup على ويندوز
iscc="/c/Program Files (x86)/Inno Setup 6/ISCC.exe"
if [ -x "$iscc" ]; then
  printf '\xEF\xBB\xBF' | cat - deploy/windows/setup.iss > out/setup.iss
  MSYS2_ARG_CONV_EXCL='*' "$iscc" /Q "/DPackage=$(cygpath -w "$PWD/$out")" "/DVersion=$version" "/O$(cygpath -w "$PWD/out")" "$(cygpath -w "$PWD/out/setup.iss")"
  ls -lh out/DMS-Setup-*.exe
fi
