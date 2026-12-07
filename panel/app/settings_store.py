from __future__ import annotations

import secrets
from typing import Optional

from .db import db


def get_setting(key: str, default: Optional[str] = None) -> Optional[str]:
    with db() as conn:
        row = conn.execute("SELECT value FROM settings WHERE key = ?", (key,)).fetchone()
        return row["value"] if row else default


def set_setting(key: str, value: str) -> None:
    with db() as conn:
        conn.execute(
            "INSERT INTO settings(key, value) VALUES(?, ?) ON CONFLICT(key) DO UPDATE SET value = excluded.value",
            (key, value),
        )


def ensure_subscription_token() -> str:
    token = get_setting("subscription_token")
    if not token:
        token = secrets.token_urlsafe(24)
        set_setting("subscription_token", token)
    return token


def ensure_panel_defaults() -> None:
    if not get_setting("panel_title"):
        set_setting("panel_title", "Xray 集群面板")
    if not get_setting("listen_host"):
        set_setting("listen_host", "0.0.0.0")
    if not get_setting("listen_port"):
        set_setting("listen_port", "8080")
    ensure_subscription_token()
