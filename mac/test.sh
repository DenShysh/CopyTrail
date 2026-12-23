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

# Only on request (mac/test.sh --accents), after changes to colours: pictures of the list with every accent colour of macOS
# (-1 graphite, 0 red, 1 orange, 2 yellow, 3 green, 4 blue, 5 purple, 6 pink).
# The argument changes the colour for this process only, not the system setting.
# A bare -1 would be read as another option, so the number is passed as a property list.
[ "${1:-}" = "--accents" ] || exit 0
for ACCENT in -1 0 1 2 3 4 5 6; do
  ./build-test/selftest build-test -AppleAccentColor "<integer>$ACCENT</integer>" | grep -E "^accent|FAIL"
done
