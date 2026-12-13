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

# TC-205: the shared release updater (widget-release-update.sh at the repo root) passes its own test.
wout=$(sh "$here/../tools/widget-release-update-test.sh" "$here/../widget-release-update.sh" 2>&1)
if [ $? -eq 0 ]; then pass "TC-205 widget-release-update-test.sh passes ($(printf '%s\n' "$wout" | grep -c '^PASS ') checks)"
else fail "TC-205 widget-release-update-test.sh passes"; printf '%s\n' "$wout" | grep '^FAIL' | sed 's/^/    /'; fi

# install.sh and uninstall.sh with the hourly release check, in a copy of the repo with a fake build.sh (its app's
# self-test passes) and fake pkill, open, launchctl and gh, in a temporary home: nothing real is stopped, started,
# loaded or scheduled.
r="$tmp/repo"; ih="$tmp/home"
mkdir -p "$r/macos" "$tmp/fakes" "$ih"
cp "$here/install.sh" "$here/uninstall.sh" "$r/macos/"
cp "$here/../widget-release-update.sh" "$here/../CHANGELOG.md" "$r/"
printf '#!/bin/bash\nd="$(cd "$(dirname "$0")" && pwd)/build/CI Widget.app/Contents/MacOS"\nmkdir -p "$d"\nprintf "#!/bin/sh\\nexit 0\\n" > "$d/CIWidget"\nchmod +x "$d/CIWidget"\n' > "$r/macos/build.sh"
for t in pkill open launchctl; do printf '#!/bin/sh\nexit 0\n' > "$tmp/fakes/$t"; done
printf '#!/bin/sh\necho tok\n' > "$tmp/fakes/gh"
chmod +x "$r/macos/"*.sh "$tmp/fakes/"*
upcfg="$tmp/updates/ci-widget/config"
mrun() {   # mrun <install|uninstall> [state home]
  HOME=$ih PATH="$tmp/fakes:$PATH" SOLARITY_WIDGET_UPDATE_NO_TASK=1 SOLARITY_WIDGET_UPDATE_PLATFORM=macos \
    SOLARITY_WIDGET_UPDATE_HOME="${2:-$tmp/updates}" bash "$r/macos/$1.sh" 2>&1
}
# TC-206: a good install turns on the hourly release check with this repo's values and version.
iout=$(mrun install); irc=$?
got="$(sed -n 's/^version=//p' "$upcfg" 2>/dev/null)|$(sed -n 's/^repo=//p' "$upcfg" 2>/dev/null)|$(sed -n 's/^installer=//p' "$upcfg" 2>/dev/null)"
if [ "$irc" -eq 0 ] && [ "$got" = "$mac|Solarity-AI/github-actions-monitor-widget|macos/install.sh" ] && printf '%s' "$iout" | grep -q "Hourly release check is on"; then
  pass "TC-206 install.sh registers the release check for $mac"
else fail "TC-206 install.sh registers the release check for $mac (exit $irc, got '$got')"; printf '%s\n' "$iout" | sed 's/^/    /'; fi
# TC-208: the uninstaller turns the release check off, through the repo's updater or, without it, the copy in the
# state folder; with nothing registered it still succeeds.
off() {   # off <how>: the release check was on before the uninstall and is off after it
  was=no; [ -f "$upcfg" ] && was=yes
  mrun uninstall >/dev/null
  if [ "$was" = yes ] && [ ! -d "$tmp/updates/ci-widget" ]; then pass "TC-208 uninstall.sh turns the release check off ($1)"
  else fail "TC-208 uninstall.sh turns the release check off ($1; registered before: $was)"; fi
}
off "repo updater"
mrun install >/dev/null
mv "$r/widget-release-update.sh" "$tmp/updater.sh"
off "state folder copy"
mrun uninstall >/dev/null; urc=$?
if [ "$urc" -eq 0 ]; then pass "TC-208 uninstall.sh with nothing registered still succeeds"; else fail "TC-208 uninstall.sh with nothing registered still succeeds (exit $urc)"; fi
mv "$tmp/updater.sh" "$r/widget-release-update.sh"
# TC-207: a release check that cannot be turned on only warns: the install itself succeeds.
: > "$tmp/not-a-folder"
iout=$(mrun install "$tmp/not-a-folder"); irc=$?
if [ "$irc" -eq 0 ] && printf '%s' "$iout" | grep -q "hourly release check could not be turned on" && printf '%s' "$iout" | grep -q "CI Widget installed"; then
  pass "TC-207 a failing release check registration only warns; install.sh exits 0"
else fail "TC-207 a failing release check registration only warns; install.sh exits 0 (got $irc)"; printf '%s\n' "$iout" | sed 's/^/    /'; fi

echo "$((total - fails)) passed, $fails failed"
[ "$fails" -eq 0 ]
