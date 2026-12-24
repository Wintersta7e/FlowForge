#!/usr/bin/env bash
# Builds and checks what a release offers for download: the app for Windows, the
# app for Linux, and the sources of the picture library both of them hold. The
# release workflow calls this for all but the release itself, so building and
# checking can be tried locally. Every check of a run is made and printed; one
# failure is enough for exit code 1.
set -euo pipefail
export LC_ALL=C

usage() {
    cat >&2 <<'EOF'
usage: scripts/release.sh notes <tag> <new-file>        the changelog's section for the version, which the tag must name
       scripts/release.sh build <new-folder> <natives>  the three downloads; <natives> is a folder made by
                                                        scripts/collect-native-licences.sh; Linux only
       scripts/release.sh check <folder>                checks the three downloads in the folder
       scripts/release.sh sums <folder>                 a line for each file: its SHA-256 and its name
       scripts/release.sh compare <folder> <lines>      fails unless the folder holds exactly the files of these lines
EOF
    exit 2
}

fail() {
    echo "FAIL: $*" >&2
    exit 1
}

root=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)

# property <name> <project file>
property() {
    sed -n "s|.*<$1>\(.*\)</$1>.*|\1|p" "$2" | tr -d '\r'
}

window_project="$root/src/FlowForge.UI/FlowForge.UI.csproj"
command_project="$root/src/FlowForge.CLI/FlowForge.CLI.csproj"
manifest="$root/licenses/native-components.json"
product=$(property Product "$root/Directory.Build.props")
window=$(basename "$window_project" .csproj)
command=$(property AssemblyName "$command_project")
platforms="win-x64 linux-x64"
sources_name="$product-picture-library-sources"
if [ -z "$product" ] || [ -z "$command" ]; then
    fail "the project files do not name the product and the command"
fi

# The download of a platform. It holds one folder of the same name without the ending.
download_of() {
    case "$1" in
        win-*) echo "$product-$1.zip" ;;
        *) echo "$product-$1.tar.gz" ;;
    esac
}

# The file name of a program on a platform.
program_of() {
    case "$1" in
        win-*) echo "$2.exe" ;;
        *) echo "$2" ;;
    esac
}

full_path() {
    echo "$(cd "$(dirname "$1")" && pwd)/$(basename "$1")"
}

write_notes() {
    local tag=$1 out version
    out=$(full_path "$2")
    [ ! -e "$out" ] || fail "$2 is there already"
    version=$(property Version "$root/Directory.Build.props")
    [ "$tag" = "v$version" ] || fail "the tag is $tag, but Directory.Build.props says $version"
    tr -d '\r' <"$root/CHANGELOG.md" |
        awk -v heading="## [$version] - " '
            index($0, heading) == 1 { found = 1; next }
            /^## \[/ { found = 0 }
            found { print }
        ' >"$out.new"
    if ! grep -q '[^[:space:]]' "$out.new"; then
        rm "$out.new"
        fail "CHANGELOG.md has no text under '## [$version] - <date>'"
    fi
    {
        printf '\n%s\n' "\`$(download_of win-x64)\` holds two files of Microsoft's .NET, \`coreclr.dll\` and \`Microsoft.DiaSymReader.Native.amd64.dll\`. Whoever uses the Windows download accepts Microsoft's terms for these two files. The text of these terms is in \`licenses/packages/Microsoft.NETCore.App.Runtime.win-x64/dotnet_library_license.htm\`."
        printf '\n%s\n' "\`$sources_name.zip\` holds the sources of the picture library inside the app and of the parts in it, as its licences ask. You do not need it to use the app."
    } >>"$out.new"
    mv "$out.new" "$out"
    echo "version=$version lines=$(wc -l <"$out" | tr -d ' ') file=$out"
}

# Both programs go into one folder, so a file both bring must be the same file.
same_files() {
    local name shared=0 differing=0
    (cd "$1" && find . -type f -print0) >"$work/names" || fail "$1 could not be listed"
    while IFS= read -r -d '' name; do
        [ -f "$2/$name" ] || continue
        shared=$((shared + 1))
        if ! cmp -s "$1/$name" "$2/$name"; then
            echo "FAIL: the two programs bring different files: $name" >&2
            differing=$((differing + 1))
        fi
    done <"$work/names"
    echo "shared=$shared differing=$differing"
    if [ "$shared" -eq 0 ] || [ "$differing" -gt 0 ]; then
        fail "the two programs cannot share a folder"
    fi
}

build() {
    local out natives platform folder publish_to
    [ "$(uname -s)" = Linux ] || fail "only Linux keeps the mark that a program may be started"
    out=$(full_path "$1")
    [ ! -e "$out" ] || fail "$1 is there already"
    natives=$(cd "$2" && pwd)
    if [ ! -d "$natives/licenses/native" ] || [ ! -d "$natives/sources" ]; then
        fail "$2 is not from scripts/collect-native-licences.sh"
    fi
    for tool in dotnet gzip tar zip; do
        command -v "$tool" >/dev/null || fail "$tool is not installed"
    done
    work=$(mktemp -d "$(dirname "$out")/.release.XXXXXX")
    trap 'rm -rf "$work"' EXIT
    mkdir "$work/downloads"
    # MSBuild takes an apostrophe in a path for the end of a text, unless it is written like this.
    publish_to="${work//\'/%27}"

    for platform in $platforms; do
        echo "== $platform"
        dotnet publish "$window_project" -c Release -r "$platform" --self-contained -o "$publish_to/$platform/window"
        dotnet publish "$command_project" -c Release -r "$platform" --self-contained -o "$publish_to/$platform/command"
        same_files "$work/$platform/window" "$work/$platform/command"

        folder="$work/$platform/$product-$platform"
        mv "$work/$platform/window" "$folder"
        cp -R "$work/$platform/command/." "$folder/"
        cp "$root/LICENSE" "$folder/LICENSE.txt"
        cp "$root/THIRD-PARTY-NOTICES.md" "$folder/"
        cp "$root"/licenses/{LGPL-3.0,GPL-3.0,MPL-1.1}.txt "$manifest" "$folder/licenses/"
        cp -R "$natives/licenses/native" "$folder/licenses/"

        # Packages bring files with all kinds of rights.
        find "$folder" -type d -exec chmod 755 {} +
        find "$folder" -type f -exec chmod 644 {} +
        chmod 755 "$folder/$(program_of "$platform" "$window")" "$folder/$(program_of "$platform" "$command")" \
            "$folder/$(program_of "$platform" createdump)"
        pack "$folder" "$work/downloads/$(download_of "$platform")"
    done

    echo "== sources"
    cp -R "$natives/sources" "$work/$sources_name"
    pack "$work/$sources_name" "$work/downloads/$sources_name.zip"
    mv "$work/downloads" "$out"
    ls -l "$out"
}

# pack <folder> <archive>: no archive names the user who made it.
pack() {
    case "$2" in
        *.zip) (cd "$(dirname "$1")" && zip -qrX "$2" "$(basename "$1")") ;;
        *) tar --owner=0 --group=0 --numeric-owner --sort=name -czf "$2" -C "$(dirname "$1")" "$(basename "$1")" ;;
    esac
}

unpack() {
    mkdir "$2"
    case "$1" in
        *.zip)
            if command -v unzip >/dev/null; then
                unzip -q "$1" -d "$2"
            else
                # Git Bash may have no unzip, but Windows has a tar that reads zip files.
                "$(cygpath "$SYSTEMROOT")/System32/tar.exe" -xf "$(cygpath -w "$1")" -C "$(cygpath -w "$2")"
            fi
            ;;
        *) tar --force-local -xzf "$1" -C "$2" ;;
    esac
}

failures=0
report() {
    echo "FAIL $*" >&2
    failures=$((failures + 1))
}

# has_text <folder> <path below it>: a file with content is there.
has_text() {
    [ -f "$1/$2" ] && [ -s "$1/$2" ]
}

# On Windows, Git may write the files of this repository with other line ends than the build on Linux saw.
same_text() {
    [ -f "$2" ] && cmp -s <(tr -d '\r' <"$1") <(tr -d '\r' <"$2")
}

# jq ends its lines with CR LF on Windows.
query() {
    jq -r "$1" "$2" | tr -d '\r'
}

# check_beside <label> <folder a download was unpacked to> <the one folder it should hold>
check_beside() {
    local name
    # Through a file, because a loop that reads from a command does not see it fail.
    find "$2" -mindepth 1 -maxdepth 1 ! -name "$3" | sed 's|.*/||' | sort >"$work/beside" ||
        report "$1: the unpacked download could not be listed"
    while IFS= read -r name; do
        report "$1: $name lies beside the folder $3"
    done <"$work/beside"
}

check_app() {
    local platform=$1 folder=$2 archive=$3 name file count=0 packages=0 parts=0

    for name in "$window" "$command"; do
        file=$(program_of "$platform" "$name")
        has_text "$folder" "$file" || report "$platform: the program $file is not there"
        case "$archive" in
            *.tar.gz)
                # Read from the archive, since Windows does not keep this mark on unpacked files.
                tar --force-local -tvzf "$archive" >"$work/listing"
                awk -v end="/$file" 'substr($NF, length($NF) - length(end) + 1) == end && $1 == "-rwxr-xr-x" { ok = 1 } END { exit !ok }' \
                    "$work/listing" || report "$platform: $file cannot be started, its rights are wrong"
                ;;
        esac
    done
    # The LGPL lets people put a changed library in place of ours, so it must be a file of its own.
    case "$platform" in
        win-*) file=libvips-42.dll ;;
        *) file=libvips.so.42 ;;
    esac
    has_text "$folder" "$file" || report "$platform: the picture library $file is not there"

    same_text "$root/LICENSE" "$folder/LICENSE.txt" || report "$platform: LICENSE.txt is not there or not ours"
    same_text "$root/THIRD-PARTY-NOTICES.md" "$folder/THIRD-PARTY-NOTICES.md" || report "$platform: THIRD-PARTY-NOTICES.md is not there or not ours"
    cmp -s "$manifest" "$folder/licenses/native-components.json" || report "$platform: licenses/native-components.json is not there or not ours"

    # shellcheck disable=SC2016 # the marks around a name in Markdown
    tr -d '\r' <"$root/THIRD-PARTY-NOTICES.md" | grep -oE '`(licenses|Assets)/[^`]*`|`LICENSE\.txt`' | tr -d '`' | sort -u >"$work/named"
    # What the notices point to. A path with the name of another platform belongs to the other download.
    while IFS= read -r name; do
        for other in $platforms; do
            case "$name" in *".$other/"*) [ "$other" = "$platform" ] || continue 2 ;; esac
        done
        count=$((count + 1))
        case "$name" in
            */) [ -d "$folder/$name" ] || report "$platform: the notices name $name, which is not there" ;;
            *) has_text "$folder" "$name" || report "$platform: the notices name $name, which is not there" ;;
        esac
    done <"$work/named"
    [ "$count" -gt 0 ] || report "$platform: the notices name no file"

    # Microsoft's terms for two files; its own licence file does not mention them.
    if [ -e "$folder/coreclr.dll" ]; then
        cmp -s "$root/licenses/packages/Microsoft.NETCore.App.Runtime/dotnet_library_license.htm" \
            "$folder/licenses/packages/Microsoft.NETCore.App.Runtime.$platform/dotnet_library_license.htm" ||
            report "$platform: the .NET Library License is not there or not Microsoft's"
    fi

    # Every package that put a file here, by the lists the build wrote, and the program starter, which they leave out.
    for name in "$window" "$command"; do
        if has_text "$folder" "$name.deps.json"; then
            # shellcheck disable=SC2016 # the variables are jq's
            query '(.libraries | with_entries(select(.value.type != "project"))) as $packages
                | .targets[] | to_entries[]
                | select($packages[.key] and (.value.runtime or .value.native or .value.resources or .value.runtimeTargets))
                | .key | split("/")[0] | sub("^runtimepack\\."; "")' "$folder/$name.deps.json"
        else
            report "$platform: $name.deps.json is not there"
        fi
    done >"$work/packages.out"
    echo Microsoft.NETCore.App.Host | sort -u - "$work/packages.out" >"$work/packages"
    while IFS= read -r name; do
        packages=$((packages + 1))
        # Notices about the work of others are no licence.
        if [ ! -d "$folder/licenses/packages/$name" ] ||
            ! find "$folder/licenses/packages/$name" -type f -size +0 | sed 's|.*/||' | grep -qviE '^(notice|third-?party)'; then
            report "$platform: no licence text for the package $name"
        fi
    done <"$work/packages"
    [ "$packages" -gt 1 ] || report "$platform: no package was found"

    query '(.parts + .runtimes)[] | "\(.name) \(.licenceFiles[])"' "$manifest" >"$work/texts" ||
        report "$platform: the list of parts could not be read"
    while read -r name file; do
        parts=$((parts + 1))
        has_text "$folder/licenses/native/$name" "$file" || report "$platform: no licence text $file for the part $name"
    done <"$work/texts"
    [ "$parts" -gt 0 ] || report "$platform: the list of parts is empty"

    echo "$platform: files=$(find "$folder" -type f | wc -l | tr -d ' ') named_in_notices=$count packages=$packages texts_of_parts=$parts"
}

check_sources() {
    local folder=$1 lock count=0 rust=0 sum name
    cmp -s "$manifest" "$folder/native-components.json" || report "sources: native-components.json is not there or not ours"
    echo native-components.json >"$work/listed"
    # Only a part inside the archive of another part may have none of its own.
    # shellcheck disable=SC2016 # the variables are jq's
    query '(.parts | map(select(.file) | .name)) as $with_archive
        | (.parts + .buildFiles)[] | select([.within] - $with_archive != [])
        | "\(.sha256) \(.file // error("\(.name) has no archive"))"' "$manifest" >"$work/archives" ||
        report "sources: the list of parts names one without an archive"
    while read -r sum name; do
        count=$((count + 1))
        echo "$name" >>"$work/listed"
        same_hash "$sum" "$folder/$name" || report "sources: $name is not there or not the file its SHA-256 names"
    done <"$work/archives"
    [ "$count" -gt 0 ] || report "sources: the list of sources is empty"

    # shellcheck disable=SC2016 # the variables are jq's
    lock=$(query '.rustPackages.lockOf as $owner | .parts[] | select(.name == $owner) | .file' "$manifest")
    if tar --force-local --wildcards --no-wildcards-match-slash -xOf "$folder/$lock" '*/Cargo.lock' >"$work/Cargo.lock" 2>/dev/null; then
        while read -r sum name; do
            rust=$((rust + 1))
            echo "rust/$name" >>"$work/listed"
            same_hash "$sum" "$folder/rust/$name" || report "sources: rust/$name is not there or not the file its SHA-256 names"
        done < <(tr -d '"\r' <"$work/Cargo.lock" |
            awk '/^name = /{ name = $3 } /^version = /{ version = $3 } /^checksum = /{ print $3, name "-" version ".crate" }')
    fi
    [ "$rust" -gt 0 ] || report "sources: no Rust package was found"

    (cd "$folder" && find . ! -type d | sed 's|^\./||' | sort | comm -23 - <(sort -u "$work/listed")) >"$work/unlisted" ||
        report "sources: the folder could not be listed"
    while IFS= read -r name; do
        report "sources: $name is there, but the list of parts does not name it"
    done <"$work/unlisted"
    echo "sources: files=$(find "$folder" -type f | wc -l | tr -d ' ') parts_and_build_files=$count rust_packages=$rust"
}

same_hash() {
    [ -f "$2" ] && [ "$(sha256sum <"$2" | cut -d ' ' -f 1)" = "$1" ]
}

# Starts the command and lets it turn one picture into another format.
check_start() {
    local platform=$1 program
    program="$2/$(program_of "$platform" "$command")"
    mkdir "$work/in" "$work/out"
    cp "$root/tests/fixtures/images/photo-tagged.jpg" "$work/in/"
    "$program" --help >"$work/help" 2>&1 || report "$platform: the command does not start: $(head -n 3 "$work/help")"
    "$program" run "$root/samples/image-web-export.ffpipe" --input "$work/in" --output "$work/out" >"$work/run" 2>&1 ||
        report "$platform: the command could not convert a picture: $(tail -n 5 "$work/run")"
    if [ "$(head -c 12 "$work/out/photo-tagged.webp" 2>/dev/null | tail -c 4)" = WEBP ]; then
        echo "$platform: started, picture converted"
    else
        report "$platform: the converted picture is not there"
    fi
}

check() {
    local downloads platform archive here tools="awk cmp comm jq sha256sum tar"
    downloads=$(cd "$1" && pwd)
    # With cygpath, unpack can do without it.
    command -v cygpath >/dev/null || tools+=" unzip"
    for tool in $tools; do
        command -v "$tool" >/dev/null || fail "$tool is not installed"
    done
    work=$(mktemp -d)
    trap 'rm -rf "$work"' EXIT
    case "$(uname -s)" in
        Linux) here=linux-x64 ;;
        MINGW* | MSYS*) here=win-x64 ;;
        *) here=none ;;
    esac

    for platform in $platforms; do download_of "$platform"; done >"$work/expected"
    echo "$sources_name.zip" >>"$work/expected"
    # No more and no less: the workflow offers whatever lies here.
    find "$downloads" -mindepth 1 | sed 's|.*/||' | sort | diff - <(sort "$work/expected") >"$work/names" ||
        report "the folder must hold $(paste -sd ' ' "$work/expected") and nothing else: $(grep '^[<>]' "$work/names" | paste -sd ' ' -)"

    for platform in $platforms; do
        archive="$downloads/$(download_of "$platform")"
        if [ ! -f "$archive" ] || ! unpack "$archive" "$work/$platform"; then
            report "$platform: $(basename "$archive") is not there or damaged"
            continue
        fi
        check_beside "$platform" "$work/$platform" "$product-$platform"
        check_app "$platform" "$work/$platform/$product-$platform" "$archive"
        [ "$platform" != "$here" ] || check_start "$platform" "$work/$platform/$product-$platform"
    done
    if [ -f "$downloads/$sources_name.zip" ] && unpack "$downloads/$sources_name.zip" "$work/sources"; then
        check_beside sources "$work/sources" "$sources_name"
        check_sources "$work/sources/$sources_name"
    else
        report "sources: $sources_name.zip is not there or damaged"
    fi

    [ "$failures" -eq 0 ] || fail "$failures checks failed"
    echo "RELEASE CHECK PASS dir=$downloads"
}

# Reads each file itself, because sha256sum marks its lines differently on Windows.
sums() {
    local name names lines=""
    names=$(cd "$1" && find . -mindepth 1 | sed 's|^\./||' | sort) || fail "$1 could not be listed"
    [ -n "$names" ] || fail "$1 holds no file"
    while IFS= read -r name; do
        [ -f "$1/$name" ] || fail "$1/$name is no file"
        lines+="$(sha256sum <"$1/$name" | cut -d ' ' -f 1) $name"$'\n'
    done <<<"$names"
    printf '%s' "$lines"
}

compare() {
    local found
    found=$(sums "$1")
    if [ "$found" != "$2" ]; then
        diff <(printf '%s\n' "$2") <(printf '%s\n' "$found") >&2 || true
        fail "$1 does not hold the files that were built"
    fi
    echo "RELEASE FILES SAME count=$(printf '%s\n' "$found" | wc -l | tr -d ' ')"
}

case "${1:-} $#" in
    "notes 3") write_notes "$2" "$3" ;;
    "build 3") build "$2" "$3" ;;
    "check 2") check "$2" ;;
    "sums 2") sums "$2" ;;
    "compare 3") compare "$2" "$3" ;;
    *) usage ;;
esac
