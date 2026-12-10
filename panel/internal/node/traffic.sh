#!/bin/bash
# The SSH collector holds the shared deployment lock. Apply runs the same
# check under its exclusive lock before publishing the node manifest.
set -euo pipefail
core=$1
case "$core" in
    xray) svc=xray ;;
    hysteria2) svc=hysteria-server ;;
    *) exit 1 ;;
esac
if [[ $# == 2 ]]; then
    manifest=/var/lib/xraypanel/managed-services
    [[ "$(head -1 "$manifest")" == "$2" ]] && grep -Fxq "$svc" "$manifest" || exit 1
fi
epoch() { systemctl show "$svc" -p InvocationID --value; }
generation=$(epoch)
[[ "$generation" =~ ^[a-f0-9]{32}$ && "$generation" != 00000000000000000000000000000000 ]]
printf '%s\n' "$generation"
if [[ "$core" == xray ]]; then
    /usr/local/bin/xray api statsquery --server=unix:///var/lib/xraypanel/stats.sock -timeout 3 -pattern 'user>>>'
else
    pid=$(systemctl show "$svc" -p MainPID --value)
    [[ "$pid" =~ ^[1-9][0-9]*$ ]]
    # The generated Hysteria config has one listening TCP socket, for statistics.
    addr=$(ss -Hlntp | awk -v pid="$pid" '$4 ~ /^127\.0\.0\.1:[0-9]+$/ && index($0, "pid=" pid ",") {print $4}')
    [[ "$addr" =~ ^127\.0\.0\.1:[0-9]+$ ]]
    curl -q --noproxy '*' --max-time 3 --fail --silent --header @/var/lib/xraypanel/hysteria-stats.header "http://$addr/traffic"
fi
# Reject a partial sample if systemd restarted the service during the query.
[[ "$generation" == "$(epoch)" ]]
