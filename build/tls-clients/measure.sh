#!/usr/bin/env bash
#
# Measures the TLS and HTTP/2 fingerprints of the current release of a browser.
#
#   measure.sh <chrome|firefox> <output file>
#
# The browser is downloaded, started three times with a new profile and pointed to
# `fluxzy tls-client listen`, which writes the line of its fingerprints:
# ja4;name;platform;version;h2. The three runs have to give the same line, with an
# HTTP/2 fingerprint. Anything else fails: no line comes out of a run that went wrong.
#
# FLUXZY is the command that runs the fluxzy CLI, `fluxzy` when it is not set.
# Needs curl, jq, unzip and tar, certutil (libnss3-tools) on Linux and 7z on Windows.
#
# The browser has to trust the certificate it gets, or it sends no request. On Linux
# nothing is left behind: Chrome is given a home directory of its own and Firefox a
# policy file in its own directory. On Windows the root certificate of fluxzy is added
# to the store of the machine: this script is meant for a machine that is thrown away.

set -euo pipefail

browser=${1:?"usage: measure.sh <chrome|firefox> <output file>"}
output=${2:?"usage: measure.sh <chrome|firefox> <output file>"}
runs=3

read -r -a fluxzy <<< "${FLUXZY:-fluxzy}"

case "$(uname -s)" in
    Linux*) platform=Linux ;;
    MINGW* | MSYS* | CYGWIN*) platform=Windows ;;
    *) echo "No measure on $(uname -s)" >&2; exit 2 ;;
esac

fail() {
    echo "$1" >&2
    exit 1
}

# A path as the programs of the platform read it
native() {
    if [ "$platform" = Windows ]; then cygpath -w "$1"; else echo "$1"; fi
}

work=$(mktemp -d)
listener=
client=

cleanup() {
    [ -n "$client" ] && kill "$client" 2> /dev/null || true
    [ -n "$listener" ] && kill "$listener" 2> /dev/null || true
    rm -rf "$work" 2> /dev/null || true
}

trap cleanup EXIT

# The root certificate that signs what the listener answers with
"${fluxzy[@]}" cert export "$(native "$work/ca.pem")" > /dev/null

[ -s "$work/ca.pem" ] || fail "The root certificate of fluxzy could not be exported"

if [ "$platform" = Windows ]; then
    certutil -addstore -f Root "$(native "$work/ca.pem")" > /dev/null
fi

download() {
    curl --fail --silent --show-error --location --retry 3 --output "$2" "$1"
}

case "$browser" in
    chrome)
        name=Chrome

        # The stable channel of Chrome for Testing
        channels=$(curl --fail --silent --show-error --location --retry 3 \
            https://googlechromelabs.github.io/chrome-for-testing/last-known-good-versions-with-downloads.json)

        if [ "$platform" = Windows ]; then build=win64; else build=linux64; fi

        version=$(jq -r '.channels.Stable.version' <<< "$channels")

        url=$(jq -r --arg build "$build" \
            '.channels.Stable.downloads.chrome[] | select(.platform == $build) | .url' <<< "$channels")

        download "$url" "$work/chrome.zip"
        unzip -q "$work/chrome.zip" -d "$work/browser"

        if [ "$platform" = Windows ]; then
            binary="$work/browser/chrome-win64/chrome.exe"
        else
            binary="$work/browser/chrome-linux64/chrome"
        fi
        ;;

    firefox)
        name=Firefox

        version=$(curl --fail --silent --show-error --location --retry 3 \
            https://product-details.mozilla.org/1.0/firefox_versions.json | jq -r '.LATEST_FIREFOX_VERSION')

        releases="https://archive.mozilla.org/pub/firefox/releases/$version"

        if [ "$platform" = Windows ]; then
            download "$releases/win64/en-US/Firefox%20Setup%20$version.exe" "$work/firefox.exe"

            # The installer is an archive
            7z x -y -o"$(native "$work/browser")" "$(native "$work/firefox.exe")" > /dev/null

            binary="$work/browser/core/firefox.exe"
        else
            download "$releases/linux-x86_64/en-US/firefox-$version.tar.xz" "$work/firefox.tar.xz"

            mkdir "$work/browser"
            tar -xf "$work/firefox.tar.xz" -C "$work/browser"

            binary="$work/browser/firefox/firefox"
        fi

        # Firefox reads this file next to its binary when it starts
        mkdir -p "$(dirname "$binary")/distribution"

        jq -n --arg certificate "$(native "$work/ca.pem")" \
            '{policies: {Certificates: {Install: [$certificate]}, DisableAppUpdate: true}}' \
            > "$(dirname "$binary")/distribution/policies.json"
        ;;

    *)
        fail "Unknown browser '$browser': chrome or firefox"
        ;;
esac

[ -x "$binary" ] || [ -f "$binary" ] || fail "$name $version was not found where its archive should have put it"

major=${version%%.*}

echo "$name $version on $platform" >&2

start_client() {
    local run=$1
    local url=$2
    local profile="$work/profile-$run"

    mkdir -p "$profile"

    case "$browser" in
        chrome)
            local home="$work/home-$run"

            if [ "$platform" = Linux ]; then
                # Where Chrome reads the authorities its user trusts
                mkdir -p "$home/.pki/nssdb"

                certutil -d "sql:$home/.pki/nssdb" -N --empty-password
                certutil -d "sql:$home/.pki/nssdb" -A -t "C,," -n fluxzy -i "$work/ca.pem"
            fi

            HOME="$home" "$binary" --headless=new --no-sandbox --no-first-run \
                --user-data-dir="$(native "$profile")" --dump-dom "$url" > "$work/client-$run.log" 2>&1 &
            ;;

        firefox)
            printf '%s\n' \
                'user_pref("browser.shell.checkDefaultBrowser", false);' \
                'user_pref("datareporting.policy.dataSubmissionEnabled", false);' \
                'user_pref("toolkit.telemetry.reportingpolicy.firstRun", false);' \
                > "$profile/user.js"

            # A screenshot is what makes a headless Firefox load a page and exit
            "$binary" --headless --no-remote --profile "$(native "$profile")" \
                --screenshot "$(native "$work/page-$run.png")" "$url" > "$work/client-$run.log" 2>&1 &
            ;;
    esac

    client=$!
}

for run in $(seq 1 "$runs"); do
    "${fluxzy[@]}" tls-client listen -l 127.0.0.1:0 --count 1 --timeout 120 \
        --name "$name" --platform "$platform" --client-version "$major" \
        > "$work/run-$run.txt" 2> "$work/listen-$run.log" &

    listener=$!
    port=

    for _ in $(seq 1 150); do
        port=$(sed -n 's#.*Listening on https://127\.0\.0\.1:\([0-9][0-9]*\).*#\1#p' "$work/listen-$run.log" | head -n 1)

        [ -n "$port" ] && break

        sleep 0.2
    done

    [ -n "$port" ] || fail "The listener did not start: $(cat "$work/listen-$run.log")"

    # A host name: a client sends no server name to an IP address, and another JA4
    start_client "$run" "https://localhost:$port/"

    # Ends at the first fingerprint, or when its time is over
    wait "$listener" || fail "The listener failed: $(cat "$work/listen-$run.log")"

    listener=

    kill "$client" 2> /dev/null || true
    wait "$client" 2> /dev/null || true

    client=

    echo "run $run: $(cat "$work/run-$run.txt")" >&2

    [ "$(grep -c . "$work/run-$run.txt" || true)" = 1 ] \
        || fail "Run $run did not give one line: $(cat "$work/listen-$run.log")"

    # Five fields, the last one being the HTTP/2 fingerprint
    grep -Eq '^[^;]+;[^;]+;[^;]+;[^;]+;[^;]+\|[^;]+$' "$work/run-$run.txt" \
        || fail "Run $run gave no HTTP/2 fingerprint: the browser did not send a request"

    cmp -s "$work/run-1.txt" "$work/run-$run.txt" \
        || fail "Run $run did not give the line of run 1"
done

cp "$work/run-1.txt" "$output"
