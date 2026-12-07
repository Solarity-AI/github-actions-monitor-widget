#!/usr/bin/env sh
# SPDX-FileCopyrightText: 2026 Solarity AI LLC <https://solarityai.com>
# SPDX-License-Identifier: LicenseRef-Solarity-AI-Use
# Compiles macos/Sources/Core.swift and GitHub.swift with the Linux self-test runner in the swift:6.0 image and runs it.
# The AppKit parts (App.swift, main.swift) are only parsed here (no AppKit on Linux): build them on a Mac with macos/build.sh.
set -eu
here=$(cd "$(dirname "$0")/.." && pwd)
# Git Bash on Windows: hand Docker C:/... paths and stop MSYS from rewriting /src and /tmp.
if command -v cygpath >/dev/null 2>&1; then here=$(cygpath -m "$here"); export MSYS_NO_PATHCONV=1; fi
docker run --rm -v "$here:/src" -w /tmp swift:6.0 sh -c \
  'swiftc -parse /src/Sources/*.swift && echo "PASS every source file parses" &&
   swiftc -swift-version 5 -o core-test /src/Sources/Core.swift /src/Sources/GitHub.swift /src/tests/main.swift && ./core-test'
