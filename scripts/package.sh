#!/usr/bin/env bash
set -euo pipefail

# Packaging only: compilation belongs to the CI workflow.
rid="${1:?runtime identifier required}"
kind="${2:?headless or desktop required}"
publish="${3:?publish directory required}"
native="${4:?native library path required}"
output="artifacts/packages"
name="qqbot-${kind}-${rid}"
stage="artifacts/stage/${name}"

test -f "$native"
test -d "$publish"
rm -rf -- "$stage"
mkdir -p "$stage" "$output"
cp -a "$publish/." "$stage/"
cp "$native" "$stage/"
cp LICENSE "$stage/"
cp README.md "$stage/"

case "$kind" in
  headless)
    if [[ "$rid" == osx-* ]]; then
      rm -f "$stage/QQBot.Desktop" "$stage/QQBot.Desktop.dll" 2>/dev/null || true
    fi
    ;;
  desktop) ;;
  *) echo "kind must be headless or desktop" >&2; exit 2 ;;
esac

if [[ "$kind" == desktop && "$rid" == osx-* ]]; then
  app="${stage}/QQBot.app"
  mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources"
  cp -a "$stage/." "$app/Contents/MacOS/"
  cp LICENSE "$app/Contents/Resources/"
  cat > "$app/Contents/Info.plist" <<'PLIST'
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict>
<key>CFBundleIdentifier</key><string>org.qqbot.desktop</string>
<key>CFBundleName</key><string>QQBot</string>
<key>CFBundleExecutable</key><string>QQBot.Desktop</string>
<key>CFBundlePackageType</key><string>APPL</string>
<key>LSMinimumSystemVersion</key><string>12.0</string>
<key>NSHighResolutionCapable</key><true/>
</dict></plist>
PLIST
  rm -rf "$stage/QQBot.Desktop" "$stage/QQBot.Desktop.dll" "$stage/qqbot" 2>/dev/null || true
  tar -czf "${output}/${name}.tar.gz" -C "$stage" QQBot.app
else
  if [[ "$rid" == linux-* || "$rid" == osx-* ]]; then
    tar -czf "${output}/${name}.tar.gz" -C "$stage" .
  else
    (cd "$stage" && zip -qr "${GITHUB_WORKSPACE:-$(pwd)}/${output}/${name}.zip" .)
  fi
fi

sha256sum "${output}/${name}.tar.gz" 2>/dev/null || sha256sum "${output}/${name}.zip" > "${output}/${name}.zip.sha256"
if [[ -f "${output}/${name}.tar.gz" ]]; then
  sha256sum "${output}/${name}.tar.gz" > "${output}/${name}.tar.gz.sha256"
fi
