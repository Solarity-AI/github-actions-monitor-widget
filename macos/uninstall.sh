#!/bin/bash
# SPDX-FileCopyrightText: 2026 Solarity AI LLC <https://solarityai.com>
# SPDX-License-Identifier: LicenseRef-Solarity-AI-Use
# Stops CI Widget and removes the app and its login item. Your config in ~/.ci-widget stays.
# Unload the login agent first: otherwise launchd keeps the job loaded until the next logout.
launchctl bootout "gui/$(id -u)/ai.solarity.ci-widget" 2>/dev/null || true
pkill -x CIWidget 2>/dev/null || true
rm -rf "$HOME/Applications/CI Widget.app" "$HOME/Library/LaunchAgents/ai.solarity.ci-widget.plist"
echo $'\e[32m✅ CI Widget removed. Your config stays in ~/.ci-widget (delete that folder to remove it too).\e[0m'
