#!/usr/bin/env sh
# SPDX-FileCopyrightText: 2026 Solarity AI LLC <https://solarityai.com>
# SPDX-License-Identifier: LicenseRef-Solarity-AI-Use
# Disables and removes the CI Widget GNOME Shell extension. Your config in ~/.ci-widget stays, as on Windows.
uuid=ciwidget@solarity-ai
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
printf '\033[32m✅ CI Widget removed. Your config in ~/.ci-widget stays.\033[0m\n'
