from __future__ import annotations

import io
import socket
from pathlib import Path
from typing import Callable, Optional

import paramiko

from . import models
from .protocols import (
    PROTO_HYSTERIA2,
    node_needs_reality,
    parse_protocols,
    validate_node_protocols,
)
from .xray_config import (
    build_hysteria2_config,
    build_server_config,
    config_to_json,
    generate_reality_keypair,
    generate_short_id,
    resolve_cert_paths,
)

LogFn = Callable[[str, str], None]
INSTALL_XRAY = Path(__file__).resolve().parent.parent / "scripts" / "install_xray.sh"
INSTALL_HY2 = Path(__file__).resolve().parent.parent / "scripts" / "install_hysteria2.sh"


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


def _ensure_reality_keys(node: dict, node_id: int, _log) -> dict:
    private_key = node.get("private_key") or ""
    public_key = node.get("public_key") or ""
    short_id = node.get("short_id") or ""
    if not private_key or not public_key or not short_id:
        private_key, public_key = generate_reality_keypair()
        short_id = generate_short_id()
        models.save_node_reality(node_id, private_key, public_key, short_id, status="provisioning")
        _log("info", "已生成 Reality 密钥与 shortId")
        node = models.get_node(node_id, include_secret=True)
    return node


def _push_tls_certs(client, node: dict, _log) -> tuple[str, str]:
    cert_file, key_file = resolve_cert_paths(node)
    mode = (node.get("tls_cert_mode") or "paste").strip()
    if mode == "paste":
        cert = (node.get("tls_cert_pem") or "").strip()
        key = (node.get("tls_key_pem") or "").strip()
        if not cert or not key:
            raise RuntimeError("证书模式为粘贴，但证书或私钥为空")
        _exec(client, "mkdir -p /usr/local/etc/xray /etc/hysteria")
        _sftp_write(client, cert_file, cert, 0o644)
        _sftp_write(client, key_file, key, 0o600)
        _log("info", f"已上传 TLS 证书到 {cert_file}")
    else:
        # path mode: verify remote files exist
        code, out, err = _exec(client, f"test -f {cert_file} && test -f {key_file} && echo OK")
        if "OK" not in out:
            raise RuntimeError(f"VPS 上找不到证书文件：{cert_file} / {key_file}")
        _log("info", f"使用 VPS 已有证书：{cert_file}")
    return cert_file, key_file


def _maybe_selfsign_for_hysteria(client, node: dict, _log) -> tuple[str, str]:
    """Hysteria2 无域名证书时，在 VPS 上生成自签证书。"""
    sni = (node.get("tls_domain") or node.get("sni") or "www.microsoft.com").strip()
    cert_file = "/etc/hysteria/server.crt"
    key_file = "/etc/hysteria/server.key"
    cmd = (
        "mkdir -p /etc/hysteria && "
        f"openssl req -x509 -nodes -newkey rsa:2048 -days 3650 "
        f"-keyout {key_file} -out {cert_file} -subj '/CN={sni}' >/dev/null 2>&1 && echo OK"
    )
    code, out, err = _exec(client, cmd)
    if "OK" not in out:
        raise RuntimeError(f"生成 Hysteria2 自签证书失败: {err or out}")
    _log("info", f"已为 Hysteria2 生成自签证书（SNI={sni}）")
    return cert_file, key_file


def _apply_configs(client, node: dict, users, _log) -> None:
    enabled = parse_protocols(node.get("protocols_json"))
    needs_tls = any(
        p in enabled for p in ("trojan_tls", "vless_ws_tls", "vless_grpc_tls")
    )
    cert_file = key_file = ""
    if needs_tls:
        cert_file, key_file = _push_tls_certs(client, node, _log)

    xray_cfg = build_server_config(node, users)
    if xray_cfg is not None:
        _sftp_write(client, "/usr/local/etc/xray/config.json", config_to_json(xray_cfg), 0o600)
        code, out, err = _exec(client, "systemctl restart xray && systemctl is-active xray")
        if code != 0 or "active" not in (out + err):
            _, st_out, st_err = _exec(client, "systemctl status xray --no-pager -l | tail -n 40")
            raise RuntimeError(f"重启 Xray 失败: {(err or out or st_out or st_err).strip()}")
        _log("info", "Xray 配置已更新并运行")
    else:
        _log("info", "未启用 Xray 协议，跳过 Xray 配置")

    if PROTO_HYSTERIA2 in enabled:
        if needs_tls and cert_file:
            hy_cert, hy_key = cert_file, key_file
        else:
            # 优先复用已粘贴证书；否则自签
            if (node.get("tls_cert_mode") == "paste" and node.get("tls_cert_pem") and node.get("tls_key_pem")) or (
                node.get("tls_cert_mode") == "path" and node.get("tls_cert_path")
            ):
                hy_cert, hy_key = _push_tls_certs(client, node, _log)
            else:
                hy_cert, hy_key = _maybe_selfsign_for_hysteria(client, node, _log)
        hy_yaml = build_hysteria2_config(node, hy_cert, hy_key)
        _sftp_write(client, "/etc/hysteria/config.yaml", hy_yaml, 0o600)
        code, out, err = _exec(client, "systemctl restart hysteria-server && systemctl is-active hysteria-server")
        if code != 0 or "active" not in (out + err):
            _, st_out, st_err = _exec(client, "systemctl status hysteria-server --no-pager -l | tail -n 40")
            raise RuntimeError(f"重启 Hysteria2 失败: {(err or out or st_out or st_err).strip()}")
        _log("info", "Hysteria2 已更新并运行")


def provision_node(node_id: int, log: Optional[LogFn] = None) -> None:
    def _log(level: str, msg: str) -> None:
        models.add_node_log(node_id, level, msg)
        if log:
            log(level, msg)

    node = models.get_node(node_id, include_secret=True)
    if not node:
        raise RuntimeError("节点不存在")

    errs = validate_node_protocols(node, include_secret=True)
    if errs:
        raise RuntimeError("；".join(errs))

    models.set_node_status(node_id, "provisioning", "")
    _log("info", f"开始部署 {node['host']} 协议={','.join(parse_protocols(node.get('protocols_json')))}")

    client = None
    try:
        client = _connect(node)
        _log("info", "SSH 连接成功")

        enabled = parse_protocols(node.get("protocols_json"))
        needs_xray = any(p != PROTO_HYSTERIA2 for p in enabled)
        if needs_xray:
            script = INSTALL_XRAY.read_text(encoding="utf-8")
            _sftp_write(client, "/tmp/xray_panel_install.sh", script, 0o700)
            code, out, err = _exec(client, "bash /tmp/xray_panel_install.sh", timeout=600)
            if code != 0:
                raise RuntimeError(f"安装 Xray 失败: {err or out}")
            last = out.strip().splitlines()[-1] if out.strip() else "Xray 安装完成"
            _log("info", last)

        if PROTO_HYSTERIA2 in enabled:
            script = INSTALL_HY2.read_text(encoding="utf-8")
            _sftp_write(client, "/tmp/hy2_panel_install.sh", script, 0o700)
            code, out, err = _exec(client, "bash /tmp/hy2_panel_install.sh", timeout=600)
            if code != 0:
                raise RuntimeError(f"安装 Hysteria2 失败: {err or out}")
            last = out.strip().splitlines()[-1] if out.strip() else "Hysteria2 安装完成"
            _log("info", last)

        if node_needs_reality(node):
            node = _ensure_reality_keys(node, node_id, _log)

        users = models.enabled_users()
        _apply_configs(client, node, users, _log)

        # 最终标记 ready；若用了 Reality，密钥已写入
        if node_needs_reality(node):
            models.save_node_reality(
                node_id,
                node["private_key"],
                node["public_key"],
                node["short_id"],
                status="ready",
            )
        else:
            models.mark_node_ready(node_id)
        _log("info", "部署完成")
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
    if node.get("status") not in ("ready", "error", "offline", "provisioning"):
        raise RuntimeError("节点尚未部署，请先执行自动部署")
    errs = validate_node_protocols(node, include_secret=True)
    if errs:
        raise RuntimeError("；".join(errs))
    if node_needs_reality(node) and (not node.get("private_key") or not node.get("short_id")):
        raise RuntimeError("节点 Reality 密钥缺失，请先重新部署")

    client = None
    try:
        client = _connect(node, timeout=8)
        users = models.enabled_users()
        _apply_configs(client, node, users, _log)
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
    """仅同步 status=ready 的节点；单节点 SSH 失败不拖死整次请求。"""
    errors = []
    for node in models.list_nodes():
        if not (node.get("enabled") and node.get("status") == "ready"):
            continue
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
    hy_active = None
    error = ""
    try:
        full = models.get_node(node_id, include_secret=True)
        client = _connect(full, timeout=8)
        try:
            code, out, err = _exec(client, "systemctl is-active xray; systemctl is-active hysteria-server", timeout=15)
            lines = [ln.strip() for ln in (out or err).splitlines() if ln.strip()]
            if lines:
                service_active = lines[0]
            if len(lines) > 1:
                hy_active = lines[1]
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
        "hysteria": hy_active,
        "error": error,
    }
