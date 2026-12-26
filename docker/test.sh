#!/bin/bash
# Checks an image the way people use it: docker/test.sh <image>
set -euo pipefail
image="$1"
name="devemediamanager-test-$$"
volume="$name"
trap 'docker rm -f "$name" >/dev/null 2>&1 || true; docker volume rm "$volume" >/dev/null 2>&1 || true' EXIT
fail() { echo "FAILED: $1"; docker logs "$name" 2>&1 | tail -20; exit 1; }

start() {
  docker rm -f "$name" >/dev/null 2>&1 || true
  docker run -d --name "$name" -v "$volume:/config" -p 127.0.0.1::8080 --health-interval=1s "$@" "$image" >/dev/null
  for _ in $(seq 1 40); do
    [ "$(docker inspect -f '{{.State.Health.Status}}' "$name")" = healthy ] && return
    sleep 0.5
  done
  fail "it didn't become healthy with: $*"
}

owners() { docker exec -u 0 "$name" find /config ! -path /config/lost+found -printf '%U:%G\n' | sort -u | tr '\n' ' '; }
runs_as() { docker exec -u 0 "$name" sh -c 'stat -c %u:%g /proc/1'; }
expect() { [ "$2" = "$3" ] && echo "ok: $1" || fail "$1: expected '$3', got '$2'"; }

start
expect "runs as 1000:1000 by default" "$(runs_as)" "1000:1000"

start -e PUID=1234 -e PGID=2345 -e TZ=Europe/London
expect "runs as PUID:PGID" "$(runs_as)" "1234:2345"
expect "the config folder belongs to them" "$(owners)" "1234:2345 "
expect "knows the time zone" "$(docker exec "$name" date +%Z | grep -cE 'GMT|BST')" "1"

address="http://$(docker port "$name" 8080 | head -1)"
curl -fsS -H 'Content-Type: application/json' -d '{"username":"demo","password":"demo-password"}' "$address/api/account/setup" >/dev/null || fail "making the first account"
curl -fsS "$address/" | grep -q '<div id="app">' || fail "the frontend is not in the image"
output="$(docker exec "$name" reset-password)"
password="$(sed -n 's/^The new password of demo is: //p' <<< "$output")"
expect "the reset prints nothing but the password and what to do" "$(wc -l <<< "$output")" "2"
curl -fsS -H 'Content-Type: application/json' -d "{\"username\":\"demo\",\"password\":\"$password\"}" "$address/api/account/login" >/dev/null || fail "the password after a reset"
expect "a reset leaves no files of root" "$(owners)" "1234:2345 "

docker exec -u 0 "$name" chown -R 1500:100 /config
start --user 1500:100
expect "keeps the user of the container" "$(runs_as)" "1500:100"
docker exec "$name" reset-password | grep -q 'new password of demo' || fail "a reset as the user of the container"

docker rm -f "$name" >/dev/null
output="$(docker run --rm --name "$name" --user 1600:1600 -v "$volume:/config" "$image" 2>&1)" && fail "it started without a config folder it can write to"
grep -q "can't be written to by 1600:1600" <<< "$output" && echo "ok: says so when the config folder can't be written to" || fail "$output"
