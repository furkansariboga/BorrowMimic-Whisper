#!/bin/bash
# The mod starts this by itself when the game runs in CrossOver. It runs the listening program directly on macOS.
# Usage: run-mac.sh <port> <token> <model> <threads> <python>
here="$(cd "$(dirname "$0")" && pwd)"
# A clean environment: CrossOver's own library settings must not reach Python. The token goes in by file
# descriptor, so it does not appear in the list of running programs for longer than this script lives.
exec env -i HOME="$HOME" PATH="/usr/bin:/bin" LANG="en_US.UTF-8" \
    "$5" -I "$here/listener.py" --model "$3" --threads "$4" --connect "$1" <<< "$2" > /dev/null 2> "$here/mac.log"
