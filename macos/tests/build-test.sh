#!/usr/bin/env sh
# SPDX-FileCopyrightText: 2026 Solarity AI LLC <https://solarityai.com>
# SPDX-License-Identifier: LicenseRef-Solarity-AI-Use
# Runs macos/build.sh with fake uname, sysctl, swiftc and codesign and checks the -target it compiles for,
# the sources it compiles and the Info.plist it writes. Nothing is compiled or signed, so it also runs in Git Bash
# or on Linux: sh macos/tests/build-test.sh
set -u
here=$(cd "$(dirname "$0")/.." && pwd)
tmp=$(mktemp -d); fails=0; total=0
trap 'rm -rf "$tmp"' EXIT
pass() { total=$((total + 1)); echo "PASS $1"; }
fail() { total=$((total + 1)); fails=$((fails + 1)); echo "FAIL $1"; }

case_() {   # case_ <name> <uname -m> <sysctl -n hw.optional.arm64 output, or "none" when the key is missing> <target arch>
  d="$tmp/$(printf '%s' "$1" | tr -c 'a-zA-Z0-9' '-')"
  mkdir -p "$d/bin" "$d/macos/Sources"
  cp "$here/build.sh" "$d/macos/build.sh"
  printf 'let appVersion = "0.0.0"\n' > "$d/macos/Sources/Core.swift"
  : > "$d/macos/Sources/GitHub.swift"
  printf '#!/bin/sh\necho %s\n' "$2" > "$d/bin/uname"
  if [ "$3" = none ]; then printf '#!/bin/sh\necho "sysctl: unknown oid" >&2\nexit 1\n' > "$d/bin/sysctl"
  else printf '#!/bin/sh\necho %s\n' "$3" > "$d/bin/sysctl"; fi
  printf '#!/bin/sh\necho "$*" >> "%s/swiftc.txt"\nwhile [ $# -gt 0 ]; do [ "$1" = -o ] && : > "$2"; shift; done\nexit 0\n' "$d" > "$d/bin/swiftc"
  printf '#!/bin/sh\nexit 0\n' > "$d/bin/codesign"
  chmod +x "$d/bin/"*
  PATH="$d/bin:$PATH" bash "$d/macos/build.sh" > "$d/out.txt" 2>&1
  got=$(grep -o -- '-target [^ ]*' "$d/swiftc.txt" 2>/dev/null)
  if [ "$got" = "-target $4-apple-macos13.0" ]; then pass "TC-271 build: $1 -> $4"
  else fail "TC-271 build: $1 -> want $4, got '${got:-no swiftc call}'"; sed 's/^/    /' "$d/out.txt"; fi
}

case_ "Rosetta shell on Apple Silicon" x86_64 1 arm64
case_ "Apple Silicon" arm64 1 arm64
case_ "Intel Mac" x86_64 0 x86_64
case_ "Intel Mac without the arm64 key" x86_64 none x86_64

d="$tmp/Apple-Silicon"
app="$d/macos/build/CI Widget.app"
check() { if grep -q -- "$2" "$3" 2>/dev/null; then pass "$1"; else fail "$1"; fi; }
check "build compiles every source file" "Sources/GitHub.swift" "$d/swiftc.txt"
check "the app has no Dock icon (LSUIElement)" "<key>LSUIElement</key><true/>" "$app/Contents/Info.plist"
check "bundle id ai.solarity.ci-widget" "<string>ai.solarity.ci-widget</string>" "$app/Contents/Info.plist"
check "TC-279 the app's About names Solarity AI LLC (NSHumanReadableCopyright)" "<key>NSHumanReadableCopyright</key><string>.*Solarity AI LLC" "$app/Contents/Info.plist"
check "version read from Core.swift" "<key>CFBundleShortVersionString</key><string>0.0.0</string>" "$app/Contents/Info.plist"
if [ -f "$app/Contents/MacOS/CIWidget" ]; then pass "executable CIWidget"; else fail "executable CIWidget"; fi

# The real version matches the Windows app (the top release in CHANGELOG.md).
win=$(sed -n 's/.*public const string Version = "\([^"]*\)".*/\1/p' "$here/../windows/src/App.cs")
mac=$(sed -n 's/^let appVersion = "\(.*\)"$/\1/p' "$here/Sources/Core.swift")
if [ -n "$mac" ] && [ "$mac" = "$win" ]; then pass "macOS version $mac matches Windows"; else fail "macOS version '$mac' matches Windows '$win'"; fi

# install.sh and uninstall.sh use the same names, and uninstall keeps the config.
check "install.sh writes the LaunchAgent ai.solarity.ci-widget" "ai.solarity.ci-widget.plist" "$here/install.sh"
check "install.sh runs the self-test before installing" "CIWidget\" --self-test" "$here/install.sh"
check "uninstall.sh unloads the LaunchAgent" "launchctl bootout \"gui/\$(id -u)/ai.solarity.ci-widget\"" "$here/uninstall.sh"
if grep -q '^rm .*/\.ci-widget' "$here/uninstall.sh"; then fail "uninstall.sh keeps ~/.ci-widget"; else pass "uninstall.sh keeps ~/.ci-widget"; fi

echo "$((total - fails)) passed, $fails failed"
[ "$fails" -eq 0 ]
