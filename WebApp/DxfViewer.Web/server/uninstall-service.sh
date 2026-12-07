#!/usr/bin/env bash
# Layout Converter (Web) systemd 서비스 제거
#
# 사용법:
#   sudo bash uninstall-service.sh           # 서비스만 제거 (설치 폴더·계정은 그대로)
#   sudo bash uninstall-service.sh --purge   # 설치 폴더 (/opt/layoutconverter-web)·업로드 임시 폴더·실행 계정까지 삭제
set -euo pipefail

NAME=layoutconverter-web
DEST=/opt/layoutconverter-web
SVC_USER=layoutconverter
PURGE=0
while [ $# -gt 0 ]; do
    case "$1" in
        --purge) PURGE=1; shift ;;
        --dest) DEST="$2"; shift 2 ;;
        *) echo "알 수 없는 인수: $1"; exit 1 ;;
    esac
done
if [ "$(id -u)" -ne 0 ]; then echo "root 권한으로 실행하세요: sudo bash $0 $*"; exit 1; fi

# 방화벽 규칙을 지우기 위해 포트를 먼저 읽음
PORT=$(sed -n 's#.*--urls http://[^:]*:\([0-9]*\).*#\1#p' /etc/systemd/system/$NAME.service 2>/dev/null | head -1)

if [ -f /etc/systemd/system/$NAME.service ]; then
    systemctl disable --now "$NAME" 2>/dev/null || true
    rm -f /etc/systemd/system/$NAME.service
    systemctl daemon-reload
    echo "서비스 '$NAME' 을 제거했습니다"
else
    echo "서비스 '$NAME' 이 등록되어 있지 않습니다"
fi

if [ -n "${PORT:-}" ]; then
    if command -v ufw >/dev/null && ufw status 2>/dev/null | grep -q "Status: active"; then ufw delete allow "$PORT/tcp" >/dev/null 2>&1 || true; fi
    if command -v firewall-cmd >/dev/null && firewall-cmd --state >/dev/null 2>&1; then
        firewall-cmd --permanent --remove-port="$PORT/tcp" >/dev/null 2>&1 && firewall-cmd --reload >/dev/null || true
    fi
fi

if [ $PURGE -eq 1 ]; then
    rm -rf "$DEST" "/var/lib/$NAME" "/var/lib/private/$NAME"
    echo "설치 폴더·임시 폴더를 삭제했습니다"
    if id "$SVC_USER" >/dev/null 2>&1; then
        if userdel "$SVC_USER" 2>/dev/null; then echo "실행 계정 $SVC_USER 을 삭제했습니다"
        else echo "실행 계정 $SVC_USER 은 삭제하지 못했습니다 (실행 중인 프로세스가 끝난 뒤: sudo userdel $SVC_USER)"; fi
    fi
fi
