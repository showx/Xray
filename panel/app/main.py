from __future__ import annotations

import secrets
from pathlib import Path
from typing import Optional

from fastapi import Depends, FastAPI, Form, HTTPException, Request
from fastapi.responses import HTMLResponse, PlainTextResponse, RedirectResponse, Response
from fastapi.staticfiles import StaticFiles
from fastapi.templating import Jinja2Templates
from starlette.middleware.sessions import SessionMiddleware

from . import models
from .auth import (
    admin_exists,
    authenticate,
    create_admin,
    current_user,
    get_admin_username,
    login_user,
    logout_user,
    require_login_dep,
)
from .db import init_db
from .paths import STATIC_DIR, TEMPLATES_DIR, ensure_data_dir
from .protocols import ALL_PROTOCOLS, validate_node_protocols
from .settings_store import ensure_panel_defaults, ensure_subscription_token, get_setting, set_setting
from .ssh_provision import check_node_online, provision_node, sync_users_to_all_ready_nodes, sync_users_to_node
from .subscription import build_clash_meta, build_v2rayn_subscription, list_node_share_links

ensure_data_dir()
init_db()
ensure_panel_defaults()

_secret_file = Path(__file__).resolve().parent.parent / "data" / "session.secret"
if _secret_file.exists():
    SESSION_SECRET = _secret_file.read_text(encoding="utf-8").strip()
else:
    SESSION_SECRET = secrets.token_urlsafe(48)
    _secret_file.write_text(SESSION_SECRET, encoding="utf-8")
    try:
        _secret_file.chmod(0o600)
    except OSError:
        pass

app = FastAPI(title="Xray 集群面板", docs_url=None, redoc_url=None, openapi_url=None)
app.add_middleware(SessionMiddleware, secret_key=SESSION_SECRET, same_site="lax", https_only=False)
app.mount("/static", StaticFiles(directory=str(STATIC_DIR)), name="static")
templates = Jinja2Templates(directory=str(TEMPLATES_DIR))


def _flash(request: Request, message: str, level: str = "info") -> None:
    request.session["flash"] = {"message": message, "level": level}


def _pop_flash(request: Request):
    return request.session.pop("flash", None)


def _base_ctx(request: Request, **extra):
    token = ensure_subscription_token()
    ctx = {
        "request": request,
        "user": current_user(request),
        "flash": _pop_flash(request),
        "panel_title": get_setting("panel_title", "Xray 集群面板"),
        "sub_token": token,
        "public_base": str(request.base_url).rstrip("/"),
        "all_protocols": ALL_PROTOCOLS,
    }
    ctx.update(extra)
    return ctx


def _form_protocols(form) -> list[str]:
    return [v for v in form.getlist("protocols") if v]


@app.get("/", response_class=HTMLResponse)
async def home(request: Request):
    if not admin_exists():
        return RedirectResponse("/setup", status_code=303)
    if not current_user(request):
        return RedirectResponse("/login", status_code=303)
    nodes = models.list_nodes()
    users = models.list_users()
    ready = sum(1 for n in nodes if n.get("status") == "ready")
    return templates.TemplateResponse(
        request,
        "dashboard.html",
        _base_ctx(
            request,
            nodes=nodes,
            users=users,
            stats={"nodes": len(nodes), "ready": ready, "users": len(users)},
        ),
    )


@app.get("/setup", response_class=HTMLResponse)
async def setup_page(request: Request):
    if admin_exists():
        return RedirectResponse("/login", status_code=303)
    return templates.TemplateResponse(request, "setup.html", _base_ctx(request))


@app.post("/setup")
async def setup_submit(
    request: Request,
    username: str = Form(...),
    password: str = Form(...),
    password2: str = Form(...),
):
    if admin_exists():
        return RedirectResponse("/login", status_code=303)
    if len(username.strip()) < 2:
        _flash(request, "用户名太短", "error")
        return RedirectResponse("/setup", status_code=303)
    if len(password) < 8:
        _flash(request, "密码至少 8 位", "error")
        return RedirectResponse("/setup", status_code=303)
    if password != password2:
        _flash(request, "两次密码不一致", "error")
        return RedirectResponse("/setup", status_code=303)
    create_admin(username, password)
    login_user(request, username.strip())
    _flash(request, "管理员已创建", "ok")
    return RedirectResponse("/", status_code=303)


@app.get("/login", response_class=HTMLResponse)
async def login_page(request: Request):
    if not admin_exists():
        return RedirectResponse("/setup", status_code=303)
    if current_user(request):
        return RedirectResponse("/", status_code=303)
    return templates.TemplateResponse(request, "login.html", _base_ctx(request))


@app.post("/login")
async def login_submit(request: Request, username: str = Form(...), password: str = Form(...)):
    if authenticate(username, password):
        login_user(request, username.strip())
        return RedirectResponse("/", status_code=303)
    _flash(request, "用户名或密码错误", "error")
    return RedirectResponse("/login", status_code=303)


@app.post("/logout")
async def logout(request: Request):
    logout_user(request)
    return RedirectResponse("/login", status_code=303)


@app.get("/users", response_class=HTMLResponse)
async def users_page(request: Request, user: str = Depends(require_login_dep)):
    return templates.TemplateResponse(request, "users.html", _base_ctx(request, users=models.list_users()))


@app.post("/users/create")
async def users_create(
    request: Request,
    name: str = Form(...),
    remark: str = Form(""),
    uuid_value: str = Form(""),
    user: str = Depends(require_login_dep),
):
    try:
        models.create_user(name=name, remark=remark, user_uuid=uuid_value.strip() or None)
        errors = sync_users_to_all_ready_nodes()
        msg = "账号已创建并尝试同步到已部署节点"
        if errors:
            msg += "；部分节点失败: " + "; ".join(errors)
        _flash(request, msg, "ok" if not errors else "error")
    except Exception as exc:
        _flash(request, f"创建失败: {exc}", "error")
    return RedirectResponse("/users", status_code=303)


@app.post("/users/{user_id}/update")
async def users_update(
    request: Request,
    user_id: int,
    name: str = Form(...),
    remark: str = Form(""),
    enabled: Optional[str] = Form(None),
    user: str = Depends(require_login_dep),
):
    models.update_user(user_id, name=name, remark=remark, enabled=bool(enabled))
    errors = sync_users_to_all_ready_nodes()
    _flash(request, "账号已更新" + ("；同步有错误: " + "; ".join(errors) if errors else ""), "ok" if not errors else "error")
    return RedirectResponse("/users", status_code=303)


@app.post("/users/{user_id}/delete")
async def users_delete(request: Request, user_id: int, user: str = Depends(require_login_dep)):
    models.delete_user(user_id)
    errors = sync_users_to_all_ready_nodes()
    _flash(request, "账号已删除" + ("；同步有错误: " + "; ".join(errors) if errors else ""), "ok" if not errors else "error")
    return RedirectResponse("/users", status_code=303)


@app.get("/nodes", response_class=HTMLResponse)
async def nodes_page(request: Request, user: str = Depends(require_login_dep)):
    return templates.TemplateResponse(
        request, "nodes.html", _base_ctx(request, nodes=models.list_nodes())
    )


@app.get("/nodes/{node_id}", response_class=HTMLResponse)
async def node_detail(request: Request, node_id: int, user: str = Depends(require_login_dep)):
    node = models.get_node(node_id)
    if not node:
        raise HTTPException(404, "节点不存在")
    logs = models.list_node_logs(node_id)
    links = list_node_share_links(node, models.enabled_users()) if node.get("status") == "ready" else []
    return templates.TemplateResponse(
        request,
        "node_detail.html",
        _base_ctx(request, node=node, logs=logs, links=links),
    )


@app.post("/nodes/create")
async def nodes_create(request: Request, user: str = Depends(require_login_dep)):
    form = await request.form()
    if not str(form.get("ssh_secret") or "").strip():
        _flash(request, "请填写 SSH 密码或私钥", "error")
        return RedirectResponse("/nodes", status_code=303)
    protocols = _form_protocols(form)
    if not protocols:
        _flash(request, "请至少选择一种协议", "error")
        return RedirectResponse("/nodes", status_code=303)
    try:
        nid = models.create_node(
            name=str(form.get("name") or ""),
            host=str(form.get("host") or ""),
            ssh_port=int(form.get("ssh_port") or 22),
            ssh_user=str(form.get("ssh_user") or "root"),
            auth_type=str(form.get("auth_type") or "password"),
            ssh_secret=str(form.get("ssh_secret") or ""),
            public_port=int(form.get("public_port") or 443),
            sni=str(form.get("sni") or "www.microsoft.com"),
            dest=str(form.get("dest") or "www.microsoft.com:443"),
            protocols=protocols,
            port_trojan_reality=int(form.get("port_trojan_reality") or 8443),
            port_trojan_tls=int(form.get("port_trojan_tls") or 9443),
            port_hysteria2=int(form.get("port_hysteria2") or 5678),
            port_vless_ws_tls=int(form.get("port_vless_ws_tls") or 2083),
            port_vless_grpc_tls=int(form.get("port_vless_grpc_tls") or 2053),
            tls_domain=str(form.get("tls_domain") or ""),
            tls_cert_mode=str(form.get("tls_cert_mode") or "paste"),
            tls_cert_pem=str(form.get("tls_cert_pem") or ""),
            tls_key_pem=str(form.get("tls_key_pem") or ""),
            tls_cert_path=str(form.get("tls_cert_path") or "/usr/local/etc/xray/cert.pem"),
            tls_key_path=str(form.get("tls_key_path") or "/usr/local/etc/xray/key.pem"),
            ws_path=str(form.get("ws_path") or "/ws"),
            grpc_service_name=str(form.get("grpc_service_name") or "grpc"),
            hysteria2_password=str(form.get("hysteria2_password") or ""),
        )
        node = models.get_node(nid, include_secret=True)
        errs = validate_node_protocols(node, include_secret=True)
        msg = f"节点已添加（#{nid}），可点击「自动部署」"
        if errs:
            msg += "。注意：" + "；".join(errs) + "（部署前需补齐）"
            _flash(request, msg, "error")
        else:
            _flash(request, msg, "ok")
    except Exception as exc:
        _flash(request, f"添加失败: {exc}", "error")
    return RedirectResponse("/nodes", status_code=303)


@app.post("/nodes/{node_id}/update")
async def nodes_update(request: Request, node_id: int, user: str = Depends(require_login_dep)):
    form = await request.form()
    protocols = _form_protocols(form)
    if not protocols:
        _flash(request, "请至少选择一种协议", "error")
        return RedirectResponse(f"/nodes/{node_id}", status_code=303)
    try:
        models.update_node(
            node_id,
            name=str(form.get("name") or ""),
            host=str(form.get("host") or ""),
            ssh_port=int(form.get("ssh_port") or 22),
            ssh_user=str(form.get("ssh_user") or "root"),
            auth_type=str(form.get("auth_type") or "password"),
            ssh_secret=str(form.get("ssh_secret") or "").strip() or None,
            public_port=int(form.get("public_port") or 443),
            sni=str(form.get("sni") or "www.microsoft.com"),
            dest=str(form.get("dest") or "www.microsoft.com:443"),
            enabled=bool(form.get("enabled")),
            protocols=protocols,
            port_trojan_reality=int(form.get("port_trojan_reality") or 8443),
            port_trojan_tls=int(form.get("port_trojan_tls") or 9443),
            port_hysteria2=int(form.get("port_hysteria2") or 5678),
            port_vless_ws_tls=int(form.get("port_vless_ws_tls") or 2083),
            port_vless_grpc_tls=int(form.get("port_vless_grpc_tls") or 2053),
            tls_domain=str(form.get("tls_domain") or ""),
            tls_cert_mode=str(form.get("tls_cert_mode") or "paste"),
            tls_cert_pem=str(form.get("tls_cert_pem") or "") or None,
            tls_key_pem=str(form.get("tls_key_pem") or "") or None,
            tls_cert_path=str(form.get("tls_cert_path") or "/usr/local/etc/xray/cert.pem"),
            tls_key_path=str(form.get("tls_key_path") or "/usr/local/etc/xray/key.pem"),
            ws_path=str(form.get("ws_path") or "/ws"),
            grpc_service_name=str(form.get("grpc_service_name") or "grpc"),
            hysteria2_password=str(form.get("hysteria2_password") or "") or None,
        )
        node = models.get_node(node_id, include_secret=True)
        errs = validate_node_protocols(node, include_secret=True)
        if errs:
            _flash(request, "节点已更新，但部署前还需：" + "；".join(errs), "error")
        else:
            _flash(request, "节点已更新", "ok")
    except Exception as exc:
        _flash(request, f"更新失败: {exc}", "error")
    return RedirectResponse(f"/nodes/{node_id}", status_code=303)


@app.post("/nodes/{node_id}/delete")
async def nodes_delete(request: Request, node_id: int, user: str = Depends(require_login_dep)):
    models.delete_node(node_id)
    _flash(request, "节点已删除（不会自动卸载远端服务）", "ok")
    return RedirectResponse("/nodes", status_code=303)


@app.post("/nodes/{node_id}/provision")
async def nodes_provision(request: Request, node_id: int, user: str = Depends(require_login_dep)):
    try:
        provision_node(node_id)
        _flash(request, "自动部署成功", "ok")
    except Exception as exc:
        _flash(request, f"部署失败: {exc}", "error")
    return RedirectResponse(f"/nodes/{node_id}", status_code=303)


@app.post("/nodes/{node_id}/sync")
async def nodes_sync(request: Request, node_id: int, user: str = Depends(require_login_dep)):
    try:
        sync_users_to_node(node_id)
        _flash(request, "账号已同步到该节点", "ok")
    except Exception as exc:
        _flash(request, f"同步失败: {exc}", "error")
    return RedirectResponse(f"/nodes/{node_id}", status_code=303)


@app.post("/nodes/{node_id}/check")
async def nodes_check(request: Request, node_id: int, user: str = Depends(require_login_dep)):
    result = check_node_online(node_id)
    if result.get("ok"):
        _flash(
            request,
            f"检测完成：TCP={'开' if result.get('tcp_open') else '关'}，SSH={'通' if result.get('ssh_ok') else '不通'}，"
            f"Xray={result.get('service') or '未知'}，Hysteria2={result.get('hysteria') or '未知'}",
            "ok",
        )
    else:
        _flash(request, f"检测失败：{result.get('error') or '不可达'}", "error")
    return RedirectResponse(f"/nodes/{node_id}", status_code=303)


@app.get("/settings", response_class=HTMLResponse)
async def settings_page(request: Request, user: str = Depends(require_login_dep)):
    return templates.TemplateResponse(
        request,
        "settings.html",
        _base_ctx(
            request,
            admin_name=get_admin_username(),
            listen_host=get_setting("listen_host", "0.0.0.0"),
            listen_port=get_setting("listen_port", "8080"),
        ),
    )


@app.post("/settings/rotate-sub-token")
async def rotate_sub_token(request: Request, user: str = Depends(require_login_dep)):
    token = secrets.token_urlsafe(24)
    set_setting("subscription_token", token)
    _flash(request, "订阅令牌已轮换，请更新客户端订阅地址", "ok")
    return RedirectResponse("/settings", status_code=303)


@app.post("/settings/title")
async def settings_title(request: Request, panel_title: str = Form(...), user: str = Depends(require_login_dep)):
    set_setting("panel_title", panel_title.strip() or "Xray 集群面板")
    _flash(request, "标题已保存", "ok")
    return RedirectResponse("/settings", status_code=303)


@app.get("/sub/{token}")
async def subscription(token: str, format: str = "v2rayn", user: Optional[str] = None):
    expected = ensure_subscription_token()
    if not secrets.compare_digest(token, expected):
        raise HTTPException(status_code=404, detail="Not Found")
    users = models.enabled_users()
    if user:
        users = [u for u in users if u["uuid"] == user or u["name"] == user]
        if not users:
            raise HTTPException(status_code=404, detail="账号不存在或已停用")
    nodes = models.ready_nodes()
    fmt = (format or "v2rayn").lower()
    if fmt in ("clash", "meta", "clashmeta"):
        body = build_clash_meta(users, nodes)
        return Response(
            content=body,
            media_type="text/yaml; charset=utf-8",
            headers={"Content-Disposition": 'attachment; filename="clash.yaml"'},
        )
    body = build_v2rayn_subscription(users, nodes)
    return PlainTextResponse(body)


@app.get("/healthz")
async def healthz():
    return {"ok": True}
