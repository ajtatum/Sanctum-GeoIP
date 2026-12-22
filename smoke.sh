#!/usr/bin/env bash
set -euo pipefail
url=${1:-https://geoip.bishop-neon.ts.net}
[[ $url == https://* ]] || exit 2
read -rsp "GeoIP API token: " token
echo
auth() {
  printf 'Authorization: Bearer %s\n' "$token" | curl -fsS --max-time 15 -H @- "$@"
  echo
}
curl -fsS "$url/health"
echo
[[ $(curl -sS -o /dev/null -w '%{http_code}' "$url/stats") == 401 ]]
auth "$url/lookup/8.8.8.8"
auth -H 'Content-Type: application/json' -d '{"ips":["8.8.8.8","1.1.1.1","8.8.8.8"]}' "$url/lookup/batch"
auth "$url/stats"
