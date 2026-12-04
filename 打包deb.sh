#!/usr/bin/env bash
# LiveSniffer Linux(.deb) 打包脚本 —— 在 WSL/Linux 中执行
# 用法：./打包deb.sh [版本号]   依赖：dpkg-deb（Ubuntu 自带）
set -euo pipefail

VERSION="${1:-1.0.0}"
ROOT="$(cd "$(dirname "$0")" && pwd)"
APP_DIR="$ROOT/dist/LiveSniffer-linux-x64"
OUT="$ROOT/dist/livesniffer_${VERSION}_amd64.deb"
# 在 Linux 原生文件系统里组装（/mnt/d 是 drvfs，权限固定 777，dpkg-deb 会拒绝）
STAGE="$(mktemp -d /tmp/livesniffer-deb.XXXXXX)"
trap 'rm -rf "$STAGE"' EXIT

if [ ! -x "$APP_DIR/LiveSniffer" ]; then
  echo "未找到 Linux 发布产物：$APP_DIR"
  echo "请先在 Windows 执行："
  echo "  dotnet publish src/LiveSniffer/LiveSniffer.csproj -c Release -r linux-x64 --self-contained true -o dist/LiveSniffer-linux-x64"
  exit 1
fi

rm -rf "$STAGE"/.??* 2>/dev/null || true
mkdir -p "$STAGE/DEBIAN" "$STAGE/opt/livesniffer" "$STAGE/usr/bin" "$STAGE/usr/share/applications"

# 程序本体
cp -a "$APP_DIR/." "$STAGE/opt/livesniffer/"
rm -rf "$STAGE/opt/livesniffer/download"

# 命令行入口
ln -sf /opt/livesniffer/LiveSniffer "$STAGE/usr/bin/livesniffer"

# 桌面菜单与图标
mkdir -p "$STAGE/usr/share/icons/hicolor/256x256/apps"
cp "$ROOT/src/LiveSniffer/Assets/livesniffer.png" "$STAGE/usr/share/icons/hicolor/256x256/apps/livesniffer.png"
cat > "$STAGE/usr/share/applications/livesniffer.desktop" <<'EOF'
[Desktop Entry]
Type=Application
Name=直播神探
Name[en]=LiveSniffer
GenericName=直播流嗅探与录制
Comment=抓取直播地址、录制 HLS/RTMP 直播流
Exec=/opt/livesniffer/LiveSniffer
Icon=livesniffer
Terminal=false
Categories=AudioVideo;Network;
Keywords=live;stream;record;sniff;直播;录制;嗅探;
StartupNotify=true
StartupWMClass=LiveSniffer
EOF

# 安装后赋权：允许普通用户抓包（Titanium/SharpPcap 需要 raw socket）
cat > "$STAGE/DEBIAN/postinst" <<'EOF'
#!/bin/sh
set -e
if command -v setcap >/dev/null 2>&1; then
  setcap cap_net_raw+eip /opt/livesniffer/LiveSniffer 2>/dev/null || true
fi
exit 0
EOF

# 控制信息
cat > "$STAGE/DEBIAN/control" <<EOF
Package: livesniffer
Version: ${VERSION}
Section: video
Priority: optional
Architecture: amd64
Maintainer: LiveSniffer Project <livesniffer@users.noreply.github.com>
Depends: libx11-6, libice6, libsm6, libfontconfig1, libgl1, ffmpeg
Recommends: libpcap0.8, libcap2-bin, policykit-1
Description: 直播流嗅探与录制工具
 独立实现的直播流嗅探工具：代理抓取直播地址、录制 HLS/RTMP 直播流、
 手机热点代理抓取、RTMP 推流地址嗅探。
EOF

# 权限归一（源在 drvfs 上全是 777）
find "$STAGE" -type d -exec chmod 755 {} +
find "$STAGE" -type f -exec chmod 644 {} +
chmod 755 "$STAGE/opt/livesniffer/LiveSniffer"
chmod 755 "$STAGE/DEBIAN/postinst"

dpkg-deb --build --root-owner-group -Zxz "$STAGE" "$OUT"
echo
echo "已生成：$OUT"
ls -lh "$OUT"
