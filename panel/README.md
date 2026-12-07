# Xray 集群面板（控制面）

用 Web 界面集中管理多台海外 VPS 上的 Xray 节点：SSH 自动安装、账号 UUID 同步、统一订阅。

本目录是 [showx/Xray](https://github.com/showx/Xray) 仓库的**整合版控制面**。仓库根目录里的 Windows WinForms 程序仍然负责**家里局域网**分享；本面板负责**海外公网节点集群**。两者并存，互不替代。

## 架构

- **控制面**：本面板。保存节点清单、SSH 凭据（本机加密）、账号 UUID、订阅令牌。可以从外网或家里电脑的浏览器访问（若面板跑在公网 VPS，或你做了安全的反向代理/隧道）。
- **数据面**：每台海外 VPS 上的 Xray。默认协议是 **VLESS + Reality + Vision**。客户端流量**直连各 VPS**，不经过控制面机器，也不经过家里的 Windows。
- **不要**把家里电脑当成外网用户的流量中转。家里 NAT 后也不适合长期做公网管理入口；更推荐把面板装在一台小规格海外 VPS 上。

```
[v2rayN / Clash Meta] ----直连----> [VPS A Xray]
                 \----直连----> [VPS B Xray]
                      ^
                      | 仅管理/订阅
                 [本面板控制面]
```

## 功能（MVP）

- 管理员登录（首次启动创建账号）
- 节点增删改：名称、公网地址、SSH 用户/端口、密码或私钥
- 一键 SSH 部署：安装 Xray-core、生成 Reality 密钥、写入 systemd 服务
- 中心账号（UUID）管理，并同步到已部署节点
- 统一订阅：`/sub/<token>?format=v2rayn|clash`（Clash 策略组仅含可选线路，不含 DIRECT/REJECT/PROXY）
- 基础在线检测（TCP 端口 + SSH 上 `systemctl is-active xray`）

## 环境要求

- Linux（推荐 Ubuntu 22.04+ / Debian 12+）或 macOS，有 Python 3.10+
- 目标 VPS：Linux，开放 SSH；部署脚本需要 **root**（或等价权限）以安装 systemd 服务
- 目标 VPS 需能访问 GitHub Releases（下载 Xray-core）
- 面板主机出网需能 SSH 到各节点

## 快速启动

```bash
cd panel
chmod +x run.sh
./run.sh
```

浏览器打开 `http://服务器IP:8080`，按提示创建管理员。

也可用：

```bash
cd panel
python3 -m venv .venv
.venv/bin/pip install -r requirements.txt
.venv/bin/uvicorn app.main:app --host 0.0.0.0 --port 8080
```

环境变量：

- `PANEL_HOST`（默认 `0.0.0.0`）
- `PANEL_PORT`（默认 `8080`）

## 添加一台节点

1. 在「节点」里填写名称、公网 IP、SSH 信息
2. 点击「自动部署」
3. 成功后状态变为 `ready`
4. 在「账号」里创建 UUID；保存时会尝试同步到所有 ready 节点
5. 把概览页的订阅地址导入 v2rayN / Clash Meta

### SSH 说明

- 支持密码或私钥 PEM
- 凭据加密存放在 `panel/data/`，**不要提交到 Git**
- 私钥请粘贴完整内容（含 `BEGIN` / `END` 行）

## 安全说明

- 管理界面必须登录；订阅接口使用长随机令牌
- 不提供未认证 SOCKS，也不对外开放 Xray Stats API
- 访问记录类能力若后续扩展，也只应记录目标域名/IP，不记录网页正文，不解密 HTTPS
- 公网节点禁止裸奔 TCP（无 TLS / 无 Reality）
- 建议：面板前加 Caddy/Nginx HTTPS；限制来源 IP；定期轮换订阅令牌
- `panel/data/`、`.venv/` 已在 `.gitignore` 中排除

## 与 Windows 局域网管理器的关系

| | Windows 管理器（仓库根目录） | 本面板（`panel/`） |
|---|---|---|
| 场景 | 家庭局域网 | 海外多 VPS |
| 协议 | VLESS TCP（可无 TLS） | VLESS + Reality + Vision |
| 流量 | 设备 → 家里电脑 | 设备 → 各 VPS |
| 管理 | WinForms | Web |

## 许可证

与仓库根目录相同，MIT。Xray-core 请遵循其官方许可证。
