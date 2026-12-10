# V2Ray 管理

Windows 桌面程序，用来在本机运行 [Xray-core](https://github.com/XTLS/Xray-core)，向局域网里的其它设备分享账号和线路。

本仓库**不是** Xray-core 官方项目。这里只提供管理界面和相关源码，运行时需要自行下载官方的 `xray.exe`、`geoip.dat` 和 `geosite.dat`。

## 功能

- 启动、停止本机 Xray
- 账号管理（UUID、启用或停用、分享链接）
- 线路管理（按国家或地区出口，供 v2rayN 等客户端选择）
- 复制 v2rayN 链接、Clash Meta 配置，以及二维码
- 局域网订阅（供手机或其它设备导入）
- 按账号、按线路的流量统计
- 在线状态、访问记录、目标请求次数
- 登录后自动启动 Xray、订阅服务和管理窗口

## 工作方式

本机作为局域网 VLESS 服务器（TCP，默认不使用 TLS，适合只在受信任的局域网内使用）。客户端用 UUID 认证。

如果这台电脑本身在需要代理才能访问外网的环境，Xray 会把流量转到本机 Clash Verge 的 SOCKS（默认 `127.0.0.1:7897`）再出网。请不要把未认证的 SOCKS、或本机统计 API 暴露到局域网。

## 编译

需要 Windows 自带的 .NET Framework 4.8 编译器 `csc.exe`。

1. 打开「命令提示符」（不要用会改写 `/` 参数的 Git Bash）
2. 进入本仓库目录
3. 运行 `compile.bat`

成功后会生成 `V2RayManager.build.exe`。先关掉正在运行的管理窗口和后台订阅进程，再把它复制到安装目录，并命名为 `V2RayManager.exe`。

## 安装

1. 从 [Xray-core Releases](https://github.com/XTLS/Xray-core/releases) 下载 Windows 版本，将 `xray.exe`、`geoip.dat`、`geosite.dat` 放到同一文件夹
2. 将编译好的 `V2RayManager.exe`、`QRCoder.dll`、`V2RayManager.ico` 放到同一文件夹
3. 运行 `V2RayManager.exe`
4. 若本机需要经 Clash 出网，请先安装并运行 [Clash Verge](https://github.com/clash-verge-rev/clash-verge-rev)，混合端口保持 `7897`

更细的编译说明见 `编译说明.txt`。

## 安全说明

- 只给可信设备使用
- 访问记录只记录目标域名或 IP，不记录网页内容，也不解密 HTTPS
- 不要把 `accounts.json`、`config.json`、日志和统计文件提交到 Git（已在 `.gitignore` 中排除）

## 集群面板（整合版）

`panel/` 使用 Go、Vue 3 和 SQLite，集中管理多台 VPS 的 Xray / Hysteria2 节点，提供 SSH 部署、账号同步和每账号独立订阅。

- 公网节点可多选协议（默认 **VLESS + Reality + Vision**，另支持 Trojan Reality/TLS、Hysteria2、VLESS WS/gRPC+TLS）
- 外网用户流量直连各 VPS，**不经过**家里的 Windows 中转
- 本仓库根目录的 Windows 程序仍用于**局域网**场景，两者可同时使用

详细说明与启动方式见 [panel/README.md](panel/README.md)。

## 许可证

本项目采用 MIT 许可证，见 [LICENSE](LICENSE)。二维码功能使用 [QRCoder](https://github.com/codebude/QRCoder)（MIT），见 `LICENSE-QRCoder.txt`。Xray-core 本身请遵循其官方许可证。
