from __future__ import annotations

import uuid
from typing import Any, Dict, List, Optional, Sequence

from .auth import utc_now
from .crypto_store import decrypt_text, encrypt_text
from .db import db
from .protocols import (
    PROTO_HYSTERIA2,
    PROTO_TROJAN_REALITY,
    PROTO_TROJAN_TLS,
    PROTO_VLESS_GRPC_TLS,
    PROTO_VLESS_REALITY,
    PROTO_VLESS_WS_TLS,
    enrich_node_view,
    ensure_hysteria_password,
    parse_protocols,
    protocols_to_json,
)


def _row_to_node(row, include_secret: bool = False) -> Dict[str, Any]:
    d = dict(row)
    ssh_enc = d.pop("ssh_secret_enc", "") or ""
    cert_enc = d.pop("tls_cert_pem_enc", "") or ""
    key_enc = d.pop("tls_key_pem_enc", "") or ""
    if include_secret:
        d["ssh_secret"] = decrypt_text(ssh_enc) if ssh_enc else ""
        d["tls_cert_pem"] = decrypt_text(cert_enc) if cert_enc else ""
        d["tls_key_pem"] = decrypt_text(key_enc) if key_enc else ""
    else:
        d["has_ssh_secret"] = bool(ssh_enc)
    d["has_tls_cert"] = bool(cert_enc and key_enc) or (
        (d.get("tls_cert_mode") == "path")
        and bool((d.get("tls_cert_path") or "").strip())
        and bool((d.get("tls_key_path") or "").strip())
    )
    if not d.get("protocols_json"):
        d["protocols_json"] = '["vless_reality"]'
    return enrich_node_view(d)


def list_users() -> List[Dict[str, Any]]:
    with db() as conn:
        rows = conn.execute(
            "SELECT id, name, uuid, enabled, remark, created_at FROM users ORDER BY id"
        ).fetchall()
        return [dict(r) for r in rows]


def get_user(user_id: int) -> Optional[Dict[str, Any]]:
    with db() as conn:
        row = conn.execute(
            "SELECT id, name, uuid, enabled, remark, created_at FROM users WHERE id = ?",
            (user_id,),
        ).fetchone()
        return dict(row) if row else None


def create_user(name: str, remark: str = "", user_uuid: Optional[str] = None, enabled: bool = True) -> int:
    uid = user_uuid or str(uuid.uuid4())
    with db() as conn:
        cur = conn.execute(
            "INSERT INTO users(name, uuid, enabled, remark, created_at) VALUES(?, ?, ?, ?, ?)",
            (name.strip(), uid, 1 if enabled else 0, remark.strip(), utc_now()),
        )
        return int(cur.lastrowid)


def update_user(user_id: int, name: str, remark: str, enabled: bool) -> None:
    with db() as conn:
        conn.execute(
            "UPDATE users SET name = ?, remark = ?, enabled = ? WHERE id = ?",
            (name.strip(), remark.strip(), 1 if enabled else 0, user_id),
        )


def delete_user(user_id: int) -> None:
    with db() as conn:
        conn.execute("DELETE FROM users WHERE id = ?", (user_id,))


def enabled_users() -> List[Dict[str, Any]]:
    with db() as conn:
        rows = conn.execute(
            "SELECT id, name, uuid, enabled, remark FROM users WHERE enabled = 1 ORDER BY id"
        ).fetchall()
        return [dict(r) for r in rows]


def list_nodes() -> List[Dict[str, Any]]:
    with db() as conn:
        rows = conn.execute("SELECT * FROM nodes ORDER BY id").fetchall()
        return [_row_to_node(r, include_secret=False) for r in rows]


def get_node(node_id: int, include_secret: bool = False) -> Optional[Dict[str, Any]]:
    with db() as conn:
        row = conn.execute("SELECT * FROM nodes WHERE id = ?", (node_id,)).fetchone()
        if not row:
            return None
        return _row_to_node(row, include_secret=include_secret)


def create_node(
    name: str,
    host: str,
    ssh_port: int,
    ssh_user: str,
    auth_type: str,
    ssh_secret: str,
    public_port: int = 443,
    sni: str = "www.microsoft.com",
    dest: str = "www.microsoft.com:443",
    protocols: Optional[Sequence[str]] = None,
    port_trojan_reality: int = 8443,
    port_trojan_tls: int = 9443,
    port_hysteria2: int = 5678,
    port_vless_ws_tls: int = 2083,
    port_vless_grpc_tls: int = 2053,
    tls_domain: str = "",
    tls_cert_mode: str = "paste",
    tls_cert_pem: str = "",
    tls_key_pem: str = "",
    tls_cert_path: str = "/usr/local/etc/xray/cert.pem",
    tls_key_path: str = "/usr/local/etc/xray/key.pem",
    ws_path: str = "/ws",
    grpc_service_name: str = "grpc",
    hysteria2_password: str = "",
) -> int:
    protos = protocols_to_json(protocols or [PROTO_VLESS_REALITY])
    hy_pass = ensure_hysteria_password(hysteria2_password) if PROTO_HYSTERIA2 in parse_protocols(protos) else ""
    with db() as conn:
        cur = conn.execute(
            """
            INSERT INTO nodes(
                name, host, ssh_port, ssh_user, auth_type, ssh_secret_enc,
                public_port, sni, dest, created_at, status, protocols_json,
                port_trojan_reality, port_trojan_tls, port_hysteria2,
                port_vless_ws_tls, port_vless_grpc_tls,
                tls_domain, tls_cert_mode, tls_cert_pem_enc, tls_key_pem_enc,
                tls_cert_path, tls_key_path, ws_path, grpc_service_name,
                hysteria2_password
            ) VALUES(?, ?, ?, ?, ?, ?, ?, ?, ?, ?, 'new', ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)
            """,
            (
                name.strip(),
                host.strip(),
                int(ssh_port),
                ssh_user.strip() or "root",
                auth_type if auth_type in ("password", "key") else "password",
                encrypt_text(ssh_secret or ""),
                int(public_port),
                sni.strip() or "www.microsoft.com",
                dest.strip() or "www.microsoft.com:443",
                utc_now(),
                protos,
                int(port_trojan_reality),
                int(port_trojan_tls),
                int(port_hysteria2),
                int(port_vless_ws_tls),
                int(port_vless_grpc_tls),
                tls_domain.strip(),
                tls_cert_mode if tls_cert_mode in ("paste", "path") else "paste",
                encrypt_text(tls_cert_pem) if (tls_cert_pem or "").strip() else "",
                encrypt_text(tls_key_pem) if (tls_key_pem or "").strip() else "",
                tls_cert_path.strip() or "/usr/local/etc/xray/cert.pem",
                tls_key_path.strip() or "/usr/local/etc/xray/key.pem",
                ws_path.strip() or "/ws",
                grpc_service_name.strip() or "grpc",
                hy_pass,
            ),
        )
        return int(cur.lastrowid)


def update_node(
    node_id: int,
    name: str,
    host: str,
    ssh_port: int,
    ssh_user: str,
    auth_type: str,
    ssh_secret: Optional[str],
    public_port: int,
    sni: str,
    dest: str,
    enabled: bool,
    protocols: Optional[Sequence[str]] = None,
    port_trojan_reality: int = 8443,
    port_trojan_tls: int = 9443,
    port_hysteria2: int = 5678,
    port_vless_ws_tls: int = 2083,
    port_vless_grpc_tls: int = 2053,
    tls_domain: str = "",
    tls_cert_mode: str = "paste",
    tls_cert_pem: Optional[str] = None,
    tls_key_pem: Optional[str] = None,
    tls_cert_path: str = "/usr/local/etc/xray/cert.pem",
    tls_key_path: str = "/usr/local/etc/xray/key.pem",
    ws_path: str = "/ws",
    grpc_service_name: str = "grpc",
    hysteria2_password: Optional[str] = None,
) -> None:
    node = get_node(node_id, include_secret=True)
    if not node:
        raise ValueError("节点不存在")
    secret_enc = encrypt_text(ssh_secret) if ssh_secret else encrypt_text(node.get("ssh_secret") or "")
    protos = protocols_to_json(protocols if protocols is not None else node.get("protocols") or [PROTO_VLESS_REALITY])

    if tls_cert_pem is not None and tls_cert_pem.strip():
        cert_enc = encrypt_text(tls_cert_pem)
    elif node.get("tls_cert_pem"):
        cert_enc = encrypt_text(node["tls_cert_pem"])
    else:
        cert_enc = ""

    if tls_key_pem is not None and tls_key_pem.strip():
        key_enc = encrypt_text(tls_key_pem)
    elif node.get("tls_key_pem"):
        key_enc = encrypt_text(node["tls_key_pem"])
    else:
        key_enc = ""

    hy_pass = node.get("hysteria2_password") or ""
    if PROTO_HYSTERIA2 in parse_protocols(protos):
        if hysteria2_password is not None and hysteria2_password.strip():
            hy_pass = hysteria2_password.strip()
        else:
            hy_pass = ensure_hysteria_password(hy_pass)

    with db() as conn:
        conn.execute(
            """
            UPDATE nodes SET
                name = ?, host = ?, ssh_port = ?, ssh_user = ?, auth_type = ?,
                ssh_secret_enc = ?, public_port = ?, sni = ?, dest = ?, enabled = ?,
                protocols_json = ?,
                port_trojan_reality = ?, port_trojan_tls = ?, port_hysteria2 = ?,
                port_vless_ws_tls = ?, port_vless_grpc_tls = ?,
                tls_domain = ?, tls_cert_mode = ?, tls_cert_pem_enc = ?, tls_key_pem_enc = ?,
                tls_cert_path = ?, tls_key_path = ?, ws_path = ?, grpc_service_name = ?,
                hysteria2_password = ?
            WHERE id = ?
            """,
            (
                name.strip(),
                host.strip(),
                int(ssh_port),
                ssh_user.strip() or "root",
                auth_type if auth_type in ("password", "key") else "password",
                secret_enc,
                int(public_port),
                sni.strip() or "www.microsoft.com",
                dest.strip() or "www.microsoft.com:443",
                1 if enabled else 0,
                protos,
                int(port_trojan_reality),
                int(port_trojan_tls),
                int(port_hysteria2),
                int(port_vless_ws_tls),
                int(port_vless_grpc_tls),
                tls_domain.strip(),
                tls_cert_mode if tls_cert_mode in ("paste", "path") else "paste",
                cert_enc,
                key_enc,
                tls_cert_path.strip() or "/usr/local/etc/xray/cert.pem",
                tls_key_path.strip() or "/usr/local/etc/xray/key.pem",
                ws_path.strip() or "/ws",
                grpc_service_name.strip() or "grpc",
                hy_pass,
                node_id,
            ),
        )


def delete_node(node_id: int) -> None:
    with db() as conn:
        conn.execute("DELETE FROM nodes WHERE id = ?", (node_id,))


def set_node_status(node_id: int, status: str, last_error: str = "") -> None:
    with db() as conn:
        conn.execute(
            "UPDATE nodes SET status = ?, last_error = ? WHERE id = ?",
            (status, last_error or "", node_id),
        )


def save_node_reality(
    node_id: int,
    private_key: str,
    public_key: str,
    short_id: str,
    status: str = "ready",
) -> None:
    with db() as conn:
        conn.execute(
            """
            UPDATE nodes SET private_key = ?, public_key = ?, short_id = ?,
                status = ?, last_error = '', provisioned_at = ?, last_synced_at = ?
            WHERE id = ?
            """,
            (private_key, public_key, short_id, status, utc_now(), utc_now(), node_id),
        )


def save_hysteria_password(node_id: int, password: str) -> None:
    with db() as conn:
        conn.execute("UPDATE nodes SET hysteria2_password = ? WHERE id = ?", (password, node_id))


def mark_node_ready(node_id: int) -> None:
    with db() as conn:
        conn.execute(
            "UPDATE nodes SET status = 'ready', last_error = '', provisioned_at = ?, last_synced_at = ? WHERE id = ?",
            (utc_now(), utc_now(), node_id),
        )


def mark_node_synced(node_id: int) -> None:
    with db() as conn:
        conn.execute(
            "UPDATE nodes SET last_synced_at = ?, status = CASE WHEN status = 'error' THEN status ELSE 'ready' END, last_error = '' WHERE id = ?",
            (utc_now(), node_id),
        )


def add_node_log(node_id: int, level: str, message: str) -> None:
    with db() as conn:
        conn.execute(
            "INSERT INTO node_logs(node_id, created_at, level, message) VALUES(?, ?, ?, ?)",
            (node_id, utc_now(), level, message),
        )


def list_node_logs(node_id: int, limit: int = 100) -> List[Dict[str, Any]]:
    with db() as conn:
        rows = conn.execute(
            "SELECT id, created_at, level, message FROM node_logs WHERE node_id = ? ORDER BY id DESC LIMIT ?",
            (node_id, limit),
        ).fetchall()
        return [dict(r) for r in rows]


def ready_nodes() -> List[Dict[str, Any]]:
    with db() as conn:
        rows = conn.execute(
            "SELECT * FROM nodes WHERE enabled = 1 AND status = 'ready' ORDER BY id"
        ).fetchall()
        out = []
        for r in rows:
            n = _row_to_node(r, include_secret=False)
            protos = parse_protocols(n.get("protocols_json"))
            ok = False
            if PROTO_VLESS_REALITY in protos or PROTO_TROJAN_REALITY in protos:
                ok = bool(n.get("public_key") and n.get("short_id"))
            if any(p in protos for p in (PROTO_TROJAN_TLS, PROTO_VLESS_WS_TLS, PROTO_VLESS_GRPC_TLS)):
                ok = ok or bool((n.get("tls_domain") or "").strip())
            if PROTO_HYSTERIA2 in protos:
                ok = ok or bool((n.get("hysteria2_password") or "").strip())
            if ok:
                out.append(n)
        return out
