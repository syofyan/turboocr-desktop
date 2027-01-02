#!/usr/bin/env bash
# Build artefak release TurboOCR Desktop secara lokal.
#
# Usage:
#   scripts/release.sh [options] [rid...]
#
# Options:
#   --version <x.y.z>   Versi rilis (default: tag git v* terakhir, lalu <Version> di csproj)
#   --all               Build semua RID: linux-x64, win-x64, osx-arm64, osx-x64
#   --clean             Hapus folder dist/ sebelum build
#   -h, --help          Tampilkan bantuan
#
# RID default: platform mesin saat ini.
# Output:
#   dist/turboocr-desktop-<versi>-<rid>.tar.gz (Linux/macOS) atau .zip (Windows)
#   dist/turboocr-mcp-<versi>-<rid>.tar.gz (Linux/macOS) atau .zip (Windows)
# Untuk macOS, arsip desktop berisi "TurboOCR Desktop.app" lengkap dengan Info.plist dan AppIcon.icns.
# Arsip MCP berisi binary single-file self-contained "turboocr-mcp/TurboOcr.Mcp".
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT"

PROJECT="src/TurboOcr.Desktop/TurboOcr.Desktop.csproj"
MCP_PROJECT="src/TurboOcr.Mcp/TurboOcr.Mcp.csproj"
VERSION_FILE="$ROOT/Directory.Build.props"
ASSETS="src/TurboOcr.Desktop/Assets"
DIST="$ROOT/dist"
ALL_RIDS=(linux-x64 win-x64 osx-arm64 osx-x64)

usage() {
  awk 'NR > 1 && /^#/ { sub(/^# ?/, ""); print; next } NR > 1 { exit }' "$0"
}

detect_rid() {
  local os arch
  os="$(uname -s)"
  arch="$(uname -m)"
  case "$os" in
    Darwin)
      case "$arch" in
        arm64) echo "osx-arm64" ;;
        x86_64) echo "osx-x64" ;;
        *) echo "RID tidak dikenali untuk macOS arch: $arch" >&2; exit 1 ;;
      esac
      ;;
    Linux)
      case "$arch" in
        x86_64|amd64) echo "linux-x64" ;;
        aarch64|arm64) echo "linux-arm64" ;;
        *) echo "RID tidak dikenali untuk Linux arch: $arch" >&2; exit 1 ;;
      esac
      ;;
    MINGW*|MSYS*|CYGWIN*)
      echo "win-x64"
      ;;
    *)
      echo "OS tidak dikenali: $os. Sebutkan RID secara eksplisit (mis. linux-x64)." >&2
      exit 1
      ;;
  esac
}

detect_version() {
  local tag
  tag="$(git describe --tags --abbrev=0 --match 'v*' 2>/dev/null || true)"
  if [ -n "$tag" ]; then
    echo "${tag#v}"
    return
  fi
  local props_version
  props_version="$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$VERSION_FILE" | head -1)"
  echo "${props_version:-0.0.0}"
}

require_cmd() {
  command -v "$1" >/dev/null 2>&1 || { echo "Perintah '$1' tidak ditemukan." >&2; exit 1; }
}

VERSION=""
CLEAN=0
RIDS=()

while [ $# -gt 0 ]; do
  case "$1" in
    --version)
      [ $# -ge 2 ] || { echo "--version butuh nilai" >&2; exit 2; }
      VERSION="$2"
      shift 2
      ;;
    --version=*)
      VERSION="${1#--version=}"
      shift
      ;;
    --all)
      RIDS+=("${ALL_RIDS[@]}")
      shift
      ;;
    --clean)
      CLEAN=1
      shift
      ;;
    -h|--help)
      usage
      exit 0
      ;;
    -*)
      echo "Opsi tidak dikenal: $1" >&2
      usage >&2
      exit 2
      ;;
    *)
      RIDS+=("$1")
      shift
      ;;
  esac
done

if [ -z "$VERSION" ]; then
  VERSION="$(detect_version)"
fi

if ! [[ "$VERSION" =~ ^[0-9]+\.[0-9]+\.[0-9]+([.-][A-Za-z0-9.-]+)?$ ]]; then
  echo "Versi tidak valid: '$VERSION' (contoh: 0.1.0)" >&2
  exit 2
fi

if [ "${#RIDS[@]}" -eq 0 ]; then
  RIDS+=("$(detect_rid)")
fi

require_cmd dotnet
require_cmd tar

if [ "$CLEAN" -eq 1 ]; then
  echo "==> Menghapus $DIST"
  rm -rf "$DIST"
fi
mkdir -p "$DIST"

WORK_ROOT="$(mktemp -d "${TMPDIR:-/tmp}/turboocr-release.XXXXXX")"
cleanup() {
  rm -rf "$WORK_ROOT"
}
trap cleanup EXIT

PLIST_VERSION="${VERSION%%-*}"
PLIST_VERSION="${PLIST_VERSION%%+*}"
if ! [[ "$PLIST_VERSION" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]]; then
  echo "Versi plist tidak valid: '$PLIST_VERSION' (dari '$VERSION')" >&2
  exit 2
fi

archive_zip() {
  local folder="$1" output="$2"
  if command -v zip >/dev/null 2>&1; then
    (cd "$(dirname "$folder")" && zip -qr "$output" "$(basename "$folder")")
  elif command -v 7z >/dev/null 2>&1; then
    (cd "$(dirname "$folder")" && 7z a -bso0 "$output" "$(basename "$folder")")
  elif command -v python3 >/dev/null 2>&1; then
    python3 - "$folder" "$output" <<'PY'
import os, sys, zipfile
folder, output = sys.argv[1], sys.argv[2]
base = os.path.dirname(folder)
with zipfile.ZipFile(output, "w", zipfile.ZIP_DEFLATED) as zf:
    for root, dirs, files in os.walk(folder):
        for name in files:
            full = os.path.join(root, name)
            zf.write(full, os.path.relpath(full, base))
PY
  else
    echo "Butuh 'zip', '7z', atau 'python3' untuk membuat arsip zip." >&2
    exit 1
  fi
}

for rid in "${RIDS[@]}"; do
  case "$rid" in
    linux-x64|linux-arm64|win-x64|osx-arm64|osx-x64) ;;
    *)
      echo "RID tidak didukung: '$rid' (didukung: linux-x64, linux-arm64, win-x64, osx-arm64, osx-x64)" >&2
      exit 2
      ;;
  esac

  echo "==> Build TurboOCR Desktop $VERSION untuk $rid"
  work="$WORK_ROOT/$rid"
  pub="$work/publish"
  mkdir -p "$pub"

  dotnet publish "$PROJECT" \
    -c Release -r "$rid" --self-contained true \
    -p:PublishSingleFile=false \
    -p:Version="$VERSION" \
    -p:InformationalVersion="$VERSION" \
    -o "$pub" \
    --nologo

  case "$rid" in
    osx-*)
      app="$work/TurboOCR Desktop.app"
      mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources"
      cp -R "$pub/." "$app/Contents/MacOS/"
      cp "$ASSETS/app.icns" "$app/Contents/Resources/AppIcon.icns"
      cp "$ROOT/LICENSE" "$app/Contents/Resources/LICENSE"
      cp "$ROOT/THIRD_PARTY.md" "$app/Contents/Resources/THIRD_PARTY.md"
      cat > "$app/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleName</key><string>TurboOCR Desktop</string>
  <key>CFBundleDisplayName</key><string>TurboOCR Desktop</string>
  <key>CFBundleIdentifier</key><string>com.syofyan.turboocrdesktop</string>
  <key>CFBundleVersion</key><string>$PLIST_VERSION</string>
  <key>CFBundleShortVersionString</key><string>$VERSION</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleExecutable</key><string>TurboOcr.Desktop</string>
  <key>CFBundleIconFile</key><string>AppIcon</string>
  <key>LSMinimumSystemVersion</key><string>11.0</string>
  <key>NSHighResolutionCapable</key><true/>
</dict>
</plist>
PLIST
      chmod +x "$app/Contents/MacOS/TurboOcr.Desktop"
      artifact="$DIST/turboocr-desktop-${VERSION}-${rid}.tar.gz"
      tar -C "$work" -czf "$artifact" "TurboOCR Desktop.app"
      ;;
    linux-*)
      folder="turboocr-desktop-${VERSION}-${rid}"
      stage="$work/$folder"
      mkdir -p "$stage"
      cp -R "$pub/." "$stage/"
      cp "$ROOT/LICENSE" "$ROOT/THIRD_PARTY.md" "$ROOT/README.md" "$stage/"
      chmod +x "$stage/TurboOcr.Desktop" 2>/dev/null || true
      artifact="$DIST/turboocr-desktop-${VERSION}-${rid}.tar.gz"
      tar -C "$work" -czf "$artifact" "$folder"
      ;;
    win-*)
      folder="turboocr-desktop-${VERSION}-${rid}"
      stage="$work/$folder"
      mkdir -p "$stage"
      cp -R "$pub/." "$stage/"
      cp "$ROOT/LICENSE" "$ROOT/THIRD_PARTY.md" "$ROOT/README.md" "$stage/"
      artifact="$DIST/turboocr-desktop-${VERSION}-${rid}.zip"
      archive_zip "$stage" "$artifact"
      ;;
  esac

  size="$(du -h "$artifact" | cut -f1 | tr -d ' ')"
  echo "    -> $artifact ($size)"

  echo "==> Build TurboOCR MCP $VERSION untuk $rid"
  mcp_work="$WORK_ROOT/mcp-$rid"
  mcp_pub="$mcp_work/publish"
  mcp_stage="$mcp_work/stage/turboocr-mcp"
  mkdir -p "$mcp_pub" "$mcp_stage"

  dotnet publish "$MCP_PROJECT" \
    -c Release -r "$rid" --self-contained true \
    -p:PublishSingleFile=true \
    -p:Version="$VERSION" \
    -p:InformationalVersion="$VERSION" \
    -o "$mcp_pub" \
    --nologo

  cp -R "$mcp_pub/." "$mcp_stage/"
  rm -f "$mcp_stage"/*.pdb
  chmod +x "$mcp_stage/TurboOcr.Mcp" 2>/dev/null || true

  case "$rid" in
    win-*)
      mcp_artifact="$DIST/turboocr-mcp-${VERSION}-${rid}.zip"
      archive_zip "$mcp_stage" "$mcp_artifact"
      ;;
    *)
      mcp_artifact="$DIST/turboocr-mcp-${VERSION}-${rid}.tar.gz"
      tar -C "$(dirname "$mcp_stage")" -czf "$mcp_artifact" "turboocr-mcp"
      ;;
  esac

  mcp_size="$(du -h "$mcp_artifact" | cut -f1 | tr -d ' ')"
  echo "    -> $mcp_artifact ($mcp_size)"
done

echo "Selesai. Versi $VERSION. Artefak ada di: $DIST"
ls -lh "$DIST"
