# Xray 集群面板

Go 后端提供管理 API、账号订阅和后台部署任务，Vue 3 提供中文控制台。前端静态资源嵌入 Go 可执行文件。面板管理多台 VPS，客户端流量直接到节点。状态存放在本机 SQLite，同一数据目录运行一个面板实例。

## 启动

源码构建使用 Go 1.26（工具链版本见 `go.mod`）。仓库包含已经构建好的 Vue 页面。在 Linux 上首次启动会自动编译后端：

```bash
cd panel
bash run.sh
```

用浏览器打开 `http://127.0.0.1:8080`。首次启动在面板进程的终端或服务日志输出一次性初始化令牌。输入令牌、管理员名称和 12 至 72 字节的密码。远程首次设置可以通过 SSH 本地端口转发访问。

修改了 Vue 源码时，使用 Node.js 22.12+ 和 npm，从 `panel/` 执行 `bash build.sh`，然后重启面板。该脚本通过锁文件安装前端依赖、生成 `web/dist` 并重新编译 Go 程序。开发时也可以在 `web/` 执行 `npm ci` 和 `npm run dev`，Vite 将 API 请求转发给本地 8080 端口。

| 环境变量 | 默认值 | 用途 |
| --- | --- | --- |
| `PANEL_HOST` | `127.0.0.1` | HTTP 监听地址 |
| `PANEL_PORT` | `8080` | HTTP 监听端口 |
| `PANEL_DATA_DIR` | 工作目录下的 `data` | SQLite 数据库与加密密钥 |
| `PANEL_PUBLIC_URL` | 空 | 管理页面的 HTTPS 根地址，例如 `https://panel.example.com`。用于管理会话和请求来源检查 |
| `PANEL_SUBSCRIPTION_URL` | 沿用 `PANEL_PUBLIC_URL` | 客户端拉取订阅的 HTTPS 根地址，可包含端口。账号详情的复制按钮会使用此地址 |

## 服务器本机命令行

将面板服务升级到包含 CLI 的版本并重启。之后 SSH 登录面板所在服务器，即可通过本机命令操作，无需建立端口转发。按本文的 systemd 示例安装时，进入程序目录执行：

```bash
cd /opt/xray-panel
./xray-panel cli status          # 检查面板是否响应，可在登录前执行
./xray-panel cli login admin     # 将 admin 换成面板管理员名，按提示输入密码
./xray-panel cli nodes           # 查节点 ID
./xray-panel cli node check 3    # 示例：提交节点 3 的在线检测
./xray-panel cli jobs            # 查询任务状态和结果
```

从源码运行时，在 `panel/` 目录将 `./xray-panel` 换为 `bash run.sh`。CLI 默认连接 `127.0.0.1:8080`。若服务使用自定义端口，先在当前终端执行 `export PANEL_PORT=18080`（替换为服务实际端口）。使用 IPv6 回环时再设置 `export PANEL_HOST=::1`。遇到连接失败，可用 `systemctl status xray-panel.service` 检查服务。

| 命令（接在 `./xray-panel cli` 后） | 用途 |
| --- | --- |
| `node sync ID` / `node provision ID` | 同步节点配置或部署节点。两者都会发布该节点当前的草稿，提交后用 `jobs` 确认是否成功 |
| `users` / `user add "名称"` | 查询账号 ID 或创建账号 |
| `user disable ID` / `user enable ID` | 停用或启用账号。停用后订阅立即关闭，节点完成同步后才会拒绝旧凭据 |
| `user subscription ID` | 显示该账号的订阅地址，含个人订阅令牌 |
| `logout` | 结束当前 CLI 会话 |
| `--help` | 查看完整命令列表 |

密码在交互终端中隐藏输入，脚本也可以通过标准输入提供一行密码。登录会话有效期为 8 小时，按当前系统用户和本机面板地址分别保存。后续命令使用同一系统用户、地址和端口。

## 发布新版

从仓库根目录执行以下命令。Windows 使用 Git Bash，Linux 使用 Bash。构建机需要 Go、Node.js 22.12+ 和 npm。发布到已有的 systemd 服务时，SSH 账号需能用密钥登录，并具备 root 或免交互 sudo 权限。将示例中的 `panel-prod` 换成自己的 SSH 别名或 `用户@主机`。

```bash
# 构建前端和 Go 程序，并发布到服务器
bash panel/publish.sh --host panel-prod

# 仅构建，产物为 panel/bin/linux-amd64/xray-panel
bash panel/publish.sh --build-only --arch amd64

# 恢复上一个可执行文件并重启服务
bash panel/publish.sh --rollback --host panel-prod
```

发布时自动识别服务器的 amd64 或 arm64 架构，从运行中的 `xray-panel.service` 确认程序路径，并校验上传文件的 SHA-256。替换后会核对运行的程序和 `/healthz`，启动或健康检查失败时尝试恢复上一个版本。回退文件位于程序旁的 `xray-panel.previous`。涉及数据库迁移的发布还应按版本要求单独备份数据，以便同时恢复程序与数据库。

使用其他服务名或监听端口时，可传 `--unit` 和 `--health-url`，例如 `--unit my-panel.service --health-url http://127.0.0.1:18080/healthz`。首次安装可按下节配置 systemd。

## 线上运行

建议以专用本地账号运行面板，只给它二进制读取权限和数据目录写权限。将构建产物放在服务器的 `/opt/xray-panel/xray-panel`。以下是 systemd 单元示例；先创建 `xray-panel` 服务账号，替换域名并配置 HTTPS 反向代理，再启动服务。

```ini
[Unit]
Description=Xray cluster panel
After=network.target

[Service]
User=xray-panel
StateDirectory=xray-panel
WorkingDirectory=/var/lib/xray-panel
Environment=PANEL_DATA_DIR=/var/lib/xray-panel
Environment=PANEL_PUBLIC_URL=https://panel.example.com
ExecStart=/opt/xray-panel/xray-panel
Restart=on-failure
UMask=0077
NoNewPrivileges=true
PrivateTmp=true
ProtectSystem=strict
ProtectHome=true

[Install]
WantedBy=multi-user.target
```

在配置了证书的 Nginx HTTPS 虚拟主机中，按路径区分订阅和管理入口。将示例管理地址 `192.0.2.10` 改为自己的固定出口 IP，防火墙只对外开放反代端口。订阅令牌是凭据，反代和上游 CDN 的访问日志都应对订阅路径脱敏。

```nginx
location /sub/ {
    access_log off;
    proxy_set_header Host $host;
    proxy_pass http://127.0.0.1:8080;
}

location / {
    allow 192.0.2.10;
    deny all;
    proxy_set_header Host $host;
    proxy_pass http://127.0.0.1:8080;
}
```

设置了 `PANEL_PUBLIC_URL` 后用该 HTTPS 地址登录。Go 服务本身提供 HTTP，TLS 由反代终止。

使用 SSH 隧道管理、通过公网分发订阅时，保留默认监听地址，留空 `PANEL_PUBLIC_URL`，将 `PANEL_SUBSCRIPTION_URL` 设为对外的 HTTPS 根地址，例如 `https://192.0.2.10:8443`（替换为实际 IP，证书须包含该 IP）。在该 HTTPS 入口仅代理 `/sub/`，其余路径返回 404。重启面板后，从账号详情复制对应的 Clash Meta 或 v2rayN 订阅地址发给该用户。

## 添加节点和发放订阅

1. 在 VPS 提供商的控制台核对 SSH 主机公钥的 SHA-256 指纹，然后在「节点管理」录入 SSH 地址、指纹和凭据。部署需要远端 root。保存节点只创建草稿。
2. 选择协议和监听端口。VLESS Reality、Trojan Reality 使用 Reality 密钥。Trojan TLS、VLESS WebSocket TLS、VLESS gRPC TLS 和 Hysteria2 需要与域名匹配且客户端信任的证书。支持粘贴 PEM 或指定远端证书与私钥的绝对路径。按实际协议在云安全组和系统防火墙放行相应 TCP 或 UDP 端口。
3. 提交部署后到「任务记录」查看结果。节点使用 Linux、systemd、bash、flock、ss、tar 和基础系统工具，TLS 校验使用 OpenSSL。新机自动安装还需要 curl，安装 Xray 需要 unzip。首次下载使用固定版本和 SHA-256 摘要，支持 Linux amd64 和 arm64。已有二进制将用于候选配置预检。
4. 在「账号与订阅」新建或启用账号。「批量创建账号」支持每行粘贴一个名称，或按前缀和起始编号生成名称，每批最多 100 个。整批共用启用状态和备注，每个账号各有独立凭据。发现重名时会取消整批创建。账号变更进入已纳管节点的后台队列。各节点按顺序执行任务，不同节点可并行。订阅只发放该账号已经同步成功的线路。节点详情可查看目标版本和已应用版本。
5. 打开账号详情，选择 v2rayN 或 Clash Meta，复制个人订阅地址，或点「二维码」后用手机客户端的扫码导入功能添加订阅。手机需要能访问订阅使用的公网 HTTPS 地址。通过 SSH 隧道管理时，`127.0.0.1` 的订阅地址仅供本机使用。只想添加一条线路时，在节点详情的「分享链接」中选择账号，点「获取链接」，再扫描对应线路的二维码。
6. 轮换订阅地址会使旧地址失效。若连接凭据已经泄露，使用「轮换连接凭据」并等待各节点同步。停用账号会立即关闭订阅，离线节点恢复并完成同步后才会拒绝该账号的旧连接凭据。

批量创建后，账号列表会自动勾选这批账号。也可以搜索或按状态筛选，再勾选需要的账号，或点「全选当前结果」。点击「导出订阅到 Excel」并下载，每个账号占一行，含备注、状态、Clash Meta 和 v2rayN 订阅链接。通过 SSH 隧道管理时，可在导出窗口填入客户端可访问的公网 HTTPS 地址。

在「控制台设置 → Clash 订阅名称」填写想显示的名字，例如「我的线路」。默认名称是「Xray 订阅」，所有账号共用。保存后，支持订阅命名的客户端通过二维码或链接新导入时会读取该名称。已导入的订阅若仍显示 IP，可以在客户端直接改名，或使用原订阅地址重新导入。

修改节点后，显式提交部署或同步才会发布草稿。新增尚未安装的协议应使用部署。配置切换前会校验候选配置，切换后检查服务及其监听端口，失败时尝试恢复上一版。在线检测能验证远端服务、监听端口及 TCP 可达性，端到端握手和 UDP 公网可达性需要从客户端验收。关闭节点的订阅发布开关只影响分发；停止受管远端服务使用「退役」，完成后可删除记录。

## 账号流量

「账号列表」列出每个账号的累计用量，账号详情显示上传、下载和最近成功采集时间。上传和下载以客户端为准，累计值汇总该账号在各受管节点上已采集的字节数。「等待采集」表示尚无样本，`0 B` 表示已采集到零用量。

升级已有节点时，先确认节点草稿是要发布的配置，再执行一次「同步配置」以开启统计。新部署的节点会自动开启。面板约每分钟通过 SSH 读取节点计数，已采集的用量保存在面板数据库中。节点首次开启统计前的流量无法回补。节点进程意外重启时，上一次采集后尚未写入面板的增量可能丢失。

如果节点的专用 SSH 密钥配置了只允许指定脚本的强制命令，升级时一并核对新版 `internal/node/apply.sh`、`internal/node/traffic.sh` 的 SHA-256，并允许采集该节点的统计。分发脚本和采集脚本均以 LF 换行执行。

## 从 Python 版迁移

1. 停止旧进程并备份整个 `panel/data/`，至少要保全同一时点的 `panel.db` 和 `secret.key`。生产库首次升级建议先在副本上启动新版核对数据。备份包含敏感凭据，需要加密保存。
2. 将 `PANEL_DATA_DIR` 指向数据副本或已备份的原目录。Go 首次启动自动导入旧节点和账号，沿用管理员密码哈希、用户 UUID、Reality 密钥，使用原 Fernet 密钥读取 SSH 凭据和托管证书。旧版会话需重新登录。
3. 打开迁移节点，补齐可信 SSH 指纹。使用旧版自签 Hysteria2 的节点还需换成受信任证书。逐台提交部署并验证。自动接管仅匹配本仓库生成的受管 systemd 单元，修改过的单元需管理员核对。
4. 为用户重新分发个人订阅。旧的全局订阅地址停用。Hysteria2 切换到每账号独立认证，旧节点共享密码在该节点成功发布后失效。
5. 若需撤回面板升级，停止新版并恢复升级前的数据备份，再运行对应版本的旧程序。数据备份恢复的是控制面状态；已发布到远端的配置需要另行恢复或重新部署。旧 `app/` 和旧安装脚本保留供迁移比对，当前启动入口使用 Go。

迁移保留原数据库的旧节点表，其中的 Reality 私钥和旧 Hysteria2 共享密码沿用历史存储格式。数据库本身应限制读取，并使用加密备份。

## 验证

从 `panel/` 运行 `go test ./...` 和 `go vet ./...`。发布前在一台试点 VPS 实测客户端导入、连接、停用后的重新连接、节点离线恢复和失败配置回滚，再向其他节点推广。
