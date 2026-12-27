#!/bin/bash
# Optional: removes the browser warning, by trusting this project's certificate authority (CA). For macOS and Linux.
#
#   scripts/trust-ca.sh            Trust it. Needs quiz-buzzer-ca.crt in the quiz-buzzer folder, see the README.
#   scripts/trust-ca.sh --remove   Stop trusting it.
#
# Run this on the computer that has the browser, not in the dev container. It changes only your own user's settings.
# Remove the CA when you have finished: whoever has its private key could imitate any website to your browser.
set -euo pipefail
cd "$(dirname "$0")/.."

name="Quiz Buzzer CA"
file=quiz-buzzer-ca.crt
remove=false
[ "${1:-}" != --remove ] || remove=true

# VS Code sets this in the dev container.
if [ "${REMOTE_CONTAINERS:-}" = true ]; then
    echo "This is the dev container, which cannot change your browser. Run this in a terminal on your own computer." >&2
    exit 1
fi

if ! $remove && ! openssl x509 -in $file -noout -subject 2>/dev/null | grep -q "$name"; then
    echo "$PWD/$file is missing, or is not this project's CA." >&2
    echo "Start the system, then save it with this command. If you use the dev container, run the command there:" >&2
    echo "  docker compose cp web-app:/certificates/ca.crt $file" >&2
    exit 1
fi

# Both of these remove any earlier copy first, because the CA changes when the project's volumes are deleted.
macos() {
    local keychain=~/Library/Keychains/login.keychain-db hash
    for hash in $(security find-certificate -a -Z -c "$name" "$keychain" | awk '/SHA-1/ { print $NF }'); do
        security delete-certificate -Z "$hash" -t "$keychain"
    done
    $remove || security add-trusted-cert -r trustRoot -p ssl -k "$keychain" $file
}

# On Linux, Chrome and Firefox each keep their own list, in a file called cert9.db.
linux() {
    if ! command -v certutil >/dev/null; then
        echo "Install certutil first. It is in libnss3-tools on Debian and Ubuntu, and nss-tools on Fedora." >&2
        exit 1
    fi

    local lists list
    lists=$(find ~/.pki ~/.local/share/pki ~/.mozilla ~/.config/mozilla ~/snap ~/.var/app -name cert9.db 2>/dev/null |
        grep -E '/nssdb/|/firefox/' || true)
    if [ -z "$lists" ]; then
        echo "Found no browser settings. Open Chrome or Firefox once, then try again." >&2
        exit 1
    fi

    while read -r list; do
        list=$(dirname "$list")
        while certutil -D -d "sql:$list" -n "$name" 2>/dev/null; do :; done
        # C means trusted to identify websites, and nothing else.
        $remove || certutil -A -d "sql:$list" -n "$name" -t C,, -i $file
        echo "Updated $list"
    done <<<"$lists"
}

if [ "$(uname)" = Darwin ]; then macos; else linux; fi
if $remove; then echo "Your browsers no longer trust the $name."; else echo "Your browsers now trust the $name."; fi
echo "Restart the browser to see the change."
