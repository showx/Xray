from __future__ import annotations

import io
import socket
from pathlib import Path
from typing import Callable, Optional

import paramiko

from . import models
from .xray_config import build_server_config, config_to_json, generate_reality_keypair, generate_short_id

LogFn = Callable[[str, str], None]
INSTALL_SCRIPT_PATH = Path(__file__).resolve().parent.parent / "scripts" / "install_xray.sh"


def _connect(node: dict, timeout: int = 20) -> paramiko.SSHClient:
    client = paramiko.SSHClient()
    client.set_missing_host_key_policy(paramiko.AutoAddPolicy())
    kwargs = {
        "hostname": node["host"],
        "port": int(node["ssh_port"]),
        "username": node["ssh_user"],
        "timeout": timeout,
        "allow_agent": False,
        "look_for_keys": False,
    }
    secret = node.get("ssh_secret") or ""
    if node.get("auth_type") == "key":
        pkey = None
        for loader in (paramiko.RSAKey, paramiko.Ed25519Key, paramiko.ECDSAKey):
            try:
                pkey = loader.from_private_key(io.StringIO(secret))
                break
            except Exception:
                continue
        if pkey is None:
            raise RuntimeError("无法解析 SSH 私钥，请粘贴完整 PEM 内容")
        kwargs["pkey"] = pkey
    else:
        kwargs["password"] = secret
    client.connect(**kwargs)
    return client


def _exec(client: paramiko.SSHClient, command: str, timeout: int = 300) -> tuple[int, str, str]:
    stdin, stdout, stderr = client.exec_command(command, timeout=timeout)
    out = stdout.read().decode("utf-8", errors="replace")
    err = stderr.read().decode("utf-8", errors="replace")
    code = stdout.channel.recv_exit_status()
    return code, out, err


def _sftp_write(client: paramiko.SSHClient, remote_path: str, content: str, mode: int = 0o600) -> None:
    sftp = client.open_sftp()
    try:
        with sftp.file(remote_path, "w") as f:
            f.write(content)
        sftp.chmod(remote_path, mode)
    finally:
        sftp.close()


def tcp_ping(host: str, port: int, timeout: float = 3.0) -> bool:
    try:
        with socket.create_connection((host, int(port)), timeout=timeout):
            return True
    except OSError:
        return False


def provision_node(node_id: int, log: Optional[LogFn] = None) -> None:
    def _log(level: str, msg: str) -> None:
        models.add_node_log(node_id, level, msg)
        if log:
            log(level, msg)

    node = models.get_node(node_id, include_secret=True)
    if not node:
        raise RuntimeError("节点不存在")

    models.set_node_status(node_id, "provisioning", "")
    _log("info", f"开始部署 {node['host']}")

    client = None
    try:
        client = _connect(node)
        _log("info", "SSH 连接成功")

        script = INSTALL_SCRIPT_PATH.read_text(encoding="utf-8")
        _sftp_write(client, "/tmp/xray_panel_install.sh", script, 0o700)
        code, out, err = _exec(client, "bash /tmp/xray_panel_install.sh", timeout=600)
        if code != 0:
            raise RuntimeError(f"安装 Xray 失败: {err or out}")
        last = out.strip().splitlines()[-1] if out.strip() else "Xray 安装完成"
        _log("info", last)

        private_key = node.get("private_key") or ""
        public_key = node.get("public_key") or ""
        short_id = node.get("short_id") or ""
        if not private_key or not public_key or not short_id:
            private_key, public_key = generate_reality_keypair()
            short_id = generate_short_id()
            _log("info", "已生成 Reality 密钥与 shortId")

        users = models.enabled_users()
        cfg = build_server_config(
            users=users,
            listen_port=int(node["public_port"]),
            private_key=private_key,
            short_ids=[short_id, ""],
            dest=node["dest"],
            server_names=[node["sni"]],
        )
        _sftp_write(client, "/usr/local/etc/xray/config.json", config_to_json(cfg), 0o600)
        code, out, err = _exec(client, "systemctl restart xray && systemctl is-active xray")
        if code != 0 or "active" not in (out + err):
            _, st_out, st_err = _exec(client, "systemctl status xray --no-pager -l | tail -n 40")
            raise RuntimeError(f"重启 Xray 失败: {(err or out or st_out or st_err).strip()}")

        models.save_node_reality(node_id, private_key, public_key, short_id, status="ready")
        _log("info", "部署完成，服务已运行")
    except Exception as exc:
        models.set_node_status(node_id, "error", str(exc))
        _log("error", str(exc))
        raise
    finally:
        if client:
            client.close()


def sync_users_to_node(node_id: int, log: Optional[LogFn] = None) -> None:
    def _log(level: str, msg: str) -> None:
        models.add_node_log(node_id, level, msg)
        if log:
            log(level, msg)

    node = models.get_node(node_id, include_secret=True)
    if not node:
        raise RuntimeError("节点不存在")
    if not node.get("private_key") or not node.get("short_id"):
        raise RuntimeError("节点尚未完成 Reality 部署，请先执行自动部署")

    client = None
    try:
        client = _connect(node)
        users = models.enabled_users()
        cfg = build_server_config(
            users=users,
            listen_port=int(node["public_port"]),
            private_key=node["private_key"],
            short_ids=[node["short_id"], ""],
            dest=node["dest"],
            server_names=[node["sni"]],
        )
        _sftp_write(client, "/usr/local/etc/xray/config.json", config_to_json(cfg), 0o600)
        code, out, err = _exec(client, "systemctl restart xray && systemctl is-active xray")
        if code != 0 or "active" not in (out + err):
            raise RuntimeError(f"同步后重启失败: {err or out}")
        models.mark_node_synced(node_id)
        _log("info", f"已同步 {len(users)} 个账号到节点")
    except Exception as exc:
        models.set_node_status(node_id, "error", str(exc))
        _log("error", str(exc))
        raise
    finally:
        if client:
            client.close()


def sync_users_to_all_ready_nodes() -> list[str]:
    errors = []
    for node in models.list_nodes():
        if node.get("enabled") and node.get("public_key") and node.get("status") in ("ready", "error", "offline"):
            try:
                sync_users_to_node(int(node["id"]))
            except Exception as exc:
                errors.append(f"{node['name']}: {exc}")
    return errors


def check_node_online(node_id: int) -> dict:
    node = models.get_node(node_id, include_secret=False)
    if not node:
        return {"ok": False, "error": "节点不存在"}
    port_ok = tcp_ping(node["host"], int(node["public_port"]))
    ssh_ok = False
    service_active = None
    error = ""
    try:
        full = models.get_node(node_id, include_secret=True)
        client = _connect(full, timeout=8)
        try:
            code, out, err = _exec(client, "systemctl is-active xray", timeout=15)
            service_active = (out or err).strip()
            ssh_ok = True
            if service_active == "active" and node.get("status") in ("offline", "error"):
                models.set_node_status(node_id, "ready", "")
        finally:
            client.close()
    except Exception as exc:
        error = str(exc)
        if node.get("status") == "ready" and not port_ok:
            models.set_node_status(node_id, "offline", error)
    return {
        "ok": bool(port_ok or ssh_ok),
        "tcp_open": port_ok,
        "ssh_ok": ssh_ok,
        "service": service_active,
        "error": error,
    }
