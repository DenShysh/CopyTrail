#!/bin/bash
# Compiles the app sources together with the self-test and runs it. Screenshots go to mac/build-test.
set -euo pipefail
cd "$(dirname "$0")"
rm -rf build-test
mkdir build-test
swiftc -swift-version 5 -parse-as-library -D SELFTEST -module-name CopyTrail \
  Sources/*.swift Tests/*.swift -o build-test/selftest
cp icon.png build-test/
./build-test/selftest build-test
