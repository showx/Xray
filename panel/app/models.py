from __future__ import annotations

import uuid
from typing import Any, Dict, List, Optional

from .auth import utc_now
from .crypto_store import decrypt_text, encrypt_text
from .db import db


def _row_to_dict(row) -> Dict[str, Any]:
    return dict(row) if row is not None else {}


# ---- users ----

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


# ---- nodes ----

def list_nodes() -> List[Dict[str, Any]]:
    with db() as conn:
        rows = conn.execute("SELECT * FROM nodes ORDER BY id").fetchall()
        out = []
        for r in rows:
            d = dict(r)
            d.pop("ssh_secret_enc", None)
            d["has_ssh_secret"] = bool(r["ssh_secret_enc"])
            out.append(d)
        return out


def get_node(node_id: int, include_secret: bool = False) -> Optional[Dict[str, Any]]:
    with db() as conn:
        row = conn.execute("SELECT * FROM nodes WHERE id = ?", (node_id,)).fetchone()
        if not row:
            return None
        d = dict(row)
        if include_secret:
            d["ssh_secret"] = decrypt_text(d.pop("ssh_secret_enc", ""))
        else:
            d.pop("ssh_secret_enc", None)
            d["has_ssh_secret"] = bool(row["ssh_secret_enc"])
        return d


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
) -> int:
    with db() as conn:
        cur = conn.execute(
            """
            INSERT INTO nodes(
                name, host, ssh_port, ssh_user, auth_type, ssh_secret_enc,
                public_port, sni, dest, created_at, status
            ) VALUES(?, ?, ?, ?, ?, ?, ?, ?, ?, ?, 'new')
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
) -> None:
    node = get_node(node_id, include_secret=True)
    if not node:
        raise ValueError("节点不存在")
    secret_enc = encrypt_text(ssh_secret) if ssh_secret else encrypt_text(node.get("ssh_secret") or "")
    with db() as conn:
        conn.execute(
            """
            UPDATE nodes SET
                name = ?, host = ?, ssh_port = ?, ssh_user = ?, auth_type = ?,
                ssh_secret_enc = ?, public_port = ?, sni = ?, dest = ?, enabled = ?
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
            """
            SELECT * FROM nodes
            WHERE enabled = 1 AND status = 'ready' AND public_key != '' AND short_id != ''
            ORDER BY id
            """
        ).fetchall()
        out = []
        for r in rows:
            d = dict(r)
            d.pop("ssh_secret_enc", None)
            out.append(d)
        return out
