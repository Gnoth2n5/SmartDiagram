#!/usr/bin/env bash
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
PUBLISH_DIR="$ROOT/publish-iis"

echo "==> Step 1: Building frontend SPA into backend/SmartDiagram.Api/wwwroot..."
(cd "$ROOT/frontend" && pnpm run build)

echo "==> Step 2: Publishing self-contained Windows x64 IIS package..."
rm -rf "$PUBLISH_DIR"
dotnet publish "$ROOT/backend/SmartDiagram.Api/SmartDiagram.Api.csproj" \
  -c Release \
  -r win-x64 \
  --self-contained true \
  -o "$PUBLISH_DIR"

echo "==> Step 3: Verifying IIS publish artifacts..."
for required in \
  "$PUBLISH_DIR/SmartDiagram.Api.exe" \
  "$PUBLISH_DIR/web.config" \
  "$PUBLISH_DIR/wwwroot/index.html"; do
  if [[ ! -f "$required" ]]; then
    echo "ERROR: Missing expected publish file: $required" >&2
    exit 1
  fi
done

echo "==> IIS Self-Contained (win-x64) build ready:"
echo "    Path: $PUBLISH_DIR"
du -sh "$PUBLISH_DIR"
