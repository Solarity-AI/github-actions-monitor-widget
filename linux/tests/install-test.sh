#!/usr/bin/env sh
# SPDX-FileCopyrightText: 2026 Solarity AI LLC <https://solarityai.com>
# SPDX-License-Identifier: LicenseRef-Solarity-AI-Use
# Runs linux/install.sh against fake gnome-shell, gnome-extensions and gsettings in a temporary home.
set -u
here=$(cd "$(dirname "$0")/.." && pwd)
tmp=$(mktemp -d); fails=0
mkdir -p "$tmp/bin"
check() { if printf '%s' "$2" | grep -q "$3"; then echo "PASS $1"; else echo "FAIL $1"; fails=$((fails + 1)); fi; }
fake() {   # fake <state> <enable exit code> <gnome-shell version>
  printf '#!/bin/sh\ncase "$1" in info) echo "  State: %s";; enable) exit %s;; esac\n' "$1" "$2" > "$tmp/bin/gnome-extensions"
  printf '#!/bin/sh\necho "GNOME Shell %s"\n' "$3" > "$tmp/bin/gnome-shell"
  printf '#!/bin/sh\nf=%s/gsettings.txt\ncase "$1" in get) cat "$f" 2>/dev/null || echo "@as []";; set) echo "$4" > "$f";; esac\n' "$tmp" > "$tmp/bin/gsettings"
  chmod +x "$tmp/bin/"*
}
run() { HOME=$tmp XDG_DATA_HOME=$tmp/share PATH="$tmp/bin:$PATH" sh "$here/install.sh" 2>&1; }
ext=$tmp/share/gnome-shell/extensions/ciwidget@solarity-ai
# The hourly release check registers into a temporary state folder and never touches systemd or the crontab.
export SOLARITY_WIDGET_UPDATE_NO_TASK=1 SOLARITY_WIDGET_UPDATE_HOME="$tmp/updates"
upcfg=$tmp/updates/ci-widget/config
version=$(sed -n "s/^export const VERSION = '\(.*\)';\$/\1/p" "$here/gnome-extension/ciwidget@solarity-ai/model.js")

# TC-205: the shared release updater (widget-release-update.sh at the repo root) passes its own test.
wout=$(sh "$here/../tools/widget-release-update-test.sh" "$here/../widget-release-update.sh" 2>&1); wrc=$?
check "TC-205 widget-release-update-test.sh passes ($(printf '%s\n' "$wout" | grep -c '^PASS ') checks)" "$wrc" "^0$"
[ "$wrc" -eq 0 ] || printf '%s\n' "$wout" | grep '^FAIL' | sed 's/^/    /'

fake INITIALIZED 0 46.2
out=$(run)
check "first install says Enabled" "$out" "Enabled"
check "GNOME 46 gets the ES-module source" "$(cat "$ext/extension.js")" "^import GLib from"
# TC-206: a good install turns on the hourly release check with this repo's values and version.
check "TC-206 a good install says the hourly release check is on" "$out" "Hourly release check is on"
check "TC-206 a good install registers the release check for $version" \
  "$(sed -n 's/^version=//p' "$upcfg" 2>/dev/null)|$(sed -n 's/^repo=//p' "$upcfg" 2>/dev/null)|$(sed -n 's/^installer=//p' "$upcfg" 2>/dev/null)" \
  "^$version|Solarity-AI/github-actions-monitor-widget|linux/install.sh$"
fake ACTIVE 0 46.2
out=$(run)
check "reinstall while active asks for a log-out" "$out" "Log out and back in to load the new version"

# GNOME 42-44 load only legacy modules.
rm -rf "$tmp/share"
fake "" 1 42.9
out=$(run)
check "GNOME 42 converts the extension" "$out" "Converted for GNOME 42"
check "GNOME 42 copy defines init()" "$(cat "$ext/extension.js")" "^function init()"
check "GNOME 42 copy has no import lines" "$(grep -c '^import ' "$ext/extension.js")" "^0$"
check "a new extension is added to the enabled list" "$(cat "$tmp/gsettings.txt")" "\['ciwidget@solarity-ai'\]"
echo "['other@acme.test']" > "$tmp/gsettings.txt"; rm -rf "$tmp/share"
out=$(run)
check "the enabled list keeps other extensions" "$(cat "$tmp/gsettings.txt")" "\['other@acme.test', 'ciwidget@solarity-ai'\]"
check "it says to log out once" "$out" "Log out and back in once"
fake "" 1 41.0
out=$(run)
check "GNOME 41 is refused" "$out" "too old"

# GNOME refuses an extension whose metadata doesn't list its version; don't claim success there.
fake "" 0 50.1
rm -rf "$tmp/updates"
out=$(run)
check "GNOME newer than metadata is refused" "$out" "newer than this CI Widget supports"
check "TC-206 a refused install turns on no release check" "$([ -f "$upcfg" ] && echo registered || echo none)" "^none$"

# TC-207: a release check that cannot be turned on only warns: the install itself succeeds.
fake INITIALIZED 0 46.2
: > "$tmp/not-a-folder"
out=$(SOLARITY_WIDGET_UPDATE_HOME="$tmp/not-a-folder" run); rc=$?
check "TC-207 a failing release check registration only warns" "$out" "hourly release check could not be turned on"
check "TC-207 a failing release check registration still exits 0 (got $rc)" "$rc" "^0$"
check "TC-207 a failing release check registration still installs the extension" "$out" "Enabled"

# GNOME keeps the module it loaded in every state after a disable (INACTIVE on 45+, DISABLED on 42-44).
for st in INACTIVE DISABLED ERROR; do
  fake "$st" 0 46.2
  out=$(run)
  check "reinstall in state $st asks for a log-out" "$out" "Log out and back in to load the new version"
done

# a failed legacy conversion leaves the working install in place instead of an empty folder.
rm -rf "$tmp/share"
fake INITIALIZED 0 46.2
run >/dev/null
printf '#!/bin/sh\nexit 1\n' > "$tmp/bin/gjs"; chmod +x "$tmp/bin/gjs"
fake ACTIVE 0 42.9
run >/dev/null
check "a failed conversion keeps the installed copy" "$(cat "$ext/extension.js" 2>/dev/null)" "^import GLib from"
rm -f "$tmp/bin/gjs"

# uninstall takes the uuid out of the enabled list that install.sh may have written.
echo "['other@acme.test', 'ciwidget@solarity-ai']" > "$tmp/gsettings.txt"
mkdir -p "$tmp/.ci-widget"; echo '{}' > "$tmp/.ci-widget/config.json"
HOME=$tmp XDG_DATA_HOME=$tmp/share PATH="$tmp/bin:$PATH" sh "$here/uninstall.sh" >/dev/null 2>&1
check "uninstall keeps other extensions only" "$(cat "$tmp/gsettings.txt")" "^\['other@acme.test'\]$"
check "uninstall removes the extension folder" "$([ -d "$ext" ] && echo kept || echo gone)" "gone"
check "uninstall keeps the config in ~/.ci-widget" "$([ -f "$tmp/.ci-widget/config.json" ] && echo kept || echo gone)" "kept"

# TC-208: the uninstaller turns the release check off, through the repo's updater or, without it, the copy in the
# state folder; with nothing registered it still succeeds.
fake INITIALIZED 0 46.2
run >/dev/null
check "TC-208 the install before the uninstall registered the release check" "$([ -f "$upcfg" ] && echo registered || echo none)" "^registered$"
HOME=$tmp XDG_DATA_HOME=$tmp/share PATH="$tmp/bin:$PATH" sh "$here/uninstall.sh" >/dev/null 2>&1
check "TC-208 uninstall turns the release check off (repo updater)" "$([ -d "$tmp/updates/ci-widget" ] && echo kept || echo gone)" "^gone$"
mkdir -p "$tmp/lone/linux"; cp "$here/uninstall.sh" "$tmp/lone/linux/uninstall.sh"
run >/dev/null
HOME=$tmp XDG_DATA_HOME=$tmp/share PATH="$tmp/bin:$PATH" sh "$tmp/lone/linux/uninstall.sh" >/dev/null 2>&1
check "TC-208 uninstall turns the release check off (state folder copy)" "$([ -d "$tmp/updates/ci-widget" ] && echo kept || echo gone)" "^gone$"
HOME=$tmp XDG_DATA_HOME=$tmp/share PATH="$tmp/bin:$PATH" sh "$tmp/lone/linux/uninstall.sh" >/dev/null 2>&1; rc=$?
check "TC-208 uninstall with nothing registered still succeeds (got $rc)" "$rc" "^0$"

# The widget needs gh (or token_env) and curl: install.sh says what is missing.
rm -f "$tmp/bin/gh"
fake INITIALIZED 0 46.2
out=$(PATH="$tmp/bin:/usr/bin:/bin" run)
if command -v gh >/dev/null 2>&1; then echo "SKIP missing gh is reported (gh is installed here)"; else check "missing gh is reported" "$out" "GitHub CLI (gh) is not installed"; fi
printf '#!/bin/sh\nexit 1\n' > "$tmp/bin/gh"; chmod +x "$tmp/bin/gh"
check "gh signed out is reported" "$(run)" "gh is not signed in"
printf '#!/bin/sh\necho tok\n' > "$tmp/bin/gh"; chmod +x "$tmp/bin/gh"
check "gh signed in is confirmed" "$(run)" "gh is signed in"

rm -rf "$tmp"
echo "$fails failed"
[ "$fails" -eq 0 ]
