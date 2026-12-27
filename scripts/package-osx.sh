#!/bin/bash

Arch="$1"
OutputPath="$2"
Version="$3"

FileName="v2rayN-${Arch}.zip"
wget -nv -O $FileName "https://github.com/2dust/v2rayN-core-bin/raw/refs/heads/master/$FileName"
7z x $FileName
cp -rf v2rayN-${Arch}/* $OutputPath

case "$Arch" in
  macos-64)    YMB_SUFFIX="darwin-amd64.tar.gz" ;;
  macos-arm64) YMB_SUFFIX="darwin-arm64.tar.gz" ;;
  *)           YMB_SUFFIX="" ;;
esac
if [[ -n "$YMB_SUFFIX" ]]; then
  YMB_JSON="$(curl -fsSL -H "Accept: application/vnd.github+json" "https://api.github.com/repos/AFK-in-RL/yamabiko/releases/latest")"
  YMB_TAG="$(echo "$YMB_JSON" | python3 -c "import sys,json; print(json.load(sys.stdin)['tag_name'])")"
  YMB_VER="${YMB_TAG#v}"
  YMB_ASSET="yamabiko-${YMB_VER}-${YMB_SUFFIX}"
  YMB_URL="$(echo "$YMB_JSON" | python3 -c "import sys,json; a=next((x for x in json.load(sys.stdin)['assets'] if x['name']=='${YMB_ASSET}'), None); print(a['browser_download_url'] if a else '')")"
  YMB_DIGEST="$(echo "$YMB_JSON" | python3 -c "import sys,json; a=next((x for x in json.load(sys.stdin)['assets'] if x['name']=='${YMB_ASSET}'), None); print((a or {}).get('digest','') or '')")"
  if [[ -n "$YMB_URL" ]]; then
    YMB_TMP="$(mktemp -d)"
    curl -fL -sS -o "$YMB_TMP/$YMB_ASSET" "$YMB_URL"
    if [[ "$YMB_DIGEST" =~ ^sha256:([A-Fa-f0-9]{64})$ ]]; then
      EXPECTED="$(echo "${BASH_REMATCH[1]}" | tr '[:upper:]' '[:lower:]')"
      ACTUAL="$(shasum -a 256 "$YMB_TMP/$YMB_ASSET" | awk '{print tolower($1)}')"
      if [[ "$ACTUAL" != "$EXPECTED" ]]; then
        echo "SHA256 mismatch for ${YMB_ASSET}: expected ${EXPECTED}, got ${ACTUAL}" >&2
        rm -rf "$YMB_TMP"
        exit 1
      fi
    fi
    tar -xzf "$YMB_TMP/$YMB_ASSET" -C "$YMB_TMP"
    YMB_BIN="$(find "$YMB_TMP" -type f -name 'yamabiko' | head -n1)"
    mkdir -p "$OutputPath/bin/yamabiko"
    install -m 755 "$YMB_BIN" "$OutputPath/bin/yamabiko/yamabiko"
    rm -rf "$YMB_TMP"
    echo "Bundled yamabiko ${YMB_TAG} (${YMB_ASSET})"
  else
    echo "Warning: ${YMB_ASSET} not found in AFK-in-RL/yamabiko ${YMB_TAG}" >&2
  fi
fi

PackagePath="v2rayN-Package-${Arch}"
mkdir -p "$PackagePath/v2rayN.app/Contents/Resources"
cp -rf "$OutputPath" "$PackagePath/v2rayN.app/Contents/MacOS"
cp -f "$PackagePath/v2rayN.app/Contents/MacOS/v2rayN.icns" "$PackagePath/v2rayN.app/Contents/Resources/AppIcon.icns"
echo "When this file exists, app will not store configs under this folder" > "$PackagePath/v2rayN.app/Contents/MacOS/NotStoreConfigHere.txt"
chmod +x "$PackagePath/v2rayN.app/Contents/MacOS/v2rayN"

cat >"$PackagePath/v2rayN.app/Contents/Info.plist" <<-EOF
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleDevelopmentRegion</key>
  <string>en</string>
  <key>CFBundleLocalizations</key>
  <array>
    <string>zh-Hans</string>
    <string>zh-Hant</string>
    <string>en</string>
    <string>fa</string>
    <string>fr</string>
    <string>ru</string>
    <string>hu</string>
  </array>
  <key>CFBundleDisplayName</key>
  <string>v2rayN</string>
  <key>CFBundleExecutable</key>
  <string>v2rayN</string>
  <key>CFBundleIconFile</key>
  <string>AppIcon</string>
  <key>CFBundleIconName</key>
  <string>AppIcon</string>
  <key>CFBundleIdentifier</key>
  <string>2dust.v2rayN</string>
  <key>CFBundleName</key>
  <string>v2rayN</string>
  <key>CFBundlePackageType</key>
  <string>APPL</string>
  <key>CFBundleShortVersionString</key>
  <string>${Version}</string>
  <key>CSResourcesFileMapped</key>
  <true/>
  <key>NSHighResolutionCapable</key>
  <true/>
  <key>NSLocalNetworkUsageDescription</key>
  <string>v2rayN needs local network access to connect to devices and services on your network, such as a self-hosted subscription server, router, or NAS.</string>
  <key>LSMinimumSystemVersion</key>
  <string>13.6</string>
</dict>
</plist>
EOF

create-dmg \
    --volname "v2rayN Installer" \
    --window-size 700 420 \
    --icon-size 100 \
    --icon "v2rayN.app" 160 185 \
    --hide-extension "v2rayN.app" \
    --app-drop-link 500 185 \
    "v2rayN-${Arch}.dmg" \
    "$PackagePath/v2rayN.app"
