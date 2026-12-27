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
if [[ "$kind" == headless ]]; then
  if [[ "$rid" == win-* ]]; then
    mv "$stage/QQBot.Cli.exe" "$stage/qqbot.exe"
  else
    mv "$stage/QQBot.Cli" "$stage/qqbot"
  fi
fi
cp LICENSE "$stage/"
cp README.md "$stage/"
cp config.example.json "$stage/"
cp config.altare.example.json "$stage/"
cp THIRD-PARTY-NOTICES.md "$stage/"
mkdir -p "$stage/docs" "$stage/deploy" "$stage/scripts"
cp docs/DEPLOYMENT.md docs/ONEBOT-COMPATIBILITY.md "$stage/docs/"
cp deploy/qqbot.service "$stage/deploy/"
if [[ "$kind" == headless ]]; then
  cp scripts/qqbotctl.sh scripts/qqbot-supervise.sh "$stage/scripts/"
fi

case "$kind" in
  headless)
    if compgen -G "$stage/Avalonia*.dll" >/dev/null || compgen -G "$stage/QQBot.Desktop*" >/dev/null; then
      echo "Headless package unexpectedly contains Desktop/Avalonia runtime files" >&2
      exit 1
    fi
    if [[ "$rid" == osx-* ]]; then
      rm -f "$stage/QQBot.Desktop" "$stage/QQBot.Desktop.dll" 2>/dev/null || true
    fi
    ;;
  desktop) ;;
  *) echo "kind must be headless or desktop" >&2; exit 2 ;;
esac

if [[ "$kind" == desktop && "$rid" == osx-* ]]; then
  app="${stage}/QQBot.app"
  bundle="artifacts/stage/.qqbot-desktop-${rid}.app"
  rm -rf -- "$bundle"
  mkdir -p "$bundle/Contents/MacOS" "$bundle/Contents/Resources"
  cp -a "$stage/." "$bundle/Contents/MacOS/"
  cp LICENSE "$bundle/Contents/Resources/"
  cat > "$bundle/Contents/Info.plist" <<'PLIST'
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict>
<key>CFBundleIdentifier</key><string>org.qqbot.desktop</string>
<key>CFBundleName</key><string>QQBot</string>
<key>CFBundleExecutable</key><string>QQBot.Desktop</string>
<key>CFBundlePackageType</key><string>APPL</string>
<key>CFBundleShortVersionString</key><string>0.1.0</string>
<key>CFBundleVersion</key><string>1</string>
<key>LSMinimumSystemVersion</key><string>12.0</string>
<key>NSHighResolutionCapable</key><true/>
</dict></plist>
PLIST
  mv "$bundle" "$app"
  rm -rf "$stage/QQBot.Desktop" "$stage/QQBot.Desktop.dll" "$stage/qqbot" 2>/dev/null || true
  tar -czf "${output}/${name}.tar.gz" -C "$stage" QQBot.app
else
  if [[ "$rid" == linux-* || "$rid" == osx-* ]]; then
    tar -czf "${output}/${name}.tar.gz" -C "$stage" .
  else
    if command -v zip >/dev/null 2>&1; then
      (cd "$stage" && zip -qr "${GITHUB_WORKSPACE:-$(pwd)}/${output}/${name}.zip" .)
    elif command -v powershell.exe >/dev/null 2>&1; then
      powershell.exe -NoProfile -Command \
        "Compress-Archive -Path '$(cygpath -w "$stage")/*' -DestinationPath '$(cygpath -w "$output/$name.zip")' -Force"
    else
      echo "Neither zip nor powershell.exe is available to create the Windows package." >&2
      exit 1
    fi
  fi
fi

checksum_file() {
  local file="$1"
  (cd "$output" && \
  if command -v sha256sum >/dev/null 2>&1; then
    sha256sum "$(basename "$file")" > "$(basename "$file").sha256"
  else
    shasum -a 256 "$(basename "$file")" > "$(basename "$file").sha256"
  fi
  )
}

if [[ -f "${output}/${name}.tar.gz" ]]; then
  checksum_file "${output}/${name}.tar.gz"
else
  checksum_file "${output}/${name}.zip"
fi
