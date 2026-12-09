#!/usr/bin/env bash
# Layout Converter (Web) 를 Linux 서버에 설치하고 systemd 서비스로 등록·시작
#
# 사용법 (배포 폴더 = zip 을 푼 폴더에서, root 권한으로):
#   sudo bash install-service.sh                # 포트 5080, 설치 위치 /opt/layoutconverter-web
#   sudo bash install-service.sh --port 8080    # 다른 포트
# 다시 실행하면 새 배포 폴더로 갱신 (설정 파일을 고쳤다면 이전 것을 *.bak-날짜 로 보관). 제거는 uninstall-service.sh
set -euo pipefail

PORT=
NAME=layoutconverter-web                # 서비스 이름
DEST=/opt/layoutconverter-web           # 설치 위치
SVC_USER=layoutconverter                # 실행 계정 (로그인 불가 시스템 계정)
OLD_NAME=dxfviewer-web                  # 이름 바꾸기 전 서비스 (있으면 멈추고 등록 해제, 포트는 이어받음)
while [ $# -gt 0 ]; do
    case "$1" in
        --port) PORT="$2"; shift 2 ;;
        --dest) DEST="$2"; shift 2 ;;
        *) echo "알 수 없는 인수: $1 (사용법: sudo bash install-service.sh [--port 5080] [--dest /opt/layoutconverter-web])"; exit 1 ;;
    esac
done

if [ "$(id -u)" -ne 0 ]; then echo "root 권한으로 실행하세요: sudo bash $0 $*"; exit 1; fi
# 포트: 지정이 없으면 이미 등록된 서비스 (이전 이름 포함) 의 포트, 그것도 없으면 5080
if [ -z "$PORT" ]; then
    for f in /etc/systemd/system/$NAME.service /etc/systemd/system/$OLD_NAME.service; do
        PORT=$(sed -n 's#.*--urls http://[^:]*:\([0-9]*\).*#\1#p' "$f" 2>/dev/null | head -1)
        [ -n "$PORT" ] && break
    done
    PORT=${PORT:-5080}
fi
if ! command -v systemctl >/dev/null; then echo "systemd 가 없는 시스템입니다. 직접 실행: ./LayoutConverter.Web --urls http://0.0.0.0:$PORT"; exit 1; fi
SRC="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
if [ ! -f "$SRC/LayoutConverter.Web" ]; then echo "LayoutConverter.Web 이 없습니다: $SRC (Linux 용 배포 폴더인지 확인: publish-server.ps1 -Runtime linux-x64)"; exit 1; fi

# 실행 계정
if ! id "$SVC_USER" >/dev/null 2>&1; then
    useradd --system --no-create-home --shell /usr/sbin/nologin "$SVC_USER" 2>/dev/null || useradd -r -M -s /sbin/nologin "$SVC_USER"
fi

# 실행 중이면 멈춤
systemctl stop "$NAME" 2>/dev/null || true
# 이름 바꾸기 전 서비스는 멈추고 등록 해제 (같은 포트를 쓰므로). 그 설치 폴더는 그대로 둠 (지우기: sudo rm -rf /opt/$OLD_NAME)
if [ -f /etc/systemd/system/$OLD_NAME.service ]; then
    systemctl disable --now "$OLD_NAME" 2>/dev/null || true
    rm -f /etc/systemd/system/$OLD_NAME.service
    systemctl daemon-reload
    echo "이전 이름의 서비스 $OLD_NAME 을 멈추고 등록 해제했습니다"
fi

# 파일 복사 (같은 폴더에서 실행했으면 복사 생략). 고친 설정 파일은 보관
if [ "$SRC" != "$DEST" ]; then
    mkdir -p "$DEST"
    stamp=$(date +%Y%m%d%H%M%S)
    for f in appsettings.json DxfRules.json; do
        if [ -f "$DEST/$f" ] && ! cmp -s "$DEST/$f" "$SRC/$f"; then
            cp -p "$DEST/$f" "$DEST/$f.bak-$stamp"
            echo "이전 $f 을 $DEST/$f.bak-$stamp 로 보관했습니다 (고친 내용이 있으면 새 파일에 옮기세요)"
        fi
    done
    cp -a "$SRC/." "$DEST/"
fi
# 권한: 쓰기는 root 만, 실행 파일은 755 (Windows 에서 만든 tar.gz 는 모든 파일이 rw-rw-rw- 이고 실행 권한이 없음)
chown -R root:root "$DEST"
chmod -R u=rwX,go=rX "$DEST"
chmod 755 "$DEST/LayoutConverter.Web" "$DEST"/*.sh 2>/dev/null || true
[ -f "$DEST/createdump" ] && chmod 755 "$DEST/createdump"
command -v restorecon >/dev/null && restorecon -R "$DEST" >/dev/null 2>&1 || true   # SELinux (RHEL 계열)

# 국제화 라이브러리 (libicu) 가 없으면 없이 실행
ICU="# libicu 있음"
if ! (ldconfig -p 2>/dev/null | grep -q libicuuc); then
    ICU="Environment=DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1"
    echo "libicu 가 없어 국제화 기능 없이 실행합니다 (동작에는 영향 없음. 설치하면 더 좋음: apt install libicu-dev / dnf install libicu)"
fi

# systemd 서비스 등록. 업로드 임시 파일은 /var/lib/layoutconverter-web/uploads (/tmp 가 메모리인 시스템 대비)
cat > /etc/systemd/system/$NAME.service <<UNIT
[Unit]
Description=Layout Converter (Web)
After=network-online.target
Wants=network-online.target

[Service]
Type=notify
User=$SVC_USER
Group=$SVC_USER
WorkingDirectory=$DEST
ExecStart=$DEST/LayoutConverter.Web --urls http://0.0.0.0:$PORT
Environment=NOBROWSER=1
Environment=DOTNET_CLI_TELEMETRY_OPTOUT=1
Environment=LayoutConverter__TempDir=/var/lib/$NAME/uploads
Environment=LayoutConverter__LearnedRules=/var/lib/$NAME/LearnedRules.json
$ICU
StateDirectory=$NAME
Restart=on-failure
RestartSec=60
TimeoutStartSec=60
# 보안: 권한 최소화
NoNewPrivileges=true
PrivateTmp=true
ProtectSystem=full
ProtectHome=true

[Install]
WantedBy=multi-user.target
UNIT
systemctl daemon-reload
systemctl enable "$NAME" >/dev/null
systemctl restart "$NAME"

# 방화벽: ufw 또는 firewalld 가 켜져 있으면 포트 허용
if command -v ufw >/dev/null && ufw status 2>/dev/null | grep -q "Status: active"; then
    ufw allow "$PORT/tcp" >/dev/null && echo "ufw: TCP $PORT 허용"
elif command -v firewall-cmd >/dev/null && firewall-cmd --state >/dev/null 2>&1; then
    firewall-cmd --permanent --add-port="$PORT/tcp" >/dev/null && firewall-cmd --reload >/dev/null && echo "firewalld: TCP $PORT 허용"
fi

# 응답 확인
ok=0
for i in $(seq 1 30); do
    if command -v curl >/dev/null; then curl -fs -o /dev/null "http://localhost:$PORT/" && ok=1 && break
    else (exec 3<>/dev/tcp/127.0.0.1/$PORT) 2>/dev/null && ok=1 && break; fi
    sleep 1
done
if [ $ok -ne 1 ]; then
    echo "서비스가 응답하지 않습니다. 로그 확인: journalctl -u $NAME -n 50"
    exit 1
fi

echo
echo "설치 완료. 다른 PC 의 브라우저에서 다음 주소를 여세요:"
for ip in $(hostname -I 2>/dev/null); do case "$ip" in *:*) ;; *) echo "  http://$ip:$PORT" ;; esac; done
echo "  http://$(hostname):$PORT"
echo
echo "설정: $DEST/appsettings.json (동시 처리 수 등), 인식 규칙: $DEST/DxfRules.json"
echo "설정을 바꾼 뒤: sudo systemctl restart $NAME   /   로그: journalctl -u $NAME -f"
