#!/bin/bash
# SPDX-FileCopyrightText: 2026 Solarity AI LLC <https://solarityai.com>
# SPDX-License-Identifier: LicenseRef-Solarity-AI-Use
# Builds CI Widget, copies it to ~/Applications, starts it at login and starts it now.
# It reads GitHub with your gh sign-in (or the token_env of an account in ~/.ci-widget/config.json).
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
green=$'\e[32m'; red=$'\e[31m'; yellow=$'\e[33m'; off=$'\e[0m'
"$here/build.sh"
"$here/build/CI Widget.app/Contents/MacOS/CIWidget" --self-test >/dev/null || { echo "${red}❌ self-test failed${off}"; exit 1; }
pkill -x CIWidget 2>/dev/null || true
mkdir -p "$HOME/Applications"
rm -rf "$HOME/Applications/CI Widget.app"
cp -R "$here/build/CI Widget.app" "$HOME/Applications/"
app="$HOME/Applications/CI Widget.app/Contents/MacOS/CIWidget"
plist="$HOME/Library/LaunchAgents/ai.solarity.ci-widget.plist"
mkdir -p "$(dirname "$plist")"
cat > "$plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict>
  <key>Label</key><string>ai.solarity.ci-widget</string>
  <key>ProgramArguments</key><array><string>${app}</string></array>
  <key>RunAtLoad</key><true/>
  <key>ProcessType</key><string>Interactive</string>
</dict></plist>
PLIST
gh=""
for d in $(printf '%s' "${PATH:-}" | tr ':' ' ') /opt/homebrew/bin /usr/local/bin; do
  if [ -x "$d/gh" ]; then gh="$d/gh"; break; fi
done
if [ -z "$gh" ]; then
  echo "${yellow}⚠ GitHub CLI (gh) is not installed: run brew install gh, then gh auth login (or set token_env in ~/.ci-widget/config.json).${off}"
elif ! "$gh" auth token >/dev/null 2>&1; then
  echo "${yellow}⚠ gh is not signed in: run gh auth login.${off}"
else
  echo "${green}✅ gh is signed in.${off}"
fi
open "$HOME/Applications/CI Widget.app"
echo "${green}✅ CI Widget installed in ~/Applications and starts at login. Look for the CI pill in the menu bar.${off}"
