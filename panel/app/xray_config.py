from __future__ import annotations

import base64
import json
import secrets
from typing import Any, Dict, List, Optional, Tuple

from cryptography.hazmat.primitives import serialization
from cryptography.hazmat.primitives.asymmetric import x25519

from .protocols import (
    PROTO_HYSTERIA2,
    PROTO_TROJAN_REALITY,
    PROTO_TROJAN_TLS,
    PROTO_VLESS_GRPC_TLS,
    PROTO_VLESS_REALITY,
    PROTO_VLESS_WS_TLS,
    get_proto_port,
    parse_protocols,
)


def generate_reality_keypair() -> tuple[str, str]:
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


def _enabled_users(users: List[Dict[str, Any]]) -> List[Dict[str, Any]]:
    return [u for u in users if u.get("enabled", 1)]


def _vless_clients(users: List[Dict[str, Any]], *, with_flow: bool) -> List[Dict[str, Any]]:
    clients = []
    for u in _enabled_users(users):
        item = {"id": u["uuid"], "email": u.get("name") or u["uuid"]}
        if with_flow:
            item["flow"] = "xtls-rprx-vision"
        clients.append(item)
    return clients


def _trojan_clients(users: List[Dict[str, Any]]) -> List[Dict[str, Any]]:
    # Trojan 密码复用账号 UUID，便于中心账号同步
    return [
        {"password": u["uuid"], "email": u.get("name") or u["uuid"]}
        for u in _enabled_users(users)
    ]


def _sniffing() -> Dict[str, Any]:
    return {"enabled": True, "destOverride": ["http", "tls", "quic"]}


def _reality_settings(node: Dict[str, Any]) -> Dict[str, Any]:
    return {
        "show": False,
        "dest": node.get("dest") or "www.microsoft.com:443",
        "xver": 0,
        "serverNames": [node.get("sni") or "www.microsoft.com"],
        "privateKey": node["private_key"],
        "shortIds": [node["short_id"], ""],
    }


def _tls_settings(cert_file: str, key_file: str) -> Dict[str, Any]:
    return {
        "certificates": [
            {
                "certificateFile": cert_file,
                "keyFile": key_file,
            }
        ]
    }


def resolve_cert_paths(node: Dict[str, Any]) -> Tuple[str, str]:
    mode = (node.get("tls_cert_mode") or "paste").strip()
    if mode == "path":
        return (
            (node.get("tls_cert_path") or "").strip(),
            (node.get("tls_key_path") or "").strip(),
        )
    # paste 模式：部署时写入固定路径
    return "/usr/local/etc/xray/cert.pem", "/usr/local/etc/xray/key.pem"


def build_xray_inbounds(node: Dict[str, Any], users: List[Dict[str, Any]]) -> List[Dict[str, Any]]:
    """按节点启用的协议生成 Xray inbounds（不含 Hysteria2）。"""
    enabled = parse_protocols(node.get("protocols_json"))
    inbounds: List[Dict[str, Any]] = []
    cert_file, key_file = resolve_cert_paths(node)

    if PROTO_VLESS_REALITY in enabled:
        inbounds.append(
            {
                "tag": "vless-reality",
                "listen": "0.0.0.0",
                "port": get_proto_port(node, PROTO_VLESS_REALITY),
                "protocol": "vless",
                "settings": {"clients": _vless_clients(users, with_flow=True), "decryption": "none"},
                "streamSettings": {
                    "network": "tcp",
                    "security": "reality",
                    "realitySettings": _reality_settings(node),
                },
                "sniffing": _sniffing(),
            }
        )

    if PROTO_TROJAN_REALITY in enabled:
        inbounds.append(
            {
                "tag": "trojan-reality",
                "listen": "0.0.0.0",
                "port": get_proto_port(node, PROTO_TROJAN_REALITY),
                "protocol": "trojan",
                "settings": {"clients": _trojan_clients(users)},
                "streamSettings": {
                    "network": "tcp",
                    "security": "reality",
                    "realitySettings": _reality_settings(node),
                },
                "sniffing": _sniffing(),
            }
        )

    if PROTO_TROJAN_TLS in enabled:
        inbounds.append(
            {
                "tag": "trojan-tls",
                "listen": "0.0.0.0",
                "port": get_proto_port(node, PROTO_TROJAN_TLS),
                "protocol": "trojan",
                "settings": {"clients": _trojan_clients(users)},
                "streamSettings": {
                    "network": "tcp",
                    "security": "tls",
                    "tlsSettings": _tls_settings(cert_file, key_file),
                },
                "sniffing": _sniffing(),
            }
        )

    if PROTO_VLESS_WS_TLS in enabled:
        path = node.get("ws_path") or "/ws"
        inbounds.append(
            {
                "tag": "vless-ws-tls",
                "listen": "0.0.0.0",
                "port": get_proto_port(node, PROTO_VLESS_WS_TLS),
                "protocol": "vless",
                "settings": {"clients": _vless_clients(users, with_flow=False), "decryption": "none"},
                "streamSettings": {
                    "network": "ws",
                    "security": "tls",
                    "tlsSettings": _tls_settings(cert_file, key_file),
                    "wsSettings": {"path": path},
                },
                "sniffing": _sniffing(),
            }
        )

    if PROTO_VLESS_GRPC_TLS in enabled:
        service = node.get("grpc_service_name") or "grpc"
        inbounds.append(
            {
                "tag": "vless-grpc-tls",
                "listen": "0.0.0.0",
                "port": get_proto_port(node, PROTO_VLESS_GRPC_TLS),
                "protocol": "vless",
                "settings": {"clients": _vless_clients(users, with_flow=False), "decryption": "none"},
                "streamSettings": {
                    "network": "grpc",
                    "security": "tls",
                    "tlsSettings": _tls_settings(cert_file, key_file),
                    "grpcSettings": {"serviceName": service},
                },
                "sniffing": _sniffing(),
            }
        )

    return inbounds


def build_server_config(node: Dict[str, Any], users: List[Dict[str, Any]]) -> Optional[Dict[str, Any]]:
    """生成 Xray 配置；若没有任何 Xray inbound 则返回 None（例如仅 Hysteria2）。"""
    inbounds = build_xray_inbounds(node, users)
    if not inbounds:
        return None
    return {
        "log": {"loglevel": "warning"},
        "inbounds": inbounds,
        "outbounds": [
            {"protocol": "freedom", "tag": "direct"},
            {"protocol": "blackhole", "tag": "block"},
        ],
    }


# 兼容旧调用签名
def build_server_config_legacy(
    *,
    users: List[Dict[str, Any]],
    listen_port: int,
    private_key: str,
    short_ids: List[str],
    dest: str,
    server_names: List[str],
) -> Dict[str, Any]:
    node = {
        "protocols_json": json.dumps([PROTO_VLESS_REALITY]),
        "public_port": listen_port,
        "private_key": private_key,
        "short_id": short_ids[0] if short_ids else "",
        "dest": dest,
        "sni": server_names[0] if server_names else "www.microsoft.com",
    }
    cfg = build_server_config(node, users)
    assert cfg is not None
    return cfg


def build_hysteria2_config(node: Dict[str, Any], cert_file: str, key_file: str) -> str:
    port = get_proto_port(node, PROTO_HYSTERIA2)
    password = node.get("hysteria2_password") or ""
    sni = (node.get("tls_domain") or node.get("sni") or "www.microsoft.com").strip()
    # YAML
    return (
        f"listen: :{port}\n"
        f"tls:\n"
        f"  cert: {cert_file}\n"
        f"  key: {key_file}\n"
        f"auth:\n"
        f"  type: password\n"
        f"  password: {password}\n"
        f"masquerade:\n"
        f"  type: proxy\n"
        f"  proxy:\n"
        f"    url: https://{sni}/\n"
        f"    rewriteHost: true\n"
    )


def config_to_json(config: Dict[str, Any]) -> str:
    return json.dumps(config, ensure_ascii=False, indent=2)
