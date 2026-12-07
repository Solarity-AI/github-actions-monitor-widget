#!/usr/bin/env sh
# SPDX-FileCopyrightText: 2026 Solarity AI LLC <https://solarityai.com>
# SPDX-License-Identifier: LicenseRef-Solarity-AI-Use
# The repo's 1 verify command: sh tools/verify.sh [privacy|windows|windows-core|linux|macos|macos-core ...]
# With no argument it runs every check this machine can run; CI calls it with 1 check per job.
#   privacy       tools/privacy-check.sh: no private machine, runner or repo names in tracked files (runs anywhere)
#   windows       windows/tests/run.ps1: build, --selftest, scripts-test.ps1 (needs Windows)
#   windows-core  windows/tests/run.ps1 -SkipScripts: build and --selftest only, the fast loop for windows/src (needs Windows)
#   linux         linux/tests/run-docker.sh: the GNOME extension tests in Docker (GNOME 46+ and 42 images)
#   macos-core    macos/tests/run-docker.sh (the Swift core's self-test in Docker) and macos/tests/build-test.sh
#   macos         macos/build.sh, the app's --self-test and macos/tests/build-test.sh (needs a Mac; no GitHub calls)
# Prints PASS, FAIL or SKIP per check, then 1 "verify:" line with every result (the last line, so a cut-off
# output still shows them all), and exits non-zero when any check fails.
set -u
root=$(cd "$(dirname "$0")/.." && pwd)
cd "$root" || exit 1
os=$(uname -s)
case "$os" in MINGW*|MSYS*|CYGWIN*) win=1 ;; *) win=0 ;; esac
# A Docker Desktop that is installed but not answering makes `docker info` wait forever: give it 15 s where a timeout
# command exists (macOS has none by default). The answer is kept, so the probe runs at most once.
docker_state=
has_docker() {
  if [ -z "$docker_state" ]; then
    docker_state=no
    if command -v docker >/dev/null 2>&1; then
      if command -v timeout >/dev/null 2>&1; then
        timeout 15 docker info >/dev/null 2>&1 && docker_state=yes
      else
        docker info >/dev/null 2>&1 && docker_state=yes
      fi
    fi
  fi
  [ "$docker_state" = yes ]
}
no_docker="Docker not found or not answering within 15 s"
summary=
if [ $# -eq 0 ]; then
  set -- privacy
  if [ "$win" = 1 ]; then set -- "$@" windows; else echo "SKIP windows (needs Windows)"; summary="$summary, SKIP windows"; fi
  if [ "$os" = Darwin ]; then set -- "$@" macos; else echo "SKIP macos (needs a Mac)"; summary="$summary, SKIP macos"; fi
  if has_docker; then set -- "$@" linux macos-core; else echo "SKIP linux, macos-core ($no_docker)"; summary="$summary, SKIP linux, SKIP macos-core"; fi
fi
fails=0
for p in "$@"; do
  echo "== $p"
  case "$p" in
    privacy) sh tools/privacy-check.sh ;;
    windows) powershell -NoProfile -ExecutionPolicy Bypass -File windows/tests/run.ps1 ;;
    windows-core) powershell -NoProfile -ExecutionPolicy Bypass -File windows/tests/run.ps1 -SkipScripts ;;
    linux) if has_docker; then sh linux/tests/run-docker.sh; else echo "$no_docker"; false; fi ;;
    macos-core) if has_docker; then sh macos/tests/run-docker.sh && sh macos/tests/build-test.sh; else echo "$no_docker"; false; fi ;;
    macos)
      bin="macos/build/CI Widget.app/Contents/MacOS/CIWidget"
      ./macos/build.sh && "$bin" --self-test && sh macos/tests/build-test.sh ;;
    *) echo "unknown check: $p"; false ;;
  esac
  if [ $? -eq 0 ]; then r="PASS $p"; else r="FAIL $p"; fails=$((fails + 1)); fi
  echo "$r"
  summary="$summary, $r"
done
echo "verify: ${summary#, }"
[ "$fails" -eq 0 ]
