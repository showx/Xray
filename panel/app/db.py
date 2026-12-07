from __future__ import annotations

import sqlite3
import threading
from contextlib import contextmanager
from typing import Iterator

from .paths import DB_PATH, ensure_data_dir

_lock = threading.Lock()


def _connect() -> sqlite3.Connection:
    ensure_data_dir()
    conn = sqlite3.connect(DB_PATH, check_same_thread=False)
    conn.row_factory = sqlite3.Row
    conn.execute("PRAGMA foreign_keys = ON")
    return conn


@contextmanager
def db() -> Iterator[sqlite3.Connection]:
    with _lock:
        conn = _connect()
        try:
            yield conn
            conn.commit()
        except Exception:
            conn.rollback()
            raise
        finally:
            conn.close()


SCHEMA = """
CREATE TABLE IF NOT EXISTS settings (
    key TEXT PRIMARY KEY,
    value TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS admin (
    id INTEGER PRIMARY KEY CHECK (id = 1),
    username TEXT NOT NULL,
    password_hash TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS users (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    name TEXT NOT NULL,
    uuid TEXT NOT NULL UNIQUE,
    enabled INTEGER NOT NULL DEFAULT 1,
    remark TEXT NOT NULL DEFAULT '',
    created_at TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS nodes (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    name TEXT NOT NULL,
    host TEXT NOT NULL,
    ssh_port INTEGER NOT NULL DEFAULT 22,
    ssh_user TEXT NOT NULL DEFAULT 'root',
    auth_type TEXT NOT NULL DEFAULT 'password',
    ssh_secret_enc TEXT NOT NULL DEFAULT '',
    public_port INTEGER NOT NULL DEFAULT 443,
    sni TEXT NOT NULL DEFAULT 'www.microsoft.com',
    dest TEXT NOT NULL DEFAULT 'www.microsoft.com:443',
    short_id TEXT NOT NULL DEFAULT '',
    private_key TEXT NOT NULL DEFAULT '',
    public_key TEXT NOT NULL DEFAULT '',
    status TEXT NOT NULL DEFAULT 'new',
    last_error TEXT NOT NULL DEFAULT '',
    last_synced_at TEXT NOT NULL DEFAULT '',
    provisioned_at TEXT NOT NULL DEFAULT '',
    created_at TEXT NOT NULL,
    enabled INTEGER NOT NULL DEFAULT 1,
    protocols_json TEXT NOT NULL DEFAULT '["vless_reality"]',
    port_trojan_reality INTEGER NOT NULL DEFAULT 8443,
    port_trojan_tls INTEGER NOT NULL DEFAULT 9443,
    port_hysteria2 INTEGER NOT NULL DEFAULT 5678,
    port_vless_ws_tls INTEGER NOT NULL DEFAULT 2083,
    port_vless_grpc_tls INTEGER NOT NULL DEFAULT 2053,
    tls_domain TEXT NOT NULL DEFAULT '',
    tls_cert_mode TEXT NOT NULL DEFAULT 'paste',
    tls_cert_pem_enc TEXT NOT NULL DEFAULT '',
    tls_key_pem_enc TEXT NOT NULL DEFAULT '',
    tls_cert_path TEXT NOT NULL DEFAULT '/usr/local/etc/xray/cert.pem',
    tls_key_path TEXT NOT NULL DEFAULT '/usr/local/etc/xray/key.pem',
    ws_path TEXT NOT NULL DEFAULT '/ws',
    grpc_service_name TEXT NOT NULL DEFAULT 'grpc',
    hysteria2_password TEXT NOT NULL DEFAULT ''
);

CREATE TABLE IF NOT EXISTS node_logs (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    node_id INTEGER NOT NULL,
    created_at TEXT NOT NULL,
    level TEXT NOT NULL,
    message TEXT NOT NULL,
    FOREIGN KEY(node_id) REFERENCES nodes(id) ON DELETE CASCADE
);
"""

# 旧库升级：缺列则补上（已有 Reality 节点继续可用）
_MIGRATE_COLUMNS = [
    ("protocols_json", "TEXT NOT NULL DEFAULT '[\"vless_reality\"]'"),
    ("port_trojan_reality", "INTEGER NOT NULL DEFAULT 8443"),
    ("port_trojan_tls", "INTEGER NOT NULL DEFAULT 9443"),
    ("port_hysteria2", "INTEGER NOT NULL DEFAULT 5678"),
    ("port_vless_ws_tls", "INTEGER NOT NULL DEFAULT 2083"),
    ("port_vless_grpc_tls", "INTEGER NOT NULL DEFAULT 2053"),
    ("tls_domain", "TEXT NOT NULL DEFAULT ''"),
    ("tls_cert_mode", "TEXT NOT NULL DEFAULT 'paste'"),
    ("tls_cert_pem_enc", "TEXT NOT NULL DEFAULT ''"),
    ("tls_key_pem_enc", "TEXT NOT NULL DEFAULT ''"),
    ("tls_cert_path", "TEXT NOT NULL DEFAULT '/usr/local/etc/xray/cert.pem'"),
    ("tls_key_path", "TEXT NOT NULL DEFAULT '/usr/local/etc/xray/key.pem'"),
    ("ws_path", "TEXT NOT NULL DEFAULT '/ws'"),
    ("grpc_service_name", "TEXT NOT NULL DEFAULT 'grpc'"),
    ("hysteria2_password", "TEXT NOT NULL DEFAULT ''"),
]


def _migrate(conn: sqlite3.Connection) -> None:
    cols = {row[1] for row in conn.execute("PRAGMA table_info(nodes)").fetchall()}
    for name, decl in _MIGRATE_COLUMNS:
        if name not in cols:
            conn.execute(f"ALTER TABLE nodes ADD COLUMN {name} {decl}")


def init_db() -> None:
    with db() as conn:
        conn.executescript(SCHEMA)
        _migrate(conn)
