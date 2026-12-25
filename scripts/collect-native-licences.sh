#!/usr/bin/env bash
# Collects what has to go with the picture library's file: the licence text of
# every part inside it, and the sources of all these parts, because the LGPL asks
# for everything that is needed to build the file again. Of the runtimes, which
# the compilers put in, only the texts are kept. licenses/native-components.json
# names each part, its address, its SHA-256 and its licence files; the Rust
# packages come from the Cargo.lock in librsvg's own archive. Stops at a failed download, a wrong hash or a
# missing text, and the output folder appears only when everything is there.
# Runs on Linux and in Git Bash on Windows.
set -euo pipefail
export LC_ALL=C

usage() {
    echo "usage: scripts/collect-native-licences.sh <new-folder>" >&2
    exit 2
}

fail() {
    echo "FAIL: $*" >&2
    exit 1
}

if [ $# -ne 1 ] || [ -z "$1" ]; then
    usage
fi
case "$1" in
*\\*) fail "write the folder with / instead of \\: $1" ;;
esac
for tool in awk curl find grep gzip jq sha256sum sort tar xargs xz; do
    command -v "$tool" >/dev/null || fail "$tool is not installed"
done

root=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
manifest="$root/licenses/native-components.json"
parent=$(cd "$(dirname "$1")" && pwd)
out="$parent/$(basename "$1")"
[ ! -e "$out" ] || fail "$out is there already"

work=$(mktemp -d "$parent/.native-licences.XXXXXX")
trap 'rm -rf "$work"' EXIT
result="$work/result"
texts="$result/licenses/native"
sources="$result/sources"
mkdir -p "$texts" "$sources/rust" "$work/unpacked" "$work/crates"

# jq ends its lines with CR LF on Windows.
query() {
    jq -r "$1" "$manifest" | tr -d '\r'
}

# download <list of "sha256 file address"> <folder>: fetches 30 files a call, since Windows limits a command's length.
# A server may ask for a pause of any length before the next try, or send a file drop by drop: no try starts after
# five minutes, and none lasts longer than ten.
download() {
    awk -v dir="$2" '{ print "--output"; print dir "/" $2; print $3 }' "$1" |
        xargs -d '\n' -n 90 curl --fail --location --silent --show-error \
            --proto '=https' --proto-redir '=https' --parallel --parallel-max 8 \
            --retry 5 --retry-all-errors --retry-max-time 300 --max-time 600 --connect-timeout 30 --speed-limit 1024 --speed-time 60 \
            --write-out '%{onerror}%{stderr}not fetched: %{url}\n' ||
        fail "a download failed"
    awk '{ print $1 " *" $2 }' "$1" >"$1.sha256"
    (cd "$2" && sha256sum --check --quiet --strict "$1.sha256") || fail "a file is not the one its SHA-256 names"
}

# unpack <archive> <list of files> <new folder>: takes only the listed files, their names without the archive's one top
# folder, and only regular files with content.
unpack() {
    local file
    mkdir "$3"
    sed 's|^|*/|' "$2" >"$work/patterns"
    tar --force-local --no-same-permissions --strip-components=1 --wildcards --no-wildcards-match-slash \
        -xf "$1" -C "$3" -T "$work/patterns" || fail "$(basename "$1") lacks a file named above"
    while IFS= read -r file; do
        if [ ! -f "$3/$file" ] || [ -L "$3/$file" ] || [ ! -s "$3/$file" ]; then
            fail "$(basename "$1"): $file is not a file with text"
        fi
    done <"$2"
}

echo "== 1 parts"
query '(.parts + .runtimes + .buildFiles)[] | select(.file) | "\(.sha256) \(.file) \(.url)"' >"$work/parts"
mkdir "$work/parts.d"
download "$work/parts" "$work/parts.d"

echo "== 2 their licence texts"
# One line for each text: part, archive, path below the archive's one top folder.
# shellcheck disable=SC2016 # the variables are jq's
query '(.parts | map(select(.file) | {key: .name, value: .file}) | from_entries) as $archives
    | (.parts + .runtimes)[]
    | (.file // $archives[.within // ""] // error("\(.name) has no archive")) as $archive
    | "\(.name) \($archive) \(.licenceFiles[]? // error("\(.name) names no licence file"))"' >"$work/texts"
while read -r archive; do
    awk -v archive="$archive" '$2 == archive { print $3 }' "$work/texts" >"$work/chosen"
    case "$archive" in
        *.tar.gz | *.tar.xz) unpack "$work/parts.d/$archive" "$work/chosen" "$work/unpacked/$archive" ;;
        *)
            # The address leads to the text itself.
            mkdir "$work/unpacked/$archive"
            cp "$work/parts.d/$archive" "$work/unpacked/$archive/"
            ;;
    esac
done < <(cut -d ' ' -f 2 "$work/texts" | sort -u)
while read -r part archive file; do
    mkdir -p "$(dirname "$texts/$part/$file")"
    cat "$work/unpacked/$archive/$file" >"$texts/$part/$file"
done <"$work/texts"

query '(.parts + .buildFiles)[] | select(.file) | .file' >"$work/sources"
while read -r file; do
    cp "$work/parts.d/$file" "$sources/"
done <"$work/sources"
cp "$manifest" "$sources/"

echo "== 3 Rust packages"
owner=$(query '.rustPackages.lockOf')
lock_archive=$(query ".parts[] | select(.name == \"$owner\") | .file")
owner_version=$(query ".parts[] | select(.name == \"$owner\") | .version")
[ -n "$lock_archive" ] || fail "no part named $owner"
echo Cargo.lock >"$work/chosen"
unpack "$work/parts.d/$lock_archive" "$work/chosen" "$work/lock"
# Packages without a source are librsvg's own. Any other origin than crates.io would be left out unseen, so it stops here.
awk '
    function flush() {
        if (source == "") return
        if (source != "registry+https://github.com/rust-lang/crates.io-index" || name !~ /^[A-Za-z0-9_-]+$/ ||
            version !~ /^[0-9A-Za-z.+-]+$/ || length(sum) != 64 || sum !~ /^[0-9a-f]+$/) {
            print "FAIL: Cargo.lock has a package this script cannot fetch: " name " " version " " source >"/dev/stderr"
            exit bad = 1
        }
        address = version
        gsub(/\+/, "%2B", address)
        print sum, name "-" version ".crate", "https://static.crates.io/crates/" name "/" name "-" address ".crate", name, version
    }
    { sub(/\r$/, ""); value = $3; gsub(/"/, "", value) }
    $0 == "[[package]]" { flush(); name = version = source = sum = "" }
    /^name = / { name = value }
    /^version = / { version = value }
    /^source = / { source = value }
    /^checksum = / { sum = value }
    END { if (!bad) flush(); exit bad }
' "$work/lock/Cargo.lock" >"$work/crates.all"
[ -s "$work/crates.all" ] || fail "Cargo.lock names no package"
cut -d ' ' -f 1-3 "$work/crates.all" >"$work/crates.list"
download "$work/crates.list" "$sources/rust"

echo "== 4 their licence texts"
while read -r _ crate _; do
    tar --force-local -tzf "$sources/rust/$crate" | sed 's|^[^/]*/||' >"$work/members"
    # A package that brings no licence file may still name its holders in AUTHORS.
    grep -iE '(^|/)(licen[cs]es?|copying|copyright|unlicense|notice|patents)([-._][^/]*)?$' "$work/members" |
        grep -vE '\.rs$' >"$work/chosen" || grep -x AUTHORS "$work/members" >"$work/chosen" || true
    echo Cargo.toml >>"$work/chosen"
    unpack "$sources/rust/$crate" "$work/chosen" "$work/crates/${crate%.crate}"
done <"$work/crates.list"

query '.rustPackages.texts | to_entries[] | "\(.key) \(.value)"' >"$work/standard"
awk '{ print $4, $5 }' "$work/crates.all" >"$work/names"
(cd "$work/crates" && find . -type f ! -name Cargo.toml -print0 | sort -z | xargs -0 sha256sum) >"$work/hashes"
awk -v dir="$work/crates" -v owner="$owner $owner_version" '
    function quoted(text) { gsub(/^[^"]*"|"[^"]*$/, "", text); gsub(/", *"/, ", ", text); return text }
    # What the package says about itself: the licence and the authors, which may stand on several lines.
    function describe(id,    path, line, table, open) {
        path = dir "/" id "/Cargo.toml"
        while ((getline line <path) > 0) {
            sub(/\r$/, "", line)
            if (line ~ /^\[/) table = line
            if (table != "[package]") continue
            if (line ~ /^license *=/) licence[id] = quoted(line)
            if (line ~ /^authors *=/) open = 1
            if (open && line ~ /"/) authors[id] = authors[id] (authors[id] == "" ? "" : ", ") quoted(line)
            if (line ~ /\] *$/) open = 0
        }
        close(path)
        if (licence[id] == "") licence[id] = "(none stated)"
    }
    function copy(path,    line) {
        while ((getline line <path) > 0) { sub(/\r$/, "", line); print line }
        close(path)
    }
    function rule() { print ""; print "================================================================================" }
    FILENAME ~ /names$/ { id = $1 "-" $2; ids[++count] = id; label[id] = $1 " " $2; describe(id); next }
    FILENAME ~ /standard$/ { standard[$1] = $2; order[++kinds] = $1; next }
    {
        hash = substr($0, 1, 64)
        path = substr($0, 67)
        split(path, step, "/")
        file = path
        sub(/^\.\/[^\/]*\//, "", file)
        if (file != "AUTHORS") has[step[2]] = 1
        if (!(hash in first)) { first[hash] = path; text[++distinct] = hash }
        users[hash] = users[hash] "  " label[step[2]] ", " file "\n"
    }
    END {
        print "Rust packages in the picture library"
        print ""
        print owner " is a part of the picture library and is built with packages from crates.io."
        print "These are the " count " its Cargo.lock names. Some of them serve only its tests or other"
        print "systems. First comes the licence each package states in its Cargo.toml, then the"
        print "texts the packages bring; a text that several packages share is here once."
        print ""
        for (i = 1; i <= count; i++) {
            print "  " label[ids[i]] ": " licence[ids[i]]
            if (!(ids[i] in has)) bare[++without] = ids[i]
        }
        rule()
        print "Packages without a licence file"
        print ""
        print "These " without + 0 " bring no text. Their Cargo.toml states the licence and the authors below."
        print "The standard text of each licence follows this list."
        print ""
        for (i = 1; i <= without; i++) {
            id = bare[i]
            print "  " label[id] ": " licence[id] (authors[id] == "" ? "" : "; authors: " authors[id])
            terms = split(licence[id], term, / OR | *\/ */)
            known = 0
            for (j = 1; j <= terms; j++) if (term[j] in standard) { known = 1; wanted[term[j]] = 1 }
            if (!known) {
                print "FAIL: " label[id] " has no licence file, and the manifest names no text for: " licence[id] >"/dev/stderr"
                exit 1
            }
        }
        for (i = 1; i <= kinds; i++) {
            if (!(order[i] in wanted)) continue
            path = dir "/" standard[order[i]]
            if ((getline line <path) <= 0) {
                print "FAIL: no text for " order[i] ": " standard[order[i]] " is not among the packages" >"/dev/stderr"
                exit 1
            }
            close(path)
            rule()
            print "Standard text of " order[i]
            print ""
            copy(path)
        }
        for (i = 1; i <= distinct; i++) {
            rule()
            print "Text of:"
            print users[text[i]]
            copy(dir "/" first[text[i]])
        }
    }
' "$work/names" "$work/standard" "$work/hashes" >"$texts/rust-packages.txt"

echo "== 5 result"
text_count=$(find "$texts" -type f | wc -l | tr -d ' ')
rust_count=$(wc -l <"$work/crates.list" | tr -d ' ')
source_count=$(find "$sources" -type f | wc -l | tr -d ' ')
source_kb=$(du -sk "$sources" | cut -f 1)
mv "$result" "$out"
echo "texts=$text_count rust_packages=$rust_count source_files=$source_count sources_mb=$((source_kb / 1024)) dir=$out"
