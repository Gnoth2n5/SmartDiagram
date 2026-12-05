#!/usr/bin/env bash
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
PUBLISH_DIR="$ROOT/publish-exe"

echo "==> Step 1: Building frontend SPA into backend/SmartDiagram.Api/wwwroot..."
(cd "$ROOT/frontend" && pnpm run build)

echo "==> Step 2: Publishing self-contained single-file Windows x64 executable..."
rm -rf "$PUBLISH_DIR"
dotnet publish "$ROOT/backend/SmartDiagram.Api/SmartDiagram.Api.csproj" \
  -c Release \
  -r win-x64 \
  --self-contained true \
  -p:PublishSingleFile=true \
  -p:EnableCompressionInSingleFile=true \
  -p:DebugType=none \
  -p:DebugSymbols=false \
  -p:IsTransformWebConfigDisabled=true \
  -o "$PUBLISH_DIR"

echo "==> Step 3: Creating optional auto-open browser launcher (Start-SmartDiagram.bat)..."
printf '@echo off\r\nsetlocal\r\nset "PORT=5050"\r\nstart "" cmd /c "timeout /t 2 /nobreak >nul && start http://localhost:%%PORT%%"\r\n"%%~dp0SmartDiagram.Api.exe" --urls "http://localhost:%%PORT%%"\r\n' > "$PUBLISH_DIR/Start-SmartDiagram.bat"

echo "==> Step 4: Verifying standalone publish artifacts..."
for required in \
  "$PUBLISH_DIR/SmartDiagram.Api.exe" \
  "$PUBLISH_DIR/wwwroot/index.html"; do
  if [[ ! -f "$required" ]]; then
    echo "ERROR: Missing expected publish file: $required" >&2
    exit 1
  fi
done

echo "==> Standalone Single-File (win-x64) build ready:"
echo "    Path: $PUBLISH_DIR"
ls -lh "$PUBLISH_DIR"
du -sh "$PUBLISH_DIR"
