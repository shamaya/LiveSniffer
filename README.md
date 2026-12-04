# 直播神探 LiveSniffer

一个独立实现的直播流嗅探与录制工具：通过本地 HTTP(S) 代理识别网页里的直播地址，或直接抓取 RTMP 推流地址，然后一键录制为本地文件。

> 本项目为 clean-room 独立实现，不包含、不破解任何商业软件的代码或资源。

## 功能

- **代理抓取**：内置 HTTPS 中间人代理（8888 端口），浏览器播放直播时自动识别 m3u8 / flv 等地址
- **RTMP 嗅探**：基于 Npcap/libpcap 抓取 1935 端口流量，解析 AMF0 提取推流地址与流名
- **录制**：调用 ffmpeg 录制 HLS/RTMP/HTTP-FLV，统一输出 `.flv`，支持多路并发、断流自动重连（最多 3 次，每次写入新文件）、手动停止
- **转 MP4**：录完后在任务列表点「转MP4」，先无损转封装，不兼容时自动重新编码；原 flv 保留
- **手机抓取**：手机连接同一 WiFi 并把代理设为 `电脑IP:8888`，即可抓取 App 内的直播地址
- **播放**：调用 mpv / PotPlayer / VLC / ffplay 播放识别到的流（透传 Referer/UA）
- **任务管理**：视频列表（地址/名称/类型/发现时间）+ 录制任务列表（时长/速度/码率/大小），名称可编辑

## 系统要求

| 平台 | 要求 |
|---|---|
| Windows | Windows 10 1607+ / Windows 11，x64 |
| Linux | x64 桌面环境（GNOME 下可自动设置系统代理），需安装 `ffmpeg` |
| 抓包（可选） | Windows 安装 [Npcap](https://npcap.com)（勾选 WinPcap 兼容模式）；Linux 需 `libpcap` |
| 开发环境 | .NET SDK **11+**（Avalonia 12 的 XAML 源生成器依赖 Roslyn 4.14） |

## 快速开始（Windows）

```bat
REM 开发运行
启动.cmd

REM 或手动
dotnet run --project src\LiveSniffer\LiveSniffer.csproj -c Debug
```

发布自包含版本（目标机无需安装 .NET）：

```bat
发布.cmd
```

产物在 `dist\LiveSniffer-win-x64`，可自行压缩分发。若本机找不到 ffmpeg，可用环境变量 `FFMPEG_DIR` 指定目录后重新发布。

## Linux

```bash
# 1. 在安装了 .NET SDK 的机器上发布 Linux 版本
dotnet publish src/LiveSniffer/LiveSniffer.csproj -c Release -r linux-x64 \
  --self-contained true -o dist/LiveSniffer-linux-x64

# 2. 打包 deb（在 WSL / Linux 中执行，依赖 dpkg-deb）
./打包deb.sh 1.0.0

# 3. 安装
sudo dpkg -i dist/livesniffer_1.0.0_amd64.deb
sudo apt -f install     # 如提示缺依赖
```

deb 安装后会自动为程序添加 `cap_net_raw` 权限（普通用户可抓包），并在应用菜单创建「直播神探」。

## 自动构建与发布（GitHub Actions）

推送代码到 `main` 或提交 PR 时，Actions 会自动构建 Windows 压缩包（内置 ffmpeg）与 Linux deb，产物在对应工作流页面的 Artifacts 中下载。

推送版本标签会自动创建 GitHub Release 并附上两个安装包：

```bash
git tag v1.0.0
git push origin v1.0.0
```

## 使用流程

1. 点击「开始抓取」，再点击「系统代理」开关（首次会请求信任根证书）
2. 浏览器打开直播页面并播放，地址会自动出现在视频列表
3. 选中行点「录制」，或直接点行内「录制」按钮
4. 在任务列表查看进度、速度、码率，可随时停止

**下载目录**：

- Windows：程序目录 `\download`（无写权限时回退 `%AppData%\LiveSniffer\downloads`）
- Linux：`~/Videos/LiveSniffer`（读取 XDG 视频目录）
- macOS：`~/Movies/LiveSniffer`
- 均可用环境变量 `LIVESNIFFER_DOWNLOAD_DIR` 覆盖

配置文件与日志位于 `%AppData%\LiveSniffer`（Linux 为 `~/.config/LiveSniffer`）。
根证书存放在该目录下的 `certs\`：`rootCert.pfx` 为私钥文件（Linux 权限 600，不要外传），
`live-sniffer-ca.cer` 为可导入系统/手机的公钥证书，首次点「开始抓取」时自动生成。

## 目录结构

```
src/LiveSniffer/
  Models/       数据模型
  Services/     嗅探、录制、播放、抓包、路径等核心服务
  Platform/     系统代理 / 证书安装的平台实现
  ViewModels/   MVVM 视图模型
  Views/        Avalonia 界面
启动.cmd        开发启动脚本（Windows）
发布.cmd        Windows 自包含发布 + 附带 ffmpeg
打包deb.sh      Linux .deb 打包脚本
实现方案.md     设计与实现过程记录
```

## 常见问题

- **首次开始抓取弹「安全警告」**：这是安装本地根证书的系统确认，点「是」即可（用于解密 HTTPS）。
- **录制提示找不到 ffmpeg**：安装 ffmpeg，或在弹出的对话框里手动选择 `ffmpeg.exe`；发布版会把 ffmpeg 放在 `tools\`。
- **抓不到 App 内直播**：确认手机与电脑同一局域网、代理指向 `电脑IP:8888`，并已在手机上安装并信任根证书。
- **Linux 下 Firefox 抓不到 HTTPS**：Firefox 使用独立证书库，需在浏览器设置中手动导入 `~/.config/LiveSniffer/certs/live-sniffer-ca.cer` 并单独设置代理。

## 免责声明

本项目仅供学习研究与录制**你有权录制的内容**使用。请遵守各直播平台的服务条款与当地法律法规，不得用于侵犯他人权益或商业盗播。使用者需自行承担因使用本工具产生的一切责任。

## 许可证

[MIT](LICENSE)
