from __future__ import annotations

from datetime import datetime, timezone
from typing import Optional

from fastapi import Depends, Form, HTTPException, Request, status
from fastapi.responses import RedirectResponse
from passlib.context import CryptContext

from .db import db
from .settings_store import ensure_panel_defaults

pwd_context = CryptContext(schemes=["bcrypt"], deprecated="auto")
SESSION_KEY = "admin_user"


def utc_now() -> str:
    return datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")


def hash_password(password: str) -> str:
    return pwd_context.hash(password)


def verify_password(password: str, password_hash: str) -> bool:
    return pwd_context.verify(password, password_hash)


def admin_exists() -> bool:
    with db() as conn:
        row = conn.execute("SELECT id FROM admin WHERE id = 1").fetchone()
        return row is not None


def create_admin(username: str, password: str) -> None:
    ensure_panel_defaults()
    with db() as conn:
        conn.execute(
            "INSERT INTO admin(id, username, password_hash) VALUES(1, ?, ?)",
            (username.strip(), hash_password(password)),
        )


def authenticate(username: str, password: str) -> bool:
    with db() as conn:
        row = conn.execute("SELECT username, password_hash FROM admin WHERE id = 1").fetchone()
        if not row:
            return False
        if row["username"] != username.strip():
            return False
        return verify_password(password, row["password_hash"])


def get_admin_username() -> Optional[str]:
    with db() as conn:
        row = conn.execute("SELECT username FROM admin WHERE id = 1").fetchone()
        return row["username"] if row else None


def login_user(request: Request, username: str) -> None:
    request.session[SESSION_KEY] = username


def logout_user(request: Request) -> None:
    request.session.pop(SESSION_KEY, None)


def current_user(request: Request) -> Optional[str]:
    return request.session.get(SESSION_KEY)


def require_login(request: Request) -> str:
    user = current_user(request)
    if not user:
        raise HTTPException(
            status_code=status.HTTP_303_SEE_OTHER,
            headers={"Location": "/login"},
        )
    return user


async def require_login_dep(request: Request) -> str:
    user = current_user(request)
    if not user:
        # For HTML pages, redirect; for API JSON callers, 401.
        accept = request.headers.get("accept", "")
        if "application/json" in accept:
            raise HTTPException(status_code=401, detail="未登录")
        raise HTTPException(status_code=303, headers={"Location": "/login"})
    return user
