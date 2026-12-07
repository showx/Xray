from __future__ import annotations

import json
import secrets
from typing import Any, Dict, List, Optional, Sequence

# 协议 ID（公网禁止裸 TCP）
PROTO_VLESS_REALITY = "vless_reality"
PROTO_TROJAN_REALITY = "trojan_reality"
PROTO_TROJAN_TLS = "trojan_tls"
PROTO_HYSTERIA2 = "hysteria2"
PROTO_VLESS_WS_TLS = "vless_ws_tls"
PROTO_VLESS_GRPC_TLS = "vless_grpc_tls"

ALL_PROTOCOLS: List[Dict[str, Any]] = [
    {
        "id": PROTO_VLESS_REALITY,
        "label": "VLESS + Reality + Vision",
        "hint": "默认推荐；无需域名与证书；TCP",
        "needs_reality": True,
        "needs_tls_cert": False,
        "default_port": 443,
        "transport": "tcp",
    },
    {
        "id": PROTO_TROJAN_REALITY,
        "label": "Trojan + Reality",
        "hint": "无需域名；用 Reality 伪装；密码沿用各账号 UUID",
        "needs_reality": True,
        "needs_tls_cert": False,
        "default_port": 8443,
        "transport": "tcp",
    },
    {
        "id": PROTO_TROJAN_TLS,
        "label": "Trojan + TLS",
        "hint": "需要域名与有效证书（粘贴或填写 VPS 上已有路径）",
        "needs_reality": False,
        "needs_tls_cert": True,
        "default_port": 9443,
        "transport": "tcp",
    },
    {
        "id": PROTO_HYSTERIA2,
        "label": "Hysteria2",
        "hint": "UDP/QUIC 补充线路；部分网络会限速或封锁 UDP；自动生成密码",
        "needs_reality": False,
        "needs_tls_cert": False,  # 无证书时在 VPS 上自签
        "default_port": 5678,
        "transport": "udp",
    },
    {
        "id": PROTO_VLESS_WS_TLS,
        "label": "VLESS + WebSocket + TLS",
        "hint": "适合挂 CDN；需要域名与证书",
        "needs_reality": False,
        "needs_tls_cert": True,
        "default_port": 2083,
        "transport": "ws",
    },
    {
        "id": PROTO_VLESS_GRPC_TLS,
        "label": "VLESS + gRPC + TLS",
        "hint": "适合挂 CDN；需要域名与证书",
        "needs_reality": False,
        "needs_tls_cert": True,
        "default_port": 2053,
        "transport": "grpc",
    },
]

PROTO_BY_ID = {p["id"]: p for p in ALL_PROTOCOLS}
DEFAULT_ENABLED = [PROTO_VLESS_REALITY]


def default_protocols_json() -> str:
    return json.dumps(DEFAULT_ENABLED)


def parse_protocols(raw: Any) -> List[str]:
    if raw is None or raw == "":
        return list(DEFAULT_ENABLED)
    if isinstance(raw, list):
        items = raw
    else:
        try:
            items = json.loads(raw)
        except Exception:
            items = [str(raw)]
    out: List[str] = []
    for item in items:
        pid = str(item).strip()
        if pid in PROTO_BY_ID and pid not in out:
            out.append(pid)
    return out or list(DEFAULT_ENABLED)


def protocols_to_json(ids: Sequence[str]) -> str:
    cleaned = parse_protocols(list(ids))
    return json.dumps(cleaned)


def port_field(proto_id: str) -> str:
    return {
        PROTO_VLESS_REALITY: "public_port",
        PROTO_TROJAN_REALITY: "port_trojan_reality",
        PROTO_TROJAN_TLS: "port_trojan_tls",
        PROTO_HYSTERIA2: "port_hysteria2",
        PROTO_VLESS_WS_TLS: "port_vless_ws_tls",
        PROTO_VLESS_GRPC_TLS: "port_vless_grpc_tls",
    }[proto_id]


def get_proto_port(node: Dict[str, Any], proto_id: str) -> int:
    field = port_field(proto_id)
    raw = node.get(field)
    if raw in (None, ""):
        return int(PROTO_BY_ID[proto_id]["default_port"])
    return int(raw)


def node_needs_reality(node: Dict[str, Any]) -> bool:
    return any(PROTO_BY_ID[p]["needs_reality"] for p in parse_protocols(node.get("protocols_json")))


def node_needs_tls_cert(node: Dict[str, Any]) -> bool:
    return any(PROTO_BY_ID[p]["needs_tls_cert"] for p in parse_protocols(node.get("protocols_json")))


def tls_material_ready(node: Dict[str, Any], *, include_secret: bool = False) -> bool:
    domain = (node.get("tls_domain") or "").strip()
    if not domain:
        return False
    mode = (node.get("tls_cert_mode") or "paste").strip()
    if mode == "path":
        return bool((node.get("tls_cert_path") or "").strip() and (node.get("tls_key_path") or "").strip())
    # paste
    cert = node.get("tls_cert_pem") if include_secret else None
    key = node.get("tls_key_pem") if include_secret else None
    if include_secret:
        return bool((cert or "").strip() and (key or "").strip())
    return bool(node.get("has_tls_cert"))


def validate_node_protocols(node: Dict[str, Any], *, include_secret: bool = False) -> List[str]:
    """返回人类可读错误；空列表表示可部署。"""
    errors: List[str] = []
    enabled = parse_protocols(node.get("protocols_json"))
    if not enabled:
        errors.append("请至少启用一种协议")
        return errors

    ports = []
    for pid in enabled:
        port = get_proto_port(node, pid)
        if port < 1 or port > 65535:
            errors.append(f"{PROTO_BY_ID[pid]['label']} 端口无效")
        ports.append((pid, port, PROTO_BY_ID[pid]["transport"]))

    # 同传输层端口冲突
    seen = {}
    for pid, port, transport in ports:
        key = (transport, port)
        if key in seen:
            errors.append(
                f"端口冲突：{PROTO_BY_ID[seen[key]]['label']} 与 {PROTO_BY_ID[pid]['label']} "
                f"都使用 {transport.upper()} {port}"
            )
        else:
            seen[key] = pid

    if node_needs_tls_cert(node) and not tls_material_ready(node, include_secret=include_secret):
        errors.append("已启用需要证书的协议，请填写 TLS 域名，并粘贴证书/私钥，或指定 VPS 上已有证书路径")

    return errors


def ensure_hysteria_password(existing: str = "") -> str:
    if (existing or "").strip():
        return existing.strip()
    return secrets.token_urlsafe(18)


def enrich_node_view(node: Dict[str, Any]) -> Dict[str, Any]:
    """给模板/API 用的派生字段。"""
    n = dict(node)
    enabled = parse_protocols(n.get("protocols_json"))
    n["protocols"] = enabled
    n["protocol_flags"] = {p["id"]: (p["id"] in enabled) for p in ALL_PROTOCOLS}
    n["protocol_labels"] = [PROTO_BY_ID[i]["label"] for i in enabled]
    n["needs_tls_cert"] = node_needs_tls_cert(n)
    n["needs_reality"] = node_needs_reality(n)
    return n
