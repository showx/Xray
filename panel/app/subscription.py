from __future__ import annotations

import base64
from typing import Any, Dict, List, Tuple
from urllib.parse import quote

from .protocols import (
    PROTO_BY_ID,
    PROTO_HYSTERIA2,
    PROTO_TROJAN_REALITY,
    PROTO_TROJAN_TLS,
    PROTO_VLESS_GRPC_TLS,
    PROTO_VLESS_REALITY,
    PROTO_VLESS_WS_TLS,
    get_proto_port,
    parse_protocols,
)


def _yaml_escape(value: str) -> str:
    if value is None:
        return '""'
    needs = (
        any(c in value for c in ":#{}[],&*?|>!%@`'\\\"")
        or value.strip() != value
        or "\n" in value
        or value == ""
    )
    if needs:
        return '"' + value.replace("\\", "\\\\").replace('"', '\\"') + '"'
    return value


def _line_name(node: Dict[str, Any], user: Dict[str, Any], proto_id: str) -> str:
    short = {
        PROTO_VLESS_REALITY: "VLESS-Reality",
        PROTO_TROJAN_REALITY: "Trojan-Reality",
        PROTO_TROJAN_TLS: "Trojan-TLS",
        PROTO_HYSTERIA2: "Hysteria2",
        PROTO_VLESS_WS_TLS: "VLESS-WS",
        PROTO_VLESS_GRPC_TLS: "VLESS-gRPC",
    }.get(proto_id, proto_id)
    return f"{node['name']}-{short}-{user['name']}"


def _can_emit(node: Dict[str, Any], proto_id: str) -> bool:
    if proto_id in (PROTO_VLESS_REALITY, PROTO_TROJAN_REALITY):
        return bool(node.get("public_key") and node.get("short_id"))
    if proto_id in (PROTO_TROJAN_TLS, PROTO_VLESS_WS_TLS, PROTO_VLESS_GRPC_TLS):
        return bool((node.get("tls_domain") or "").strip())
    if proto_id == PROTO_HYSTERIA2:
        return bool((node.get("hysteria2_password") or "").strip())
    return False


def build_share_link(user: Dict[str, Any], node: Dict[str, Any], proto_id: str) -> str:
    host = node["host"]
    name = _line_name(node, user, proto_id)
    port = get_proto_port(node, proto_id)

    if proto_id == PROTO_VLESS_REALITY:
        params = (
            f"encryption=none&flow=xtls-rprx-vision&security=reality"
            f"&sni={quote(node['sni'])}&fp=chrome&pbk={quote(node['public_key'])}"
            f"&sid={quote(node['short_id'])}&type=tcp&headerType=none"
        )
        return f"vless://{user['uuid']}@{host}:{port}?{params}#{quote(name)}"

    if proto_id == PROTO_TROJAN_REALITY:
        params = (
            f"security=reality&sni={quote(node['sni'])}&fp=chrome"
            f"&pbk={quote(node['public_key'])}&sid={quote(node['short_id'])}"
            f"&type=tcp&headerType=none"
        )
        return f"trojan://{user['uuid']}@{host}:{port}?{params}#{quote(name)}"

    if proto_id == PROTO_TROJAN_TLS:
        domain = node.get("tls_domain") or host
        params = f"security=tls&sni={quote(domain)}&fp=chrome&type=tcp&allowInsecure=0"
        return f"trojan://{user['uuid']}@{host}:{port}?{params}#{quote(name)}"

    if proto_id == PROTO_VLESS_WS_TLS:
        domain = node.get("tls_domain") or host
        path = quote(node.get("ws_path") or "/ws", safe="")
        params = (
            f"encryption=none&security=tls&sni={quote(domain)}&fp=chrome"
            f"&type=ws&host={quote(domain)}&path={path}"
        )
        return f"vless://{user['uuid']}@{host}:{port}?{params}#{quote(name)}"

    if proto_id == PROTO_VLESS_GRPC_TLS:
        domain = node.get("tls_domain") or host
        service = quote(node.get("grpc_service_name") or "grpc", safe="")
        params = (
            f"encryption=none&security=tls&sni={quote(domain)}&fp=chrome"
            f"&type=grpc&serviceName={service}&mode=gun"
        )
        return f"vless://{user['uuid']}@{host}:{port}?{params}#{quote(name)}"

    if proto_id == PROTO_HYSTERIA2:
        # hysteria2://password@host:port/?sni=...
        password = node.get("hysteria2_password") or ""
        sni = node.get("tls_domain") or node.get("sni") or "www.microsoft.com"
        params = f"sni={quote(sni)}&insecure=1"
        return f"hysteria2://{quote(password, safe='')}@{host}:{port}/?{params}#{quote(name)}"

    raise ValueError(f"未知协议: {proto_id}")


def iter_lines(users: List[Dict[str, Any]], nodes: List[Dict[str, Any]]) -> List[Tuple[str, str, Dict[str, Any]]]:
    """返回 (display_name, share_link_or_empty, clash_proxy_dict)。"""
    out = []
    for user in users:
        for node in nodes:
            for proto_id in parse_protocols(node.get("protocols_json")):
                if not _can_emit(node, proto_id):
                    continue
                name = _line_name(node, user, proto_id)
                link = build_share_link(user, node, proto_id)
                proxy = build_clash_proxy(user, node, proto_id, name)
                out.append((name, link, proxy))
    return out


def build_clash_proxy(user: Dict[str, Any], node: Dict[str, Any], proto_id: str, name: str) -> Dict[str, Any]:
    host = node["host"]
    port = get_proto_port(node, proto_id)

    if proto_id == PROTO_VLESS_REALITY:
        return {
            "name": name,
            "type": "vless",
            "server": host,
            "port": port,
            "uuid": user["uuid"],
            "network": "tcp",
            "tls": True,
            "udp": True,
            "flow": "xtls-rprx-vision",
            "servername": node["sni"],
            "client-fingerprint": "chrome",
            "reality-opts": {"public-key": node["public_key"], "short-id": node["short_id"]},
        }

    if proto_id == PROTO_TROJAN_REALITY:
        return {
            "name": name,
            "type": "trojan",
            "server": host,
            "port": port,
            "password": user["uuid"],
            "network": "tcp",
            "udp": True,
            "sni": node["sni"],
            "client-fingerprint": "chrome",
            "reality-opts": {"public-key": node["public_key"], "short-id": node["short_id"]},
        }

    if proto_id == PROTO_TROJAN_TLS:
        domain = node.get("tls_domain") or host
        return {
            "name": name,
            "type": "trojan",
            "server": host,
            "port": port,
            "password": user["uuid"],
            "network": "tcp",
            "udp": True,
            "sni": domain,
            "client-fingerprint": "chrome",
            "skip-cert-verify": False,
        }

    if proto_id == PROTO_VLESS_WS_TLS:
        domain = node.get("tls_domain") or host
        return {
            "name": name,
            "type": "vless",
            "server": host,
            "port": port,
            "uuid": user["uuid"],
            "network": "ws",
            "tls": True,
            "udp": True,
            "servername": domain,
            "client-fingerprint": "chrome",
            "ws-opts": {"path": node.get("ws_path") or "/ws", "headers": {"Host": domain}},
        }

    if proto_id == PROTO_VLESS_GRPC_TLS:
        domain = node.get("tls_domain") or host
        return {
            "name": name,
            "type": "vless",
            "server": host,
            "port": port,
            "uuid": user["uuid"],
            "network": "grpc",
            "tls": True,
            "udp": True,
            "servername": domain,
            "client-fingerprint": "chrome",
            "grpc-opts": {"grpc-service-name": node.get("grpc_service_name") or "grpc"},
        }

    if proto_id == PROTO_HYSTERIA2:
        sni = node.get("tls_domain") or node.get("sni") or "www.microsoft.com"
        return {
            "name": name,
            "type": "hysteria2",
            "server": host,
            "port": port,
            "password": node.get("hysteria2_password") or "",
            "sni": sni,
            "skip-cert-verify": True,
        }

    raise ValueError(proto_id)


def build_vless_link(user: Dict[str, Any], node: Dict[str, Any]) -> str:
    """兼容旧接口：默认 Reality 线路。"""
    return build_share_link(user, node, PROTO_VLESS_REALITY)


def build_v2rayn_subscription(users: List[Dict[str, Any]], nodes: List[Dict[str, Any]]) -> str:
    lines = [link for _, link, _ in iter_lines(users, nodes)]
    return base64.b64encode("\n".join(lines).encode("utf-8")).decode("ascii")


def build_clash_meta(users: List[Dict[str, Any]], nodes: List[Dict[str, Any]]) -> str:
    rows = iter_lines(users, nodes)
    header = [
        "# 由 Xray 集群面板生成，供 Clash Meta / Clash Verge 导入",
        "# 策略组仅含节点线路（多协议分线路），请在「线路选择」中切换",
        "mixed-port: 7890",
        "allow-lan: false",
        "mode: rule",
        "log-level: info",
        "ipv6: false",
    ]
    if not rows:
        return "\n".join(
            header
            + [
                "proxies: []",
                "proxy-groups:",
                "  - name: 线路选择",
                "    type: select",
                "    proxies: []",
                "rules:",
                "  - MATCH,线路选择",
                "",
            ]
        )

    lines = header + ["proxies:"]
    names = []
    for name, _link, proxy in rows:
        names.append(name)
        lines.append(f"  - name: {_yaml_escape(proxy['name'])}")
        lines.append(f"    type: {proxy['type']}")
        lines.append(f"    server: {proxy['server']}")
        lines.append(f"    port: {proxy['port']}")
        if proxy["type"] == "vless":
            lines.append(f"    uuid: {proxy['uuid']}")
            lines.append(f"    network: {proxy['network']}")
            lines.append("    tls: true")
            lines.append("    udp: true")
            if proxy.get("flow"):
                lines.append(f"    flow: {proxy['flow']}")
            lines.append(f"    servername: {_yaml_escape(proxy['servername'])}")
            lines.append(f"    client-fingerprint: {proxy.get('client-fingerprint', 'chrome')}")
            if proxy.get("reality-opts"):
                lines.append("    reality-opts:")
                lines.append(f"      public-key: {_yaml_escape(proxy['reality-opts']['public-key'])}")
                lines.append(f"      short-id: {_yaml_escape(proxy['reality-opts']['short-id'])}")
            if proxy.get("ws-opts"):
                lines.append("    ws-opts:")
                lines.append(f"      path: {_yaml_escape(proxy['ws-opts']['path'])}")
                lines.append("      headers:")
                lines.append(f"        Host: {_yaml_escape(proxy['ws-opts']['headers']['Host'])}")
            if proxy.get("grpc-opts"):
                lines.append("    grpc-opts:")
                lines.append(
                    f"      grpc-service-name: {_yaml_escape(proxy['grpc-opts']['grpc-service-name'])}"
                )
        elif proxy["type"] == "trojan":
            lines.append(f"    password: {_yaml_escape(proxy['password'])}")
            lines.append(f"    network: {proxy.get('network', 'tcp')}")
            lines.append("    udp: true")
            lines.append(f"    sni: {_yaml_escape(proxy['sni'])}")
            lines.append(f"    client-fingerprint: {proxy.get('client-fingerprint', 'chrome')}")
            if proxy.get("reality-opts"):
                lines.append("    reality-opts:")
                lines.append(f"      public-key: {_yaml_escape(proxy['reality-opts']['public-key'])}")
                lines.append(f"      short-id: {_yaml_escape(proxy['reality-opts']['short-id'])}")
            if "skip-cert-verify" in proxy:
                lines.append(f"    skip-cert-verify: {'true' if proxy['skip-cert-verify'] else 'false'}")
        elif proxy["type"] == "hysteria2":
            lines.append(f"    password: {_yaml_escape(proxy['password'])}")
            lines.append(f"    sni: {_yaml_escape(proxy['sni'])}")
            lines.append(f"    skip-cert-verify: {'true' if proxy.get('skip-cert-verify') else 'false'}")

    lines.append("proxy-groups:")
    lines.append("  - name: 线路选择")
    lines.append("    type: select")
    lines.append("    proxies:")
    for n in names:
        lines.append(f"      - {_yaml_escape(n)}")
    lines.append("rules:")
    lines.append("  - MATCH,线路选择")
    lines.append("")
    return "\n".join(lines)


def list_node_share_links(node: Dict[str, Any], users: List[Dict[str, Any]]) -> List[Dict[str, str]]:
    items = []
    for user in users:
        for proto_id in parse_protocols(node.get("protocols_json")):
            if not _can_emit(node, proto_id):
                continue
            items.append(
                {
                    "user": user["name"],
                    "protocol": PROTO_BY_ID[proto_id]["label"],
                    "link": build_share_link(user, node, proto_id),
                }
            )
    return items
