from __future__ import annotations

from pathlib import Path

PANEL_ROOT = Path(__file__).resolve().parent.parent
DATA_DIR = PANEL_ROOT / "data"
DB_PATH = DATA_DIR / "panel.db"
SECRET_PATH = DATA_DIR / "secret.key"
TEMPLATES_DIR = PANEL_ROOT / "app" / "templates"
STATIC_DIR = PANEL_ROOT / "app" / "static"


def ensure_data_dir() -> None:
    DATA_DIR.mkdir(parents=True, exist_ok=True)
    # 限制目录权限，降低本机其它用户读到密钥的风险
    try:
        DATA_DIR.chmod(0o700)
    except OSError:
        pass
