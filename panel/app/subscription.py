from __future__ import annotations

import base64
from typing import Any, Dict, List
from urllib.parse import quote


def build_vless_link(user: Dict[str, Any], node: Dict[str, Any]) -> str:
    name = f"{node['name']}-{user['name']}"
    params = (
        f"encryption=none&flow=xtls-rprx-vision&security=reality"
        f"&sni={quote(node['sni'])}&fp=chrome&pbk={quote(node['public_key'])}"
        f"&sid={quote(node['short_id'])}&type=tcp&headerType=none"
    )
    return (
        f"vless://{user['uuid']}@{node['host']}:{int(node['public_port'])}"
        f"?{params}#{quote(name)}"
    )


def build_v2rayn_subscription(users: List[Dict[str, Any]], nodes: List[Dict[str, Any]]) -> str:
    lines: List[str] = []
    for user in users:
        for node in nodes:
            lines.append(build_vless_link(user, node))
    raw = "\n".join(lines)
    return base64.b64encode(raw.encode("utf-8")).decode("ascii")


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


def build_clash_meta(users: List[Dict[str, Any]], nodes: List[Dict[str, Any]]) -> str:
    """生成 Clash Meta 配置。策略组只含可选线路，不含 DIRECT/REJECT/PROXY。"""
    proxies = []
    proxy_names = []
    for user in users:
        for node in nodes:
            pname = f"{node['name']}-{user['name']}"
            proxy_names.append(pname)
            proxies.append(
                {
                    "name": pname,
                    "type": "vless",
                    "server": node["host"],
                    "port": int(node["public_port"]),
                    "uuid": user["uuid"],
                    "network": "tcp",
                    "tls": True,
                    "udp": True,
                    "flow": "xtls-rprx-vision",
                    "servername": node["sni"],
                    "client-fingerprint": "chrome",
                    "reality-opts": {
                        "public-key": node["public_key"],
                        "short-id": node["short_id"],
                    },
                }
            )

    header = [
        "# 由 Xray 集群面板生成，供 Clash Meta / Clash Verge 导入",
        "# 策略组仅含节点线路，请在「线路选择」中切换",
        "mixed-port: 7890",
        "allow-lan: false",
        "mode: rule",
        "log-level: info",
        "ipv6: false",
    ]

    if not proxy_names:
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
    for p in proxies:
        lines.append(f"  - name: {_yaml_escape(p['name'])}")
        lines.append(f"    type: {p['type']}")
        lines.append(f"    server: {p['server']}")
        lines.append(f"    port: {p['port']}")
        lines.append(f"    uuid: {p['uuid']}")
        lines.append(f"    network: {p['network']}")
        lines.append("    tls: true")
        lines.append("    udp: true")
        lines.append(f"    flow: {p['flow']}")
        lines.append(f"    servername: {_yaml_escape(p['servername'])}")
        lines.append(f"    client-fingerprint: {p['client-fingerprint']}")
        lines.append("    reality-opts:")
        lines.append(f"      public-key: {_yaml_escape(p['reality-opts']['public-key'])}")
        lines.append(f"      short-id: {_yaml_escape(p['reality-opts']['short-id'])}")

    lines.append("proxy-groups:")
    lines.append("  - name: 线路选择")
    lines.append("    type: select")
    lines.append("    proxies:")
    for n in proxy_names:
        lines.append(f"      - {_yaml_escape(n)}")
    lines.append("rules:")
    lines.append("  - MATCH,线路选择")
    lines.append("")
    return "\n".join(lines)
