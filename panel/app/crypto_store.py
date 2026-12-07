from __future__ import annotations

from cryptography.fernet import Fernet

from .paths import SECRET_PATH, ensure_data_dir


def _load_or_create_key() -> bytes:
    ensure_data_dir()
    if SECRET_PATH.exists():
        return SECRET_PATH.read_bytes().strip()
    key = Fernet.generate_key()
    SECRET_PATH.write_bytes(key)
    try:
        SECRET_PATH.chmod(0o600)
    except OSError:
        pass
    return key


def get_fernet() -> Fernet:
    return Fernet(_load_or_create_key())


def encrypt_text(plain: str) -> str:
    if plain is None:
        plain = ""
    return get_fernet().encrypt(plain.encode("utf-8")).decode("ascii")


def decrypt_text(token: str) -> str:
    if not token:
        return ""
    return get_fernet().decrypt(token.encode("ascii")).decode("utf-8")
