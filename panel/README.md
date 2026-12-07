# Xray 集群面板（控制面）

用 Web 界面集中管理多台海外 VPS 上的 Xray / Hysteria2 节点：SSH 自动安装、多协议选择、账号 UUID 同步、统一订阅。

本目录是 [showx/Xray](https://github.com/showx/Xray) 仓库的**整合版控制面**。仓库根目录里的 Windows WinForms 程序仍然负责**家里局域网**分享；本面板负责**海外公网节点集群**。

## 架构

- **控制面**：本面板。节点清单、SSH 凭据（本机加密）、协议开关、账号 UUID、订阅令牌。
- **数据面**：各海外 VPS。客户端流量**直连各 VPS**，不经过控制面，也不经过家里的 Windows。
- 推荐把面板跑在一台小规格海外 VPS 上（家里电脑通常在 NAT 后）。

## 支持的协议

一台节点可同时启用多种协议（各自独立端口 / inbound）。订阅里会为**每种启用的协议**生成一条可选线路。

| 协议 | 何时选用 | 额外字段 |
|---|---|---|
| **VLESS + Reality + Vision**（默认） | 新开公网 VPS 的主线路；抗探测较好 | 无需域名；自动生成 Reality 密钥；端口默认 443 |
| **Trojan + Reality** | 想用 Trojan 客户端生态，又不想管域名 | 无需域名；密码复用各账号 UUID；端口默认 8443 |
| **Trojan + TLS** | 已有正经域名和证书 | **必须** TLS 域名 + 证书（粘贴 PEM，或填写 VPS 上已有路径） |
| **Hysteria2** | 手机/高丢包网络作补充 | 自动生成密码；无证书时在 VPS 自签。**UDP**，部分网络会限速或封锁 |
| **VLESS + WebSocket + TLS** | 需要挂 CDN / 域名入口 | **必须** TLS 域名 + 证书；可改 `ws path` |
| **VLESS + gRPC + TLS** | 需要挂 CDN | **必须** TLS 域名 + 证书；可改 `serviceName` |

公网节点**禁止**裸奔 TCP（无 TLS / 无 Reality）。

### TLS 证书怎么填

1. **粘贴 PEM**：在面板粘贴完整证书与私钥；部署时上传到 VPS 的 `/usr/local/etc/xray/cert.pem` 与 `key.pem`。
2. **VPS 已有文件**：例如用 acme.sh / certbot 申请后，把路径填成 `/etc/ssl/xxx/fullchain.pem` 与 `privkey.pem`，模式选「使用 VPS 上已有文件」。

未补齐域名/证书时，仍可保存节点，但**自动部署会拒绝**需要证书的协议。

### 已有 Reality 节点

升级面板后，旧节点默认仍视为只启用 `VLESS + Reality + Vision`，原有密钥与端口继续有效。重新「自动部署」或「同步账号」即可写入多协议配置。

## 功能

- 管理员登录；节点增删改；协议多选与分端口
- SSH 自动部署 Xray（及可选 Hysteria2）
- 中心账号 UUID 同步到节点（Trojan 密码复用 UUID）
- 统一订阅：`/sub/<token>?format=v2rayn|clash`（每协议一条线路；策略组不含 DIRECT/REJECT/PROXY）
- 在线检测（TCP + systemd）

## 快速启动

```bash
cd panel
chmod +x run.sh
./run.sh
```

浏览器打开 `http://服务器IP:8080`，创建管理员 → 添加节点并勾选协议 → 自动部署 → 创建账号 → 导入订阅。

## SSH 说明

- 支持密码或私钥 PEM；凭据加密存放在 `panel/data/`，不要提交 Git
- 目标 VPS 需 root，并能访问 GitHub Releases

## 安全说明

- 管理界面必须登录；订阅使用长随机令牌
- 不提供未认证 SOCKS / Stats API
- 不解密用户访问的 HTTPS 内容
- 建议面板前加 HTTPS 反代，并限制来源 IP

## 与 Windows 局域网管理器

| | Windows 管理器 | 本面板 |
|---|---|---|
| 场景 | 家庭局域网 | 海外多 VPS |
| 协议 | VLESS TCP（可无 TLS） | Reality / TLS / Hysteria2 等 |
| 流量 | 设备 → 家里电脑 | 设备 → 各 VPS |

## 许可证

MIT。Xray-core、Hysteria2 请遵循各自官方许可证。
