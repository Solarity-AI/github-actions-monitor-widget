#!/bin/bash
# SPDX-FileCopyrightText: 2026 Solarity AI LLC <https://solarityai.com>
# SPDX-License-Identifier: LicenseRef-Solarity-AI-Use
# Builds "CI Widget.app" into macos/build/ with swiftc (Command Line Tools are enough, Xcode not needed)
# and signs it ad hoc. Runs on macOS 13 or later, Apple Silicon or Intel.
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
out="$here/build/CI Widget.app"
version="$(sed -n 's/^let appVersion = "\(.*\)"$/\1/p' "$here/Sources/Core.swift")"
green=$'\e[32m'; red=$'\e[31m'; dim=$'\e[2m'; off=$'\e[0m'
command -v swiftc >/dev/null || { echo "${red}❌ swiftc not found. Run: xcode-select --install${off}"; exit 1; }

# A Rosetta shell on Apple Silicon reports x86_64 from uname: build for the real CPU.
arch="$(uname -m)"
if [ "$(sysctl -n hw.optional.arm64 2>/dev/null || true)" = 1 ]; then arch=arm64; fi

rm -rf "$out"
mkdir -p "$out/Contents/MacOS" "$out/Contents/Resources"
echo "${dim}Compiling ${version}…${off}"
swiftc -O -swift-version 5 -target "$arch-apple-macos13.0" \
  -o "$out/Contents/MacOS/CIWidget" "$here"/Sources/*.swift

cat > "$out/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleIdentifier</key><string>ai.solarity.ci-widget</string>
  <key>CFBundleName</key><string>CI Widget</string>
  <key>CFBundleDisplayName</key><string>CI Widget</string>
  <key>CFBundleExecutable</key><string>CIWidget</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleShortVersionString</key><string>${version}</string>
  <key>CFBundleVersion</key><string>${version}</string>
  <key>LSMinimumSystemVersion</key><string>13.0</string>
  <key>LSUIElement</key><true/>
  <key>NSHighResolutionCapable</key><true/>
  <key>NSHumanReadableCopyright</key><string>© 2026 Solarity AI LLC · solarityai.com</string>
</dict>
</plist>
PLIST

if ! sign_err="$(codesign --force --sign - "$out" 2>&1)"; then
  echo "${red}❌ Signing failed: ${sign_err}${off}"; exit 1
fi
codesign --verify "$out" && echo "${green}✅ Built $out${off}"
