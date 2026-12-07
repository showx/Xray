#!/bin/bash
set -euo pipefail
if [[ "$(id -u)" -ne 0 ]]; then
  echo "需要 root 权限安装 Hysteria2" >&2
  exit 1
fi
ARCH=$(uname -m)
case "$ARCH" in
  x86_64|amd64) HY_ARCH=amd64 ;;
  aarch64|arm64) HY_ARCH=arm64 ;;
  *) echo "不支持的架构: $ARCH" >&2; exit 1 ;;
esac
mkdir -p /etc/hysteria /usr/local/bin
TMP=$(mktemp -d)
cd "$TMP"
VER=$(curl -fsSL https://api.github.com/repos/apernet/hysteria/releases/latest | grep -oP '"tag_name":\s*"\K[^"]+' | head -1 || true)
if [[ -z "${VER:-}" ]]; then
  VER="app/v2.6.1"
fi
# tag like app/v2.6.1 -> asset hysteria-linux-amd64
ASSET_VER=${VER#app/}
URL="https://github.com/apernet/hysteria/releases/download/${VER}/hysteria-linux-${HY_ARCH}"
curl -fsSL -o hysteria "$URL"
install -m 755 hysteria /usr/local/bin/hysteria

cat >/etc/systemd/system/hysteria-server.service <<'UNIT'
[Unit]
Description=Hysteria2 Server
After=network.target

[Service]
ExecStart=/usr/local/bin/hysteria server -c /etc/hysteria/config.yaml
Restart=on-failure
LimitNOFILE=1048576

[Install]
WantedBy=multi-user.target
UNIT

systemctl daemon-reload
systemctl enable hysteria-server
rm -rf "$TMP"
echo "HYSTERIA2_INSTALLED ${VER}"
