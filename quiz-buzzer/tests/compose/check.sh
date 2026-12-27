#!/bin/bash
# Starts a separate copy of the system in Docker Compose, and checks that every connection is encrypted and that
# each certificate can do only what it should. Then plays full games with emulated buzzers. Removes that copy afterwards, but not one started by hand.
set -euo pipefail
cd "$(dirname "$0")/../.."

project=quiz-buzzer-check
mosquitto=eclipse-mosquitto:2.1.4-alpine
redis=redis:8.12.2-alpine
work=$(mktemp -d)
# Any free port, so that this can run beside a normal copy.
export MQTT_PORT=0

compose() { docker compose --project-name $project "$@"; }

finish() {
    status=$?
    [ $status -eq 0 ] || compose logs --tail 40 mosquitto game-service device-gateway emulator || true
    compose down --volumes --timeout 5 >/dev/null 2>&1 || true
    rm -rf "$work"
    exit $status
}
trap finish EXIT

# with NETWORK CERTIFICATES IMAGE COMMAND...: runs a client that has one service's certificates.
with() {
    local network=$1 certificates=$2
    shift 2
    # As root, because only the service's own account can read its key.
    docker run --rm --user 0 --network "${project}_$network" -v "${project}_$certificates:/c:ro" "$@"
}

tls=(--cafile /c/ca.crt --cert /c/tls.crt --key /c/tls.key)
web1=(--cafile /c/web-01/ca.crt --cert /c/web-01/tls.crt --key /c/web-01/tls.key)
broker=(-h mqtt.quizbuzzer.internal -p 8883)

pass() { echo "ok    $1"; }
fail() { echo "FAIL  $1"; exit 1; }

# refused DESCRIPTION EXPECTED_TEXT COMMAND...: the command must fail, and for the expected reason.
refused() {
    local description=$1 expected=$2 output
    shift 2
    if output=$("$@" 2>&1) && ! grep -qiE "$expected" <<<"$output"; then
        fail "$description: it was allowed: $output"
    fi
    grep -qiE "$expected" <<<"$output" || fail "$description: unexpected error: $output"
    pass "$description"
}

check_topics() {
    # Another buzzer's topic first. If the broker let it through, it would arrive first too.
    with mqtt gateway-certificates $mosquitto \
        mosquitto_sub "${broker[@]}" "${tls[@]}" -t 'buzzers/+/press' -v -W 6 >"$work/presses" 2>/dev/null &
    local listener=$!
    sleep 2
    with mqtt emulator-certificates $mosquitto mosquitto_pub "${broker[@]}" "${web1[@]}" -t buzzers/web-02/press -m forged
    with mqtt emulator-certificates $mosquitto mosquitto_pub "${broker[@]}" "${web1[@]}" -t buzzers/web-01/press -m real
    wait $listener || true
    [ "$(cat "$work/presses")" = "buzzers/web-01/press real" ] || fail "buzzer topics: received '$(cat "$work/presses")'"
    pass "a buzzer can press for itself but not for another buzzer"

    # The broker accepts any subscription, but checks each message before delivering it.
    for id in web-02 web-01; do
        with mqtt gateway-certificates $mosquitto \
            mosquitto_pub "${broker[@]}" "${tls[@]}" -t "buzzers/$id/state" -m "for $id" --retain
    done
    with mqtt emulator-certificates $mosquitto \
        mosquitto_sub "${broker[@]}" "${web1[@]}" -t 'buzzers/+/state' -v -W 3 >"$work/states" 2>/dev/null || true
    [ "$(cat "$work/states")" = "buzzers/web-01/state for web-01" ] || fail "buzzer states: received '$(cat "$work/states")'"
    pass "a buzzer can read its own state but not another buzzer's"
}

check_broker() {
    refused "the broker refuses a client without a certificate" "certificate required|protocol error|connection was lost|TLS" \
        with mqtt emulator-certificates $mosquitto mosquitto_pub "${broker[@]}" --cafile /c/web-01/ca.crt -t buzzers/web-01/press -m x
    refused "the broker refuses an unencrypted client" "connection was lost|protocol|refused" \
        with mqtt emulator-certificates $mosquitto mosquitto_pub "${broker[@]}" --no-tls -t buzzers/web-01/press -m x
}

check_redis() {
    local cli=(redis-cli -h redis --tls --cacert /c/ca.crt)
    refused "Redis refuses an unencrypted client" "closed|reset|error" \
        with storage web-certificates $redis redis-cli -h redis ping
    refused "Redis refuses a client without a certificate" "certificate required|closed|error" \
        with storage web-certificates $redis "${cli[@]}" ping
    refused "Redis refuses another service's certificate" "NOAUTH" \
        with storage web-certificates $redis "${cli[@]}" --cert /c/tls.crt --key /c/tls.key ping
}

check_game() {
    # An empty gRPC message is five zero bytes. Creating a game also proves that Redis can be reached.
    local call='printf "\0\0\0\0\0" | curl -sS -o /dev/null -D - --cacert /c/ca.crt "$@" --http2 --data-binary @- \
        -H "content-type: application/grpc" -H "te: trailers" \
        -w "%header{grpc-status} HTTP %{http_code}" https://game-service:5001/quizbuzzer.game.v1.HostService/CreateGame'
    local curl=(--entrypoint sh curlimages/curl:latest -c "$call" sh)
    with services web-certificates "${curl[@]}" --cert /c/tls.crt --key /c/tls.key >"$work/allowed"
    tr -d '\r' <"$work/allowed" | grep -q '^grpc-status: 0' || fail "creating a game: $(cat "$work/allowed")"
    pass "the web app can create a game, which is saved in Redis"
    refused "the game service refuses host actions from the gateway" "HTTP 403" \
        with services gateway-certificates "${curl[@]}" --cert /c/tls.crt --key /c/tls.key
    refused "the game service refuses a caller without a certificate" "HTTP 403" \
        with services web-certificates "${curl[@]}"
}

check_firmware() {
    mkdir -p "$work/firmware/certificates"
    cp firmware/check_connection.py "$work/firmware/"
    # Connects by a name that is not in the broker's certificate, as a Pico does with an IP address.
    printf 'BUZZER_ID = "pico-01"\nBROKER_ADDRESS = "mosquitto"\nBROKER_PORT = 8883\n' >"$work/firmware/config.py"
    compose run --rm -T -v "$work/firmware/certificates:/buzzers" buzzer-certificate pico-01 >/dev/null 2>&1
    local run=(docker run --rm --network "${project}_mqtt" -v "$work/firmware:/firmware" -w /firmware --entrypoint sh micropython/unix:v1.29.0)
    "${run[@]}" -c 'micropython -m mip install umqtt.simple >/dev/null && micropython check_connection.py' \
        >"$work/firmware.log" 2>&1 || true
    grep -q '^OK' "$work/firmware.log" || fail "firmware: $(cat "$work/firmware.log")"
    pass "MicroPython connects with a physical buzzer's certificate"
}

# play DESCRIPTION: plays full games through the running system.
play() {
    compose run --rm -T system-tests >"$work/play" 2>&1 || fail "$1: $(cat "$work/play")"
    # If the tests were skipped, nothing was played.
    grep -qE 'Failed: 0, Skipped: 0' "$work/play" || fail "$1: $(cat "$work/play")"
    pass "$1"
}

compose --profile tools build --quiet

# The checks below use the certificates of the gateway and the emulator, and the broker allows one connection for
# each certificate. So start those two services only afterwards.
compose up --detach --wait --quiet-pull mosquitto redis game-service >/dev/null 2>&1 || fail "the system did not start"
pass "the broker, Redis and the game service start"

# The checks do not affect each other, so run them together.
jobs=()
for check in check_topics check_broker check_redis check_game check_firmware; do
    (trap - EXIT; $check) &
    jobs+=($!)
done
result=0
for job in "${jobs[@]}"; do wait "$job" || result=1; done
[ $result -eq 0 ] || exit 1

compose up --detach --wait >/dev/null 2>&1 || fail "the gateway or emulator did not start"
play "emulated buzzers play full games from press to light"

# None of these keeps anything in memory that matters, so games can be played as soon as they are back.
compose kill mosquitto device-gateway game-service >/dev/null 2>&1
compose up --detach --wait >/dev/null 2>&1 || fail "the system did not start again"
play "full games can be played after the broker, gateway and game service are killed"
echo "All checks passed."
