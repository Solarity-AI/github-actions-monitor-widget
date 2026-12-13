#!/bin/bash
# SPDX-FileCopyrightText: 2026 Solarity AI LLC <https://solarityai.com>
# SPDX-License-Identifier: LicenseRef-Solarity-AI-Use
# Stops CI Widget and removes the app and its login item. Your config in ~/.ci-widget stays.
# Turn the hourly release check off first, through the repo's updater or the copy it keeps in its state folder.
# Nothing registered is fine: --unregister then has nothing to remove.
here="$(cd "$(dirname "$0")" && pwd)"
updater="$here/../widget-release-update.sh"
[ -f "$updater" ] || updater="${SOLARITY_WIDGET_UPDATE_HOME:-$HOME/Library/Application Support/Solarity/widget-updates}/ci-widget/widget-release-update.sh"
if [ -f "$updater" ]; then sh "$updater" --unregister --widget "CI Widget" >/dev/null 2>&1 || true; fi
# Unload the login agent first: otherwise launchd keeps the job loaded until the next logout.
launchctl bootout "gui/$(id -u)/ai.solarity.ci-widget" 2>/dev/null || true
pkill -x CIWidget 2>/dev/null || true
rm -rf "$HOME/Applications/CI Widget.app" "$HOME/Library/LaunchAgents/ai.solarity.ci-widget.plist"
echo $'\e[32m✅ CI Widget and its hourly release check removed. Your config stays in ~/.ci-widget (delete that folder to remove it too).\e[0m'
