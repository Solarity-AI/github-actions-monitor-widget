#!/usr/bin/env sh
# SPDX-FileCopyrightText: 2026 Solarity AI LLC <https://solarityai.com>
# SPDX-License-Identifier: LicenseRef-Solarity-AI-Use
# Disables and removes the CI Widget GNOME Shell extension. Your config in ~/.ci-widget stays, as on Windows.
uuid=ciwidget@solarity-ai
# Turn the hourly release check off first, through the repo's updater or the copy it keeps in its state folder.
# Nothing registered is fine: --unregister then has nothing to remove.
here=$(cd "$(dirname "$0")" && pwd)
updater="$here/../widget-release-update.sh"
[ -f "$updater" ] || updater="${SOLARITY_WIDGET_UPDATE_HOME:-${XDG_STATE_HOME:-$HOME/.local/state}/solarity/widget-updates}/ci-widget/widget-release-update.sh"
if [ -f "$updater" ]; then sh "$updater" --unregister --widget "CI Widget" >/dev/null 2>&1 || true; fi
gnome-extensions disable "$uuid" 2>/dev/null || true
# install.sh may have added the uuid to the enabled list itself (when GNOME couldn't enable it yet): take it out.
list=$(gsettings get org.gnome.shell enabled-extensions 2>/dev/null || true)
case "$list" in
  *"'$uuid'"*)
    new=$(printf '%s' "$list" | sed "s/'$uuid'//; s/\[, */[/; s/, *, */, /; s/, *\]/]/")
    [ "$new" = "[]" ] && new="@as []"
    gsettings set org.gnome.shell enabled-extensions "$new" 2>/dev/null || true ;;
esac
rm -rf "${XDG_DATA_HOME:-$HOME/.local/share}/gnome-shell/extensions/$uuid"
printf '\033[32m✅ CI Widget and its hourly release check removed. Your config in ~/.ci-widget stays.\033[0m\n'
