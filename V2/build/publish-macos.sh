#!/bin/bash
# CubeLauncher macOS 打包：.app bundle（osx-arm64 优先）
# 用法: bash build/publish-macos.sh
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
APP_NAME="CubeLauncher"
VERSION="0.1.0"
ARCH="${1:-arm64}"   # arm64 | x64
RID="osx-${ARCH}"
OUT="$ROOT/artifacts/$RID"
APP_DIR="$ROOT/artifacts/$APP_NAME.app"

dotnet publish "$ROOT/src/CubeLauncher.App/CubeLauncher.App.csproj" \
  -c Release -r "$RID" --self-contained true \
  -p:PublishSingleFile=true \
  -o "$OUT"

rm -rf "$APP_DIR"
mkdir -p "$APP_DIR/Contents/MacOS" "$APP_DIR/Contents/Resources"
cp "$OUT/$APP_NAME" "$APP_DIR/Contents/MacOS/$APP_NAME"
chmod +x "$APP_DIR/Contents/MacOS/$APP_NAME"

cat > "$APP_DIR/Contents/Info.plist" <<EOF
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
    <key>CFBundleExecutable</key><string>$APP_NAME</string>
    <key>CFBundleIdentifier</key><string>com.cubelauncher.app</string>
    <key>CFBundleName</key><string>$APP_NAME</string>
    <key>CFBundleShortVersionString</key><string>$VERSION</string>
    <key>CFBundleVersion</key><string>$VERSION</string>
    <key>LSMinimumSystemVersion</key><string>12.0</string>
    <key>NSHighResolutionCapable</key><true/>
</dict>
</plist>
EOF

echo ""
echo "已生成 $APP_DIR"
echo "注意：未经签名的 .app 在其他机器上会被 Gatekeeper 拦截。"
echo "本地临时签名:  codesign --deep --force -s - \"$APP_DIR\""
echo "分发需要开发者证书签名 + notarization（当前未完成，见 README）。"
