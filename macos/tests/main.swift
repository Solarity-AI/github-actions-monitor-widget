// SPDX-FileCopyrightText: 2026 Solarity AI LLC <https://solarityai.com>
// SPDX-License-Identifier: LicenseRef-Solarity-AI-Use
// Runs the Foundation-only core self-test on Linux: see macos/tests/run-docker.sh.
import Foundation

let r = coreSelfTest() + gitHubSelfTest()
print("\(r.passed) passed, \(r.failed) failed")
exit(r.failed == 0 ? 0 : 1)
