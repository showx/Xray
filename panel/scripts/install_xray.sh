#!/bin/bash
set -euo pipefail
export DEBIAN_FRONTEND=noninteractive

if [[ "$(id -u)" -ne 0 ]]; then
  echo "需要 root 权限安装 Xray" >&2
  exit 1
fi

ARCH=$(uname -m)
case "$ARCH" in
  x86_64|amd64) XRAY_ARCH=64 ;;
  aarch64|arm64) XRAY_ARCH=arm64-v8a ;;
  *) echo "不支持的架构: $ARCH" >&2; exit 1 ;;
esac

mkdir -p /usr/local/etc/xray /var/log/xray /usr/local/share/xray
TMP=$(mktemp -d)
cd "$TMP"

VER=$(curl -fsSL https://api.github.com/repos/XTLS/Xray-core/releases/latest | grep -oP '"tag_name":\s*"\K[^"]+' | head -1 || true)
if [[ -z "${VER:-}" ]]; then
  VER="v25.10.15"
fi
URL="https://github.com/XTLS/Xray-core/releases/download/${VER}/Xray-linux-${XRAY_ARCH}.zip"
curl -fsSL -o xray.zip "$URL"
unzip -o xray.zip xray geoip.dat geosite.dat >/dev/null
install -m 755 xray /usr/local/bin/xray
install -m 644 geoip.dat /usr/local/share/xray/geoip.dat
install -m 644 geosite.dat /usr/local/share/xray/geosite.dat

cat >/etc/systemd/system/xray.service <<'UNIT'
[Unit]
Description=Xray Service
Documentation=https://github.com/XTLS/Xray-core
After=network.target nss-lookup.target

[Service]
User=root
CapabilityBoundingSet=CAP_NET_ADMIN CAP_NET_BIND_SERVICE
AmbientCapabilities=CAP_NET_ADMIN CAP_NET_BIND_SERVICE
NoNewPrivileges=true
ExecStart=/usr/local/bin/xray run -config /usr/local/etc/xray/config.json
Restart=on-failure
RestartPreventExitStatus=23
LimitNPROC=10000
LimitNOFILE=1000000

[Install]
WantedBy=multi-user.target
UNIT

systemctl daemon-reload
systemctl enable xray
rm -rf "$TMP"
echo "XRAY_INSTALLED ${VER}"
