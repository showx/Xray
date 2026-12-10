#!/bin/bash
# Run the unprivileged transaction with isolated destinations and simulated systemd.
set -euo pipefail
tmp=$(mktemp -d)
trap 'rm -rf -- "$tmp"' EXIT
export root="$tmp/root"
mkdir -p "$root"/{run/lock,etc/systemd/system,usr/local/bin} "$tmp/mock" "$tmp/stage"
sed -e "s|/run/lock|$root/run/lock|g" -e "s|/usr/local|$root/usr/local|g" \
    -e "s|/var/lib/xraypanel|$root/var/lib/xraypanel|g" \
    -e "s|/etc/systemd|$root/etc/systemd|g" -e "s|/etc/hysteria|$root/etc/hysteria|g" \
    apply.sh >"$tmp/stage/apply.sh"
export PATH="$tmp/mock:$PATH"
cd "$tmp/stage"
printf '#!/bin/sh\nexit 0\n' >"$tmp/mock/flock"
printf '#!/bin/sh\necho "LISTEN pid=222,"\n' >"$tmp/mock/ss"
printf '#!/bin/sh\nexit 0\n' >"$root/usr/local/bin/xray"
cat >"$tmp/mock/systemctl" <<'STUB'
#!/bin/bash
set -eu
case "$1" in
    show)
        case "$4" in
            FragmentPath) f="$root/etc/systemd/system/$2.service"; [[ ! -f "$f" ]] || echo "$f";;
            MainPID) echo 222;;
        esac ;;
    is-active) [[ -f "$root/active-$3" ]] ;;
    is-enabled) [[ -f "$root/enabled-$3" ]] ;;
    enable) touch "$root/enabled-$2" ;;
    start|restart)
        if [[ "$1" == restart && -f "$root/reject" ]]; then exit 1; fi
        touch "$root/active-$2" ;;
    stop) rm -f "$root/active-$2" ;;
    disable)
        svc="${@: -1}"; rm -f "$root/enabled-$svc"
        if [[ "$2" == --now ]]; then rm -f "$root/active-$svc"; fi ;;
    daemon-reload) ;;
    *) exit 2 ;;
esac
STUB
chmod +x "$tmp/mock/"* "$root/usr/local/bin/xray"
echo old >xray.json; cp xray.json test-xray.json
echo 7 >node-id
echo 'xray tcp 443' >ports
bash apply.sh
dest="$root/usr/local/etc/xray/config.json"
[[ "$(cat "$dest")" == old && -f "$root/active-xray" && -f "$root/enabled-xray" ]]
echo new >xray.json; touch "$root/reject"
if bash apply.sh >result; then exit 8; fi
grep -q 'rollback completed' result
[[ "$(cat "$dest")" == old && -f "$root/active-xray" && -f "$root/enabled-xray" ]]
rm "$root/reject" xray.json
: >ports
touch retire retire-xray
svcfile="$root/etc/systemd/system/xray.service"
cp "$svcfile" managed; echo '# locally modified' >>"$svcfile"
if bash apply.sh >result; then exit 9; fi
grep -q 'unmanaged service' result
[[ -f "$root/active-xray" && -f "$root/enabled-xray" ]]
cp managed "$svcfile"
bash apply.sh
[[ ! -f "$root/active-xray" && ! -f "$root/enabled-xray" ]]
