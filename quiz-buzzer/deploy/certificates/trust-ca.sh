#!/bin/bash
# Optional: removes the browser warning, by trusting this project's certificate authority (CA). For macOS and Linux.
#
#   deploy/certificates/trust-ca.sh            Trust it. Reads quiz-buzzer-ca.crt from the current folder.
#   deploy/certificates/trust-ca.sh --remove   Stop trusting it.
#
# Run this on the computer that has the browser, not in the dev container. It changes only your own user's settings.
# Remove the CA when you have finished: whoever has its private key could imitate any website to your browser.
set -euo pipefail

name="Quiz Buzzer CA"
file=quiz-buzzer-ca.crt
remove=false
[ "${1:-}" != --remove ] || remove=true

if ! $remove && ! openssl x509 -in $file -noout -subject 2>/dev/null | grep -q "$name"; then
    echo "$file is missing, or is not this project's CA. The README says how to save it." >&2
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
