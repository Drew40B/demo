#!/bin/sh
# Issues the certificates that let buzzers and services prove who they are.
#
#   issue services        Certificates for every service and the emulator's buzzers.
#   issue buzzer pico-01  A certificate for one physical buzzer.
#
# Creates the certificate authority (CA) first if there is none. Safe to run again: certificates that are
# still good are kept. Each folder gets the file names that cert-manager uses in Kubernetes:
#   ca.crt   The CA, for checking the other side's certificate
#   tls.crt  This buzzer's or service's own certificate
#   tls.key  Its private key
#
# Every certificate comes from one CA, so being issued by it only proves that a certificate is ours. The name
# in it decides what its owner may do. That is why a buzzer can never be given a service's name.
set -eu
umask 077

ca=/ca
service_days=365
buzzer_days=730
# Replaced when they have less than this left.
renew_seconds=$((30 * 24 * 60 * 60))

create_ca() {
    if [ -s $ca/ca.crt ] && [ -s $ca/ca.key ]; then
        return
    fi

    openssl genpkey -algorithm EC -pkeyopt ec_paramgen_curve:P-256 -out $ca/ca.key.new
    openssl req -x509 -new -key $ca/ca.key.new -sha256 -days 3650 -subj "/CN=Quiz Buzzer CA" \
        -addext "basicConstraints=critical,CA:TRUE,pathlen:0" \
        -addext "keyUsage=critical,keyCertSign,cRLSign" \
        -out $ca/ca.crt.new
    mv $ca/ca.key.new $ca/ca.key
    mv $ca/ca.crt.new $ca/ca.crt
    echo "Created a new certificate authority."
}

# Whether a folder already has a certificate from this CA, with its key, that will not expire soon.
is_good() {
    [ -s "$1/tls.key" ] && [ -s "$1/tls.crt" ] &&
        openssl verify -CAfile $ca/ca.crt "$1/tls.crt" >/dev/null 2>&1 &&
        openssl x509 -in "$1/tls.crt" -noout -checkend $renew_seconds >/dev/null
}

# issue FOLDER NAME OWNER DAYS EXTENSIONS
issue() {
    folder=$1 name=$2 owner=$3 days=$4 extensions=$5
    mkdir -p "$folder"

    if is_good "$folder"; then
        echo "Kept $name."
    else
        openssl genpkey -algorithm EC -pkeyopt ec_paramgen_curve:P-256 -out "$folder/tls.key"
        printf '%s\n' \
            "basicConstraints=critical,CA:FALSE" \
            "keyUsage=critical,digitalSignature" \
            "$extensions" > /tmp/extensions
        openssl req -new -key "$folder/tls.key" -subj "/CN=$name" |
            openssl x509 -req -CA $ca/ca.crt -CAkey $ca/ca.key -sha256 -days "$days" \
                -extfile /tmp/extensions -out "$folder/tls.crt" 2>/dev/null
        echo "Issued $name."
    fi

    cp $ca/ca.crt "$folder/ca.crt"
    # Only the account that the service runs as can read its key.
    chown -R "$owner" "$folder"
}

# issue_service NAME HOST_NAME USER_ID. The host name is the one that clients check.
issue_service() {
    issue "/certificates/$1" "$1" "$3" $service_days "extendedKeyUsage=serverAuth,clientAuth
subjectAltName=DNS:$2"
}

# issue_buzzer FOLDER BUZZER_ID OWNER. It cannot act as a server.
issue_buzzer() {
    issue "$1" "$2" "$3" $buzzer_days "extendedKeyUsage=clientAuth"
}

case "${1:-}" in
    services)
        create_ca
        # User IDs: 1883 is mosquitto, 999 is redis and 1654 is the standard one in .NET images.
        issue_service mosquitto mqtt.quizbuzzer.internal 1883
        issue_service redis redis 999
        issue_service game-service game-service 1654
        issue_service device-gateway device-gateway 1654
        issue_service web-app web-app 1654
        for number in $(seq -w 1 "${EMULATED_BUZZERS:-20}"); do
            issue_buzzer "/certificates/emulator/web-$number" "web-$number" 1654
        done
        chown 1654 /certificates/emulator
        ;;
    buzzer)
        if ! printf '%s' "${2:-}" | grep -qE '^pico-[0-9]{2,4}$'; then
            echo "The buzzer ID must look like pico-01." >&2
            exit 2
        fi
        create_ca
        # Give the files to whoever owns the folder on the development machine.
        issue_buzzer "/buzzers/$2" "$2" "$(stat -c %u:%g /buzzers)"
        # MicroPython reads the binary format.
        for file in ca tls; do
            openssl x509 -in "/buzzers/$2/$file.crt" -outform DER -out "/buzzers/$2/$file.crt.der"
        done
        openssl pkey -in "/buzzers/$2/tls.key" -outform DER -out "/buzzers/$2/tls.key.der"
        chown -R "$(stat -c %u:%g /buzzers)" "/buzzers/$2"
        ;;
    *)
        echo "Usage: issue services | issue buzzer pico-01" >&2
        exit 2
        ;;
esac
