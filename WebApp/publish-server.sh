#!/usr/bin/env bash
# 서버 기에 복사할 배포 폴더 만들기 (Linux 의 개발 PC 또는 서버에서, .NET 8 SDK 필요)
#
# 사용법 (저장소 폴더에서):
#   bash WebApp/publish-server.sh               # Linux 서버용 (linux-x64)
#   bash WebApp/publish-server.sh linux-arm64   # ARM 서버용
# 결과: WebApp/publish/LayoutConverterWeb-<런타임>/ 폴더와 같은 이름의 .tar.gz (.NET 런타임 포함, 약 100MB)
# 이 서버에서 바로 설치: cd WebApp/publish/LayoutConverterWeb-linux-x64 && sudo bash install-service.sh
set -euo pipefail
RUNTIME="${1:-linux-x64}"
HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
OUT="$HERE/publish/LayoutConverterWeb-$RUNTIME"
rm -rf "$OUT" "$OUT.tar.gz"
dotnet publish "$HERE/DxfViewer.Web/DxfViewer.Web.csproj" -c Release -r "$RUNTIME" --self-contained true -o "$OUT" -p:DebugType=none
chmod +x "$OUT/LayoutConverter.Web" "$OUT"/*.sh 2>/dev/null || true
tar -czf "$OUT.tar.gz" -C "$OUT" .
echo
echo "배포 폴더: $OUT"
echo "압축 파일: $OUT.tar.gz ($(du -m "$OUT.tar.gz" | cut -f1) MB)"
echo "서버에 복사해서: mkdir layoutconverter && tar -xzf $(basename "$OUT").tar.gz -C layoutconverter && cd layoutconverter && sudo bash install-service.sh"
