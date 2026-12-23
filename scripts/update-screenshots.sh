#!/usr/bin/env bash
# Renders the frames the README shows and copies them into screenshots/. Linux
# only: other systems draw text differently, so the pictures would change with
# the machine. Copies nothing unless every published frame was rendered.
set -euo pipefail

if [ $# -ne 0 ]; then
    echo "usage: scripts/update-screenshots.sh" >&2
    exit 2
fi
if [ "$(uname -s)" != "Linux" ]; then
    echo "FAIL: screenshots are rendered on Linux only" >&2
    exit 1
fi
cd "$(git rev-parse --show-toplevel)"
bash scripts/gate.sh --filter "Category=PublishedFrame"

frames="TestResults/visual"
list="$frames/published-frames.txt"
if [ ! -s "$list" ]; then
    echo "FAIL: no list of published frames at $list" >&2
    exit 1
fi
while read -r id _; do
    if [ ! -s "$frames/$id.png" ]; then
        echo "FAIL: frame $id was not rendered" >&2
        exit 1
    fi
done <"$list"
while read -r id file; do
    cp "$frames/$id.png" "screenshots/$file"
    echo "screenshots/$file"
done <"$list"
