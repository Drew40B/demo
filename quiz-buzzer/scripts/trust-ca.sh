#!/bin/bash
# Optional: removes the browser warning, by trusting this project's certificate authority (CA). For macOS and Linux.
#
#   scripts/trust-ca.sh            Trust it. The app must be running.
#   scripts/trust-ca.sh --remove   Stop trusting it.
#
# Run this on the computer that has the browser, not in the dev container. It changes only your own user's settings.
# Remove the CA when you have finished: whoever has its private key could imitate any website to your browser.
set -euo pipefail

name="Quiz Buzzer CA"
site=https://localhost:${WEB_PORT:-8442}
remove=false
[ "${1:-}" != --remove ] || remove=true

stop() {
    printf '%s\n' "$@" >&2
    exit 1
}

# VS Code sets this in the dev container.
[ "${REMOTE_CONTAINERS:-}" != true ] ||
    stop "This is the dev container, which cannot change your browser. Run this in a terminal on your own computer."

# Gets the CA from the running app, and checks that it is the one that the app's certificate came from.
file=$(mktemp)
trap 'rm -f "$file"' EXIT
if ! $remove; then
    curl -sfk "$site/ca.crt" -o "$file" ||
        stop "The app is not running at $site. Start it, wait until that page opens, then try again:" \
            "  docker compose up" "If you use the dev container, start it there. If the port is different, set WEB_PORT."
    openssl x509 -in "$file" -noout -subject | grep -q "$name" && curl -sf --cacert "$file" "$site/health" >/dev/null ||
        stop "Something else is running at $site, so nothing was changed."
fi

# Both of these remove any earlier copy first, because the CA changes when the project's volumes are deleted.
macos() {
    local keychain=~/Library/Keychains/login.keychain-db hash
    for hash in $(security find-certificate -a -Z -c "$name" "$keychain" | awk '/SHA-1/ { print $NF }'); do
        security delete-certificate -Z "$hash" -t "$keychain"
    done
    $remove || security add-trusted-cert -r trustRoot -p ssl -k "$keychain" "$file"
}

# certutil changes the lists of certificates that browsers keep on Linux.
install_certutil() {
    local install answer=""
    if command -v apt-get >/dev/null; then install="sudo apt-get install -y libnss3-tools"
    elif command -v dnf >/dev/null; then install="sudo dnf install -y nss-tools"
    elif command -v pacman >/dev/null; then install="sudo pacman -S --needed nss"
    else stop "Install certutil first. It is part of NSS, the Network Security Services tools."
    fi

    read -rp "This needs certutil, a small tool that is not installed. Run \"$install\" now? [y/N] " answer || true
    [[ $answer == [yY]* ]] || stop "Nothing was changed."
    $install
}

# Chrome and Firefox each keep their own list, in a file called cert9.db.
linux() {
    command -v certutil >/dev/null || install_certutil

    local lists list
    lists=$(find ~/.pki ~/.local/share/pki ~/.mozilla ~/.config/mozilla ~/snap ~/.var/app -name cert9.db 2>/dev/null |
        grep -E '/nssdb/|/firefox/' || true)
    [ -n "$lists" ] || stop "Found no browser settings. Open Chrome or Firefox once, then try again."

    while read -r list; do
        list=$(dirname "$list")
        while certutil -D -d "sql:$list" -n "$name" 2>/dev/null; do :; done
        # C means trusted to identify websites, and nothing else.
        $remove || certutil -A -d "sql:$list" -n "$name" -t C,, -i "$file"
        echo "Updated $list"
    done <<<"$lists"
}

if [ "$(uname)" = Darwin ]; then macos; else linux; fi
if $remove; then
    echo "Done. Your browsers no longer trust the $name. Restart them to see the change."
else
    echo "Done. Restart your browser, then open $site"
fi
