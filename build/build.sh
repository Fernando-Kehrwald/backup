#!/usr/bin/env bash
# Compila o Backup Escola a partir do Linux/macOS (compilação cruzada para Windows x64).
# Uso: ./build/build.sh [--skip-tests]
set -euo pipefail
cd "$(dirname "$0")/.."
CONFIG=Release
RID=win-x64
if [[ "${1:-}" != "--skip-tests" ]]; then
  echo "== Executando testes =="
  dotnet test tests/BackupEscola.Tests -c "$CONFIG"
fi
rm -rf dist && mkdir -p dist
for app in Servidor Cliente; do
  echo "== Publicando $app =="
  dotnet publish "src/$app/$app.csproj" -c "$CONFIG" -r "$RID" --self-contained true \
    -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true \
    -o "artifacts/$app"
  cp "artifacts/$app/$app.exe" dist/
done
cp docs/Manual.html dist/ 2>/dev/null || true
cp docs/MANUAL.md dist/Manual.md 2>/dev/null || true
cp docs/REDE_FIREWALL.md docs/LIMITACOES.md dist/ 2>/dev/null || true
cp build/servidor.txt.exemplo dist/ 2>/dev/null || true
echo "Pronto! Arquivos em: $(pwd)/dist"
ls -lh dist
