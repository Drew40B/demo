#!/bin/bash
# Starts a separate copy of the system in Docker Compose, and checks that unencrypted clients are refused and
# that certificates are limited to their role. Then plays full games with emulated buzzers. Removes that copy afterwards,
# but not one started by hand. If a check fails, the logs and screenshots are saved in TestResults/check.
set -euo pipefail
cd "$(dirname "$0")/.."

project=quiz-buzzer-check
# The same versions as the system itself.
mosquitto=$(docker compose config --images | grep '^eclipse-mosquitto:')
redis=$(docker compose config --images | grep '^redis:')
curl_image=curlimages/curl:8.24.0
work=$(mktemp -d)
mkdir "$work/screenshots"
results=TestResults/check
# Any free port, so that this can run beside a normal copy.
export MQTT_PORT=0 WEB_PORT=0 EMULATOR_PORT=0
# The default in compose.yaml, until the check replaces it.
export HOST_PASSWORD=quiz-buzzer-demo
# Where the test browser finds the emulator.
export PLAYERS_URL=https://emulator:5001

compose() { docker compose --project-name $project "$@"; }

# Saves everything that could explain a failure, and prints the end of each log. The reason comes last, where it is
# easy to find.
report_failure() {
    rm -rf $results
    mkdir -p $results
    compose --profile tools logs --no-color --timestamps >$results/services.log 2>&1 || true
    find "$work" -maxdepth 1 -name '*.log' -exec cp {} $results/ \;
    cp -r "$work/screenshots" $results/
    compose logs --tail 15 || true
    echo
    echo "Full logs and any screenshots are in $results."
    cat "$work/failures" 2>/dev/null || echo "FAIL  a command failed unexpectedly. Its message is above."
}

finish() {
    status=$?
    [ $status -eq 0 ] || report_failure || true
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
tls_curl=(--cacert /c/ca.crt --cert /c/tls.crt --key /c/tls.key)
broker=(-h mqtt.quizbuzzer.internal -p 8883)

pass() { echo "ok    $1"; }

# fail REASON [LOG]: prints the log first if there is one, so that the reason stays short and easy to find.
fail() {
    local reason="FAIL  $1"
    if [ $# -gt 1 ]; then
        cat "$2"
        reason+=". The details are in $results/$(basename "$2")"
    fi
    echo "$reason" | tee -a "$work/failures"
    exit 1
}

# start DESCRIPTION SERVICE...: starts some services, or all of them if none are named. Must be ready to use afterwards.
start() {
    local description=$1
    shift
    compose up --detach --wait --quiet-pull "$@" >"$work/start.log" 2>&1 || fail "$description" "$work/start.log"
}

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
    # Stops at the first press. Another buzzer's topic is tried first, so if the broker let it through, it would be
    # the one received. Waits for each step instead of a fixed time, because containers can be slow to start.
    # The terminal (-t) makes the client write each line at once.
    with mqtt gateway-certificates -t $mosquitto \
        mosquitto_sub "${broker[@]}" "${tls[@]}" -t 'buzzers/+/press' -v -d -C 1 -W 60 >"$work/listener.log" 2>&1 &
    local listener=$!
    for _ in $(seq 150); do
        ! grep -q '^Subscribed' "$work/listener.log" || break
        sleep 0.2
    done
    grep -q '^Subscribed' "$work/listener.log" || fail "buzzer topics: not listening" "$work/listener.log"
    with mqtt emulator-certificates $mosquitto mosquitto_pub "${broker[@]}" "${web1[@]}" -t buzzers/web-02/press -m forged
    with mqtt emulator-certificates $mosquitto mosquitto_pub "${broker[@]}" "${web1[@]}" -t buzzers/web-01/press -m real
    wait $listener || true
    # The other lines are the client's own messages.
    tr -d '\r' <"$work/listener.log" | grep '^buzzers/' >"$work/presses" || true
    [ "$(cat "$work/presses")" = "buzzers/web-01/press real" ] || fail "buzzer topics: received '$(cat "$work/presses")'" "$work/listener.log"
    pass "a buzzer can press for itself but not for another buzzer"

    # The broker accepts any subscription, but checks each message before delivering it.
    for id in web-02 web-01; do
        with mqtt gateway-certificates $mosquitto \
            mosquitto_pub "${broker[@]}" "${tls[@]}" -t "buzzers/$id/state" -m "for $id" --retain
    done
    # A buzzer that could do this could switch on its own light. The broker drops it, so nothing changes.
    with mqtt emulator-certificates $mosquitto \
        mosquitto_pub "${broker[@]}" "${web1[@]}" -t buzzers/web-01/state -m forged --retain
    with mqtt emulator-certificates $mosquitto \
        mosquitto_sub "${broker[@]}" "${web1[@]}" -t 'buzzers/+/state' -v -W 8 >"$work/states" 2>/dev/null || true
    [ "$(cat "$work/states")" = "buzzers/web-01/state for web-01" ] || fail "buzzer states: received '$(cat "$work/states")'"
    pass "a buzzer can read its own state, but not another buzzer's and not write its own"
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
    # An empty gRPC message is five zero bytes.
    local call='printf "\0\0\0\0\0" | curl -sS -o /dev/null --cacert /c/ca.crt "$@" --http2 --data-binary @- \
        -H "content-type: application/grpc" -H "te: trailers" \
        -w "HTTP %{http_code}" https://game-service:5001/quizbuzzer.game.v1.HostService/CreateGame'
    local curl=(--entrypoint sh $curl_image -c "$call" sh)
    refused "the game service refuses the web app if no host is signed in" "HTTP 40[13]" \
        with services web-certificates "${curl[@]}" --cert /c/tls.crt --key /c/tls.key
    refused "the game service refuses a caller without a certificate" "HTTP 40[13]" \
        with services web-certificates "${curl[@]}"
}

check_authority() {
    # Trusts what trust-ca.sh would, and nothing else.
    docker run --rm --network "${project}_web" --entrypoint sh $curl_image -c \
        'curl -sfk https://web-app:5001/ca.crt -o /tmp/ca.crt && curl -sf --cacert /tmp/ca.crt https://web-app:5001/health' \
        >/dev/null || fail "the web app's authority"
    pass "a browser that trusts the CA offered by the web app accepts its certificate"
}

check_login_limit() {
    # The first are refused for having no form token, and the rest by the limit. Earlier checks may have used up a few.
    local codes
    codes=$(docker run --rm --network "${project}_web" --entrypoint sh $curl_image -c \
        'for i in $(seq 12); do curl -sk -o /dev/null -w "%{http_code} " -d x=y https://web-app:5001/login; done')
    [[ "$codes" == "400 "*"429 429 " ]] || fail "login limit: $codes"
    pass "the web app limits login attempts"
}

check_emulator() {
    local call='printf "\0\0\0\0\0" | curl -sSk -o /dev/null "$@" --http2 --data-binary @- \
        -H "content-type: application/grpc" -H "te: trailers" -w "HTTP %{http_code}"'
    local url=quizbuzzer.emulator.v1.EmulatorService/ListBuzzers
    local curl=(--entrypoint sh $curl_image -c "$call" sh)
    refused "the emulator refuses a caller without a certificate" "HTTP 40[13]" \
        with emulator web-certificates "${curl[@]}" "https://emulator:5002/$url"
    refused "the emulator refuses another service's certificate" "HTTP 40[13]" \
        with emulator gateway-certificates "${curl[@]}" "${tls_curl[@]}" "https://emulator:5002/$url"
    refused "the players' port does not let anyone add buzzers" "HTTP 40[13]" \
        with mqtt web-certificates "${curl[@]}" "${tls_curl[@]}" "https://emulator:5001/$url"
}

check_firmware() {
    mkdir -p "$work/firmware/certificates"
    cp firmware/check_connection.py "$work/firmware/"
    # Connects by a name that is not in the broker's certificate, as a Pico does with an IP address.
    printf 'BUZZER_ID = "pico-01"\nBROKER_ADDRESS = "mosquitto"\nBROKER_PORT = 8883\n' >"$work/firmware/config.py"
    compose run --rm -T -v "$work/firmware/certificates:/buzzers" buzzer-certificate pico-01 >"$work/firmware.log" 2>&1 ||
        fail "firmware: no certificate" "$work/firmware.log"
    local run=(docker run --rm --network "${project}_mqtt" -v "$work/firmware:/firmware" -w /firmware --entrypoint sh micropython/unix:v1.29.0)
    "${run[@]}" -c 'micropython -m mip install umqtt.simple@1.8.1 >/dev/null && micropython check_connection.py' \
        >"$work/firmware.log" 2>&1 || true
    grep -q '^OK' "$work/firmware.log" || fail "MicroPython could not connect" "$work/firmware.log"
    pass "MicroPython connects with a physical buzzer's certificate"
}

# add_web_player: asks the emulator for a buzzer, as the web app does, and prints the key in its link.
add_web_player() {
    # An empty flag, a length of two bytes, and field 1 (the kind) set to 1.
    with emulator web-certificates --entrypoint sh $curl_image -c 'printf "\0\0\0\0\2\10\1" | curl -sS "$@" --http2 --data-binary @- \
        -H "content-type: application/grpc" -H "te: trailers" https://emulator:5002/quizbuzzer.emulator.v1.EmulatorService/AddBuzzer' \
        sh "${tls_curl[@]}" | grep -aoE '[0-9a-f]{32}'
}

# buzzer_of KEY: prints the buzzer ID on the page that a player's link opens.
buzzer_of() {
    docker run --rm --network "${project}_mqtt" $curl_image -sk "https://emulator:5001/play/$1" |
        grep -oE '<h1>web-[0-9]+' | cut -c 5-
}

# play DESCRIPTION: plays full games through the running system.
play() {
    compose run --rm -T system-tests >"$work/play.log" 2>&1 || fail "$1" "$work/play.log"
    # If the tests were skipped, nothing was played.
    grep -qE 'Failed: 0, Skipped: 0' "$work/play.log" || fail "$1" "$work/play.log"
    pass "$1"
}

compose --profile tools build --quiet

# The checks below use the certificates of the gateway and the emulator, and the broker allows one connection for
# each certificate. So start those two services only afterwards.
start "the system did not start" mosquitto redis web-app
pass "the broker, Redis, and the game, auth and web services start"

# The checks do not affect each other, so run them together.
jobs=()
for check in check_topics check_broker check_redis check_game check_authority check_firmware; do
    (trap - EXIT; $check) &
    jobs+=($!)
done
result=0
for job in "${jobs[@]}"; do wait "$job" || result=1; done
[ $result -eq 0 ] || exit 1

start "the gateway or emulator did not start"
play "emulated buzzers play full games from press to light, using the default login"

HOST_PASSWORD=$(openssl rand -hex 16)
compose run --rm -T set-host-password <<<"$HOST_PASSWORD" >/dev/null 2>&1 || fail "the password could not be set"
pass "the host's password can be changed"

compose run --rm -T -e SCREENSHOTS=/screenshots -v "$work/screenshots:/screenshots" browser-tests \
    >"$work/browser.log" 2>&1 || fail "the game in a browser" "$work/browser.log"
pass "a host runs a game from a browser, with a buzzer pressed on its page"
check_emulator
# After the browser, which may get the same network address as this and would then be limited too.
check_login_limit

key=$(add_web_player) && buzzer=$(buzzer_of "$key") || fail "a web player could not be added"
# None of these keeps anything in memory that matters, so games can be played as soon as they are back.
compose kill mosquitto device-gateway game-service emulator >/dev/null 2>&1 || fail "the services could not be killed"
start "the system did not start again"
# First, because a buzzer that is not in a game is removed after a minute.
[ "$(buzzer_of "$key")" = "$buzzer" ] || fail "the link for $buzzer stopped working after the restart"
pass "a player's link still works after the emulator is killed"
play "full games can be played after the broker, gateway, game service and emulator are killed"
echo "All checks passed."
