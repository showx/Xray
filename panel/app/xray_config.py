from __future__ import annotations

import base64
import json
import secrets
from typing import Any, Dict, List

from cryptography.hazmat.primitives import serialization
from cryptography.hazmat.primitives.asymmetric import x25519


def generate_reality_keypair() -> tuple[str, str]:
    """生成 Reality 用的 x25519 密钥对（与 xray x25519 输出兼容的 base64）。"""
    private = x25519.X25519PrivateKey.generate()
    private_bytes = private.private_bytes(
        encoding=serialization.Encoding.Raw,
        format=serialization.PrivateFormat.Raw,
        encryption_algorithm=serialization.NoEncryption(),
    )
    public_bytes = private.public_key().public_bytes(
        encoding=serialization.Encoding.Raw,
        format=serialization.PublicFormat.Raw,
    )
    priv_b64 = base64.urlsafe_b64encode(private_bytes).decode("ascii").rstrip("=")
    pub_b64 = base64.urlsafe_b64encode(public_bytes).decode("ascii").rstrip("=")
    return priv_b64, pub_b64


def generate_short_id() -> str:
    return secrets.token_hex(8)


def build_server_config(
    *,
    users: List[Dict[str, Any]],
    listen_port: int,
    private_key: str,
    short_ids: List[str],
    dest: str,
    server_names: List[str],
) -> Dict[str, Any]:
    """生成公网节点安全配置：仅 VLESS + Reality + Vision，不做明文 TCP。"""
    clients = []
    for u in users:
        if not u.get("enabled", 1):
            continue
        clients.append(
            {
                "id": u["uuid"],
                "email": u.get("name") or u["uuid"],
                "flow": "xtls-rprx-vision",
            }
        )

    return {
        "log": {"loglevel": "warning"},
        "inbounds": [
            {
                "tag": "vless-reality",
                "listen": "0.0.0.0",
                "port": int(listen_port),
                "protocol": "vless",
                "settings": {
                    "clients": clients,
                    "decryption": "none",
                },
                "streamSettings": {
                    "network": "tcp",
                    "security": "reality",
                    "realitySettings": {
                        "show": False,
                        "dest": dest,
                        "xver": 0,
                        "serverNames": server_names,
                        "privateKey": private_key,
                        "shortIds": short_ids,
                    },
                },
                "sniffing": {
                    "enabled": True,
                    "destOverride": ["http", "tls", "quic"],
                },
            }
        ],
        "outbounds": [
            {"protocol": "freedom", "tag": "direct"},
            {"protocol": "blackhole", "tag": "block"},
        ],
    }


def config_to_json(config: Dict[str, Any]) -> str:
    return json.dumps(config, ensure_ascii=False, indent=2)
