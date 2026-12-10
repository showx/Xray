#!/bin/bash
# Executed in a private, root-owned staging directory populated over authenticated SSH.
set -Eeuo pipefail
umask 077
fail() { echo "PANEL_ERROR $1"; exit 1; }
exec 9>/run/lock/xraypanel.lock
flock -w 20 9 || fail 'remote lock unavailable'

services=(xray hysteria-server)
declare -A conf=( [xray]=/usr/local/etc/xray/config.json [hysteria-server]=/etc/hysteria/config.yaml )
declare -A input=( [xray]=xray.json [hysteria-server]=hy.yaml )
declare -A exe=( [xray]=/usr/local/bin/xray [hysteria-server]=/usr/local/bin/hysteria )
declare -A legacy=( [xray]=e6f939bc3e6edf1fca5e9191269004a5a4a7a8a922880c87fd17b44eb5e24870 [hysteria-server]=55601e782e6b3ec468aeb83148447ea1f090ad4c5d76c430050d58981e1b4541 )
unit() { echo "/etc/systemd/system/$1.service"; }
want() { [[ -f "${input[$1]}" ]]; }
declare -A owned=() active=() enabled=() changed=()

check_ports() {
    local svc transport port pid sockets flags
    while read -r svc transport port; do
        [[ -n "$svc" ]] || continue
        systemctl is-active --quiet "$svc" || return 1
        pid=$(systemctl show "$svc" -p MainPID --value) || return 1
        flags=-Hlntp
        [[ $transport != udp ]] || flags=-Hlunp
        sockets=$(ss "$flags" "sport = :$port") || return 1
        [[ "$sockets" == *"pid=$pid,"* ]] || return 1
    done <ports
}
command -v ss >/dev/null || fail 'remote preflight failed'
if [[ -f check ]]; then check_ports || fail 'service health check failed'; exit 0; fi
manifest=/var/lib/xraypanel/managed-services
id=$(cat node-id)
if [[ -s "$manifest" ]] && [[ "$(head -1 "$manifest")" != "$id" ]]; then fail 'unmanaged service'; fi

# Accept only our exact unit or the legacy panel's exact unit. Distro units, overrides,
# masked units and custom drop-ins must never be replaced or stopped automatically.
for svc in "${services[@]}"; do
    servicefile=$(unit "$svc")
    args="run -config ${conf[$svc]}"
    [[ $svc != hysteria-server ]] || args="server -c ${conf[$svc]}"
    cat >"new-$svc.service" <<EOF
[Unit]
Description=Xray Panel managed $svc
After=network.target

[Service]
ExecStart=${exe[$svc]} $args
Restart=on-failure
RestartSec=3
NoNewPrivileges=true
CapabilityBoundingSet=CAP_NET_BIND_SERVICE
LimitNOFILE=1048576

[Install]
WantedBy=multi-user.target
EOF
    fragment=$(systemctl show "$svc" -p FragmentPath --value 2>/dev/null || true)
    drops=$(systemctl show "$svc" -p DropInPaths --value 2>/dev/null || true)
    if [[ -f "$servicefile" && ! -L "$servicefile" && "$fragment" == "$servicefile" && -z "$drops" ]]; then
        digest=$(sha256sum "$servicefile"); digest=${digest%% *}
        if [[ "$digest" == "${legacy[$svc]}" ]] || cmp -s "new-$svc.service" "$servicefile"; then
            owned[$svc]=1
        fi
    fi
    if [[ -z "${owned[$svc]:-}" ]]; then
        if [[ -f "$manifest" ]] && grep -Fxq "$svc" "$manifest" && [[ -e "$servicefile" || -n "$fragment" || -n "$drops" ]]; then fail 'unmanaged service'; fi
        if [[ -f "retire-$svc" && ( -e "$servicefile" || -n "$fragment" ) ]]; then fail 'unmanaged service'; fi
        if want "$svc"; then
            [[ ! -e "$servicefile" && ! -L "$servicefile" && -z "$fragment" && -z "$drops" ]] || fail 'unmanaged service'
            [[ ! -e "${conf[$svc]}" && ! -L "${conf[$svc]}" ]] || fail 'unmanaged config'
        fi
        continue
    fi
    if systemctl is-active --quiet "$svc"; then active[$svc]=1; fi
    if systemctl is-enabled --quiet "$svc"; then enabled[$svc]=1; fi
done

# Existing node binaries are left intact. New nodes install pinned, digest-checked
# artifacts into staging and run the real binaries for validation before publication.
download_binary() {
    local svc=$1 arch asset digest url
    arch=$(uname -m)
    case "$svc/$arch" in
      xray/x86_64) asset=Xray-linux-64.zip; digest=29ce535b56e207a406ffa1c2d4842dcc410be003eff8ec508bb732abc9f8e385 ;;
      xray/aarch64) asset=Xray-linux-arm64-v8a.zip; digest=b52d8263453fbd6f4747fd6a1ecf70cd43a664243615dc892ea4674c01b2b5ee ;;
      hysteria-server/x86_64) asset=hysteria-linux-amd64; digest=2f855265ee252e3c09546da18b6c0c6123e846e91868f37b589ac37477ff4e20 ;;
      hysteria-server/aarch64) asset=hysteria-linux-arm64; digest=5bf8c26883254d82e749e0c54e9f6f929697c8e93cdf0025a81dd18c2233b3f6 ;;
      *) return 1 ;;
    esac
    if [[ $svc == xray ]]; then
        url="https://github.com/XTLS/Xray-core/releases/download/v26.2.6/$asset"
    else
        url="https://github.com/apernet/hysteria/releases/download/app/v2.7.1/$asset"
    fi
    curl --proto '=https' --proto-redir '=https' --fail --silent --show-error --location --max-time 120 --retry 1 "$url" -o "$asset" || return 1
    echo "$digest  $asset" | sha256sum --check --status || return 1
    if [[ $svc == xray ]]; then unzip -p "$asset" xray >"bin-$svc" || return 1; else mv "$asset" "bin-$svc" || return 1; fi
    chmod 0700 "bin-$svc"
}

for svc in "${services[@]}"; do
    want "$svc" || continue
    candidate="${exe[$svc]}"
    if [[ ! -x "$candidate" ]]; then
        [[ -f provision ]] || fail 'missing executable'
        download_binary "$svc" || fail 'binary download or checksum failed'
    fi
done

if [[ -f domain ]]; then
    cert=$(cat testcert); key=$(cat testkey)
    verify=-verify_hostname; [[ ! -f ip ]] || verify=-verify_ip
    openssl verify -partial_chain -trusted "$cert" "$verify" "$(cat domain)" "$cert" >/dev/null || fail 'TLS preflight failed'
    openssl x509 -in "$cert" -pubkey -noout >cert.pub || fail 'TLS preflight failed'
    openssl pkey -in "$key" -passin pass: -pubout >key.pub || fail 'TLS preflight failed'
    cmp -s cert.pub key.pub || fail 'TLS preflight failed'
fi

if want xray; then
    candidate=${exe[xray]}; [[ ! -f bin-xray ]] || candidate=./bin-xray
    "$candidate" run -test -config test-xray.json >/dev/null 2>&1 || fail 'Xray preflight failed'
fi
if want hysteria-server; then
    candidate=${exe[hysteria-server]}; [[ ! -f bin-hysteria-server ]] || candidate=./bin-hysteria-server
    command -v curl >/dev/null || fail 'remote preflight failed'
    header=/var/lib/xraypanel/hysteria-stats.header
    if [[ ! -e "$header" ]]; then
        secret=$(od -An -N32 -tx1 /dev/urandom | tr -d '[:space:]')
        [[ "$secret" =~ ^[a-f0-9]{64}$ ]] || fail 'remote preflight failed'
        printf 'Authorization: %s\n' "$secret" >stats.header
        mv -T stats.header "$header"
    fi
    IFS= read -r line <"$header"
    secret=${line#Authorization: }
    [[ "$line" == "Authorization: $secret" && "$secret" =~ ^[a-f0-9]{64}$ ]] || fail 'remote preflight failed'
    for file in hy.yaml test-hy.yaml; do
        grep -Fq '"secret": "PANEL_STATS_SECRET"' "$file" || fail 'remote preflight failed'
        # Supply the sed program on stdin to avoid putting the secret in argv.
        printf 's/"secret": "PANEL_STATS_SECRET"/"secret": "%s"/g\n' "$secret" | sed -i -f - "$file"
    done
    "$candidate" server -c test-hy.yaml >/dev/null 2>&1 &
    probe=$!
    trap 'kill "$probe" 2>/dev/null || true' EXIT
    healthy=false
    for i in {1..20}; do
        kill -0 "$probe" 2>/dev/null || break
        sockets=$(ss -Hlunp); if [[ "$sockets" == *"pid=$probe,"* ]]; then healthy=true; break; fi
        sleep .15
    done
    kill "$probe" 2>/dev/null || true; wait "$probe" || true
    trap - EXIT
    [[ "$healthy" == true ]] || fail 'Hysteria preflight failed'
fi

# Every replacement is atomic within its destination directory. Record earlier files
# and service state before mutation so failure of either service restores both.
declare -a targets=() backups=()
publish() {
    local src=$1 dest=$2 mode=$3 index=${#targets[@]} tmp
    if [[ -f "$dest" ]] && cmp -s "$src" "$dest"; then return 0; fi
    [[ ! -L "$dest" ]] || fail 'unmanaged config'
    mkdir -p -- "$(dirname "$dest")"
    if [[ -e "$dest" ]]; then cp -p -- "$dest" "backup-$index"; backups+=("backup-$index"); else backups+=(""); fi
    targets+=("$dest")
    tmp=$(mktemp "$(dirname "$dest")/.xraypanel.XXXXXXXX")
    install -m "$mode" "$src" "$tmp"; mv -fT -- "$tmp" "$dest"
}
rollback() {
    local rc=$? svc i bad=0
    trap - EXIT HUP TERM INT
    [[ $rc != 0 ]] || return
    set +e
    for svc in "${services[@]}"; do
        [[ -n "${changed[$svc]:-}" ]] || continue
        systemctl stop "$svc" >/dev/null 2>&1
        if [[ -z "${enabled[$svc]:-}" ]]; then systemctl disable "$svc" >/dev/null 2>&1; fi
    done
    for ((i=${#targets[@]}-1;i>=0;i--)); do
        if [[ -n "${backups[i]}" ]]; then cp -p -- "${backups[i]}" "${targets[i]}" || bad=1; else rm -f -- "${targets[i]}" || bad=1; fi
    done
    systemctl daemon-reload || bad=1
    for svc in "${services[@]}"; do
        [[ -n "${changed[$svc]:-}" ]] || continue
        if [[ -n "${enabled[$svc]:-}" ]]; then systemctl enable "$svc" || bad=1; fi
        if [[ -n "${active[$svc]:-}" ]]; then systemctl start "$svc" || bad=1; fi
    done
    if ((bad)); then touch retain; echo 'PANEL_ERROR rollback failed'; else echo 'PANEL_ERROR rollback completed'; fi
    exit "$rc"
}
trap rollback EXIT
trap 'exit 1' HUP TERM INT
if [[ -f cert.pem ]]; then
    if ! cmp -s cert.pem /usr/local/etc/xray/panel-cert.pem || ! cmp -s key.pem /usr/local/etc/xray/panel-key.pem; then
        touch tls-changed
    fi
    publish cert.pem /usr/local/etc/xray/panel-cert.pem 0644
    publish key.pem /usr/local/etc/xray/panel-key.pem 0600
fi
for svc in "${services[@]}"; do
    if want "$svc"; then
        if ! cmp -s "${input[$svc]}" "${conf[$svc]}" || ! cmp -s "new-$svc.service" "$(unit "$svc")" || [[ -f tls-changed || -f "bin-$svc" || -z "${active[$svc]:-}" || -z "${enabled[$svc]:-}" ]]; then
            changed[$svc]=1
        fi
        if [[ -f "bin-$svc" ]]; then publish "bin-$svc" "${exe[$svc]}" 0755; fi
        publish "${input[$svc]}" "${conf[$svc]}" 0600
        publish "new-$svc.service" "$(unit "$svc")" 0644
    elif [[ -n "${owned[$svc]:-}" && ( -n "${active[$svc]:-}" || -n "${enabled[$svc]:-}" ) ]]; then
        changed[$svc]=1
    fi
done
if (( ${#changed[@]} )); then
    systemctl daemon-reload
    # Release all obsolete listeners before starting the replacement config.
    for svc in "${services[@]}"; do
        [[ -n "${changed[$svc]:-}" ]] || continue
        if ! want "$svc"; then systemctl disable --now "$svc" >/dev/null; fi
    done
    for svc in "${services[@]}"; do
        [[ -n "${changed[$svc]:-}" ]] && want "$svc" || continue
        systemctl enable "$svc" >/dev/null; systemctl restart "$svc"
    done
fi
for svc in "${services[@]}"; do
    if ! want "$svc" && [[ -n "${owned[$svc]:-}" ]]; then
        if systemctl is-active --quiet "$svc" || systemctl is-enabled --quiet "$svc"; then fail 'service health check failed'; fi
    fi
done
for i in {1..20}; do
    if check_ports; then
        if [[ -f traffic.sh ]]; then
            if want xray && ! bash traffic.sh xray >/dev/null 2>&1; then sleep .25; continue; fi
            if want hysteria-server && ! bash traffic.sh hysteria2 >/dev/null 2>&1; then sleep .25; continue; fi
        fi
        : >next-manifest
        if [[ ! -f retire ]]; then
            echo "$id" >next-manifest
            for svc in "${services[@]}"; do if want "$svc"; then echo "$svc" >>next-manifest; fi; done
        fi
        publish next-manifest "$manifest" 0600
        trap - EXIT HUP TERM INT
        exit 0
    fi
    sleep .25
done
fail 'service health check failed'
