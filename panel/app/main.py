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
from .settings_store import ensure_panel_defaults, ensure_subscription_token, get_setting, set_setting
from .ssh_provision import check_node_online, provision_node, sync_users_to_all_ready_nodes, sync_users_to_node
from .subscription import build_clash_meta, build_v2rayn_subscription, build_vless_link

ensure_data_dir()
init_db()
ensure_panel_defaults()

# Session secret persisted locally; never commit data/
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
    }
    ctx.update(extra)
    return ctx


@app.get("/", response_class=HTMLResponse)
async def home(request: Request):
    if not admin_exists():
        return RedirectResponse("/setup", status_code=303)
    if not current_user(request):
        return RedirectResponse("/login", status_code=303)
    nodes = models.list_nodes()
    users = models.list_users()
    ready = sum(1 for n in nodes if n.get("status") == "ready")
    return templates.TemplateResponse(request, "dashboard.html", _base_ctx(
            request,
            nodes=nodes,
            users=users,
            stats={"nodes": len(nodes), "ready": ready, "users": len(users)},
        ))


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


# ---- users ----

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


# ---- nodes ----

@app.get("/nodes", response_class=HTMLResponse)
async def nodes_page(request: Request, user: str = Depends(require_login_dep)):
    return templates.TemplateResponse(request, "nodes.html", _base_ctx(request, nodes=models.list_nodes()))


@app.get("/nodes/{node_id}", response_class=HTMLResponse)
async def node_detail(request: Request, node_id: int, user: str = Depends(require_login_dep)):
    node = models.get_node(node_id)
    if not node:
        raise HTTPException(404, "节点不存在")
    logs = models.list_node_logs(node_id)
    links = []
    if node.get("status") == "ready" and node.get("public_key"):
        for u in models.enabled_users():
            links.append({"user": u["name"], "link": build_vless_link(u, node)})
    return templates.TemplateResponse(request, "node_detail.html", _base_ctx(request, node=node, logs=logs, links=links))


@app.post("/nodes/create")
async def nodes_create(
    request: Request,
    name: str = Form(...),
    host: str = Form(...),
    ssh_port: int = Form(22),
    ssh_user: str = Form("root"),
    auth_type: str = Form("password"),
    ssh_secret: str = Form(""),
    public_port: int = Form(443),
    sni: str = Form("www.microsoft.com"),
    dest: str = Form("www.microsoft.com:443"),
    user: str = Depends(require_login_dep),
):
    if not ssh_secret.strip():
        _flash(request, "请填写 SSH 密码或私钥", "error")
        return RedirectResponse("/nodes", status_code=303)
    nid = models.create_node(
        name=name,
        host=host,
        ssh_port=ssh_port,
        ssh_user=ssh_user,
        auth_type=auth_type,
        ssh_secret=ssh_secret,
        public_port=public_port,
        sni=sni,
        dest=dest,
    )
    _flash(request, f"节点已添加（#{nid}），可点击「自动部署」", "ok")
    return RedirectResponse("/nodes", status_code=303)


@app.post("/nodes/{node_id}/update")
async def nodes_update(
    request: Request,
    node_id: int,
    name: str = Form(...),
    host: str = Form(...),
    ssh_port: int = Form(22),
    ssh_user: str = Form("root"),
    auth_type: str = Form("password"),
    ssh_secret: str = Form(""),
    public_port: int = Form(443),
    sni: str = Form("www.microsoft.com"),
    dest: str = Form("www.microsoft.com:443"),
    enabled: Optional[str] = Form(None),
    user: str = Depends(require_login_dep),
):
    try:
        models.update_node(
            node_id,
            name=name,
            host=host,
            ssh_port=ssh_port,
            ssh_user=ssh_user,
            auth_type=auth_type,
            ssh_secret=ssh_secret.strip() or None,
            public_port=public_port,
            sni=sni,
            dest=dest,
            enabled=bool(enabled),
        )
        _flash(request, "节点已更新", "ok")
    except Exception as exc:
        _flash(request, f"更新失败: {exc}", "error")
    return RedirectResponse(f"/nodes/{node_id}", status_code=303)


@app.post("/nodes/{node_id}/delete")
async def nodes_delete(request: Request, node_id: int, user: str = Depends(require_login_dep)):
    models.delete_node(node_id)
    _flash(request, "节点已删除（不会自动卸载远端 Xray）", "ok")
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
            f"检测完成：TCP={'开' if result.get('tcp_open') else '关'}，SSH={'通' if result.get('ssh_ok') else '不通'}，服务={result.get('service') or '未知'}",
            "ok",
        )
    else:
        _flash(request, f"检测失败：{result.get('error') or '不可达'}", "error")
    return RedirectResponse(f"/nodes/{node_id}", status_code=303)


# ---- settings / subscription admin ----

@app.get("/settings", response_class=HTMLResponse)
async def settings_page(request: Request, user: str = Depends(require_login_dep)):
    return templates.TemplateResponse(request, "settings.html", _base_ctx(
            request,
            admin_name=get_admin_username(),
            listen_host=get_setting("listen_host", "0.0.0.0"),
            listen_port=get_setting("listen_port", "8080")),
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


# ---- public subscription (token auth) ----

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
    # default: v2rayN base64
    body = build_v2rayn_subscription(users, nodes)
    return PlainTextResponse(body)


@app.get("/healthz")
async def healthz():
    return {"ok": True}
