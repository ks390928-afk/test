# Layout Converter — 레이아웃 도면을 인식해 Layout Json 으로 변환

공장·건물 레이아웃 도면 (DXF·DWG 읽기 지원) 을 읽어 바닥·벽·문·창·기둥·계단·도로·경계선·설비·책상·의자·컨베이어·소화기·작업자 등을 자동 인식하고,
3D 로 확인하면서 InsighTwin 용 **Layout Json** (Dxf2Json 과 같은 형식) 으로 변환하는 앱입니다.

- 실행 파일: WPF 판 `LayoutConverter.exe`, Web 판 `LayoutConverter.Web(.exe)` (서비스 이름 `LayoutConverterWeb` / `layoutconverter-web`).
  저장소 안의 폴더·네임스페이스 이름 (`DxfViewer.*`) 은 예전 이름 그대로입니다.
- 무료 배포 프로그램 (프리웨어, 소스 비공개). 사용 조건: [`LICENSE.txt`](LICENSE.txt)
- 제3자 소프트웨어 고지와 DWG·DXF 상표 안내: [`THIRD-PARTY-NOTICES.txt`](THIRD-PARTY-NOTICES.txt) (아래 "라이선스·상표" 참조)

- **WPF 판 (메인)**: `WinApp/` — C# / .NET 8 / WPF + [HelixToolkit](https://github.com/helix-toolkit/helix-toolkit) (MIT). Unity 불필요.
- **Web 판**: `WebApp/` — ASP.NET Core (.NET 8) 서버 + 브라우저 3D ([three.js](https://threejs.org/) 0.170.0, MIT). 분석은 서버, 표시는 브라우저.
- Unity 판: `UnityApp/` — Unity 2022 LTS (참고 구현)
- 인식 처리 (Core) 는 모든 판이 같은 소스 (`UnityApp/Assets/DxfScene/Core/`) 를 공유합니다.

- DXF / DWG 읽기: [ACadSharp](https://github.com/DomCR/ACadSharp) (MIT 라이선스)
- 인식 규칙: `UnityApp/Assets/StreamingAssets/DxfRules.json` (빌드 후에도 exe 옆의 `DxfRules.json` 에서 수정 가능)

## 폴더 구성

| 경로 | 내용 |
|---|---|
| `WinApp/DxfViewer.sln` | WPF 판 솔루션 (Visual Studio 2022 로 열기) |
| `WinApp/DxfViewer.Wpf/ExportPanel.xaml` | 왼쪽 패널 "출력" 탭의 출력 설정·내보내기 (트리의 종류·모델 칸 포함) |
| `WinApp/DxfViewer.Wpf/CheckPresets.cs` | 체크 상태 저장·불러오기 |
| `LICENSE.txt` | 이 프로그램의 사용 조건 (무료 배포 · 프리웨어. 빌드·배포 폴더에 함께 복사됨) |
| `THIRD-PARTY-NOTICES.txt` | 제3자 소프트웨어 고지 (빌드·배포 폴더에 함께 복사됨) |
| `Directory.Build.props` | 프로그램 버전 (WPF·Web·CLI 공통, **수정할 때마다 올림**) |
| `MANUAL.md` | 사용설명서 (빌드·배포 폴더에 함께 복사됨. 화면 제목 옆 "사용설명서" 에서 목차·사용 조건·제3자 고지·버전과 함께 표시) |
| `UnityApp/` | Unity 2022.3 프로젝트 |
| `UnityApp/Assets/DxfScene/Core/` | 읽기·영역 (층/안) 검출·요소 인식 (Unity 비의존 C#) |
| `UnityApp/Assets/DxfScene/Core/Export/` | Layout Json 출력 (Dxf2Json 형식) |
| `UnityApp/Assets/DxfScene/Runtime/` | 메시 생성, 화면 (IMGUI), 카메라 조작, 파일 선택 |
| `UnityApp/Assets/DxfScene/Editor/` | 첫 실행 시 프로젝트 설정 (API 호환 수준 등) |
| `UnityApp/Assets/Plugins/ACadSharp/` | ACadSharp 3.8.30 (netstandard2.1) |
| `UnityApp/Assets/StreamingAssets/DxfRules.json` | 인식 규칙 + Layout Json 기본 설정 |
| `UnityApp/Assets/StreamingAssets/Textures/` | 설비·랙·차량·작업자·상자 면 그림 (WPF 판·Web 판 공유, `Tools/make_textures.py` 로 만듦, 작업자 원본 그림은 `Tools/texture_src/`) |
| `Tools/DxfSceneCli/` | Unity 없이 Core 를 검증하는 콘솔 도구 (.NET 8) |
| `WebApp/DxfViewer.Web/` | Web 판 서버 (API: `Api.cs`) |
| `WebApp/DxfViewer.Web/wwwroot/` | Web 판 화면 (HTML / CSS / JavaScript, three.js 포함) |
| `WebApp/publish-server.ps1` | 서버 기에 복사할 배포 폴더 만들기 (`server/install-service.ps1` 로 서비스 등록) |

## 사용법 (WPF 판)

1. Visual Studio 2022 (".NET 데스크톱 개발" 워크로드) 로 `WinApp/DxfViewer.sln` 을 열고 F5 로 실행.
   명령으로는 `dotnet run --project WinApp/DxfViewer.Wpf` (Windows, .NET 8 SDK).
2. "파일 열기…" 또는 화면에 끌어다 놓기로 도면 (DXF·DWG) 을 연다.
3. 층·안 확인 (아래 Unity 판 4. 와 같음) → "3D 생성".
4. 3D 보기: 왼쪽 드래그 회전, 왼쪽+오른쪽 버튼 드래그 (또는 가운데 드래그) 이동, 휠 확대·축소 (**Shift+휠: 한 칸에 5배 폭**). 왼쪽 패널에서 층·요소 표시 전환.
   - **겹친 요소 숨기기** (트리 위의 체크, 기본 켜짐): 같은 층·같은 요소에서 더 큰 물체 안에 평면 면적의 지정 % (기본 70 %) 이상 들어간 물체를 숨깁니다 (큰 요소에 흡수. 출력에서도 빠짐).
     넓이가 같은 물체가 겹치면 먼저 나온 것을 남깁니다. 숨긴 수는 트리 위에 "겹쳐서 숨긴 물체 N개" 로 나오고, 체크를 끄면 다시 보입니다 (Ctrl+Z 로도 되돌림. "모두 표시" 는 이것은 그대로 둠).
     체크와 % 는 출력 설정과 함께 저장되며, 규칙 파일 기본값은 `layoutExport.hideContained` / `containRatio` (CLI 출력도 이 값을 따름).
   - **요소 트리**: 요소의 ▶ 를 펼치면 출처 (레이어·블록 이름·형상 판별 방법·문자) → 크기 (같은 크기 / 벽은 두께 / 나머지는 면적대) 로 자동으로 묶여 있어, 묶음 단위로 체크해 보이기·숨기기 합니다.
     일부만 보이는 요소·묶음은 체크가 ■ 로 표시되고 개수가 "보이는 수/전체" 로 나옵니다. 꺼진 요소의 묶음을 켜면 그 묶음만 보입니다. 오른쪽 클릭: "이 요소만 표시"·"이 묶음만 표시"·"모두 표시".
     체크 칸 = 보이기·숨기기, **이름 클릭** = 그 줄을 골라 3D 에서 하늘색 반투명으로 표시 (보이는 물체만. 다시 클릭하거나 Esc 로 해제). 오른쪽 클릭 메뉴가 열려 있는 동안도 그 줄의 물체를 하늘색으로 표시.
   - **3D 화면 Ctrl+클릭** (Ctrl 을 누른 채 왼쪽 클릭): 메뉴가 열려 있는 동안 대상 물체가 하늘색 반투명으로 표시됨. 트리에서도 그 물체가 든 줄을 펼쳐 골라 둠 (메뉴를 닫으면 그 줄의 물체 전체가 하늘색). 클릭한 물체에 대해 "이것 숨기기" / "같은 것 모두 숨기기" (같은 요소·출처·크기) / "같은 출처 모두 숨기기" / "이 요소 숨기기" / "같은 것만 표시".
     물체가 없는 곳을 Ctrl+클릭하면 메뉴 없이 선택 해제 (트리에서 고른 줄도 해제). 되돌리기는 Ctrl+Z, 모두 표시는 트리 위의 [모두 표시].
   - **Shift + 왼쪽 드래그**: 사각형 안에 완전히 들어간 물체를 골라 (하늘색으로 표시) "선택한 것 숨기기" / "선택한 것만 표시".
   - **Ctrl+Z** 또는 "되돌리기": 숨기기를 하나씩 되돌림. "모두 표시": 하나씩 숨긴 물체와 꺼진 요소를 처음 상태로.
   - 하나씩 숨긴 물체는 Layout Json 에서도 빠집니다 (**보이는 것 = 출력 대상**).
5. 왼쪽 패널 위의 **표시 | 출력** 탭으로 전환. 트리는 하나이고, "출력" 탭에서는 트리에 종류 칸이 붙고 아래에 출력 설정과 "Layout Json 내보내기…" 가 나옵니다 (아래 참조). 왼쪽 패널의 폭은 두 탭이 같고, 모델 칸을 열었을 때만 넓어집니다.
6. **출력에서 제외**: 트리 줄 또는 3D 물체 (Ctrl+클릭) 의 오른쪽 클릭 메뉴 "출력에서 제외" — 화면에는 그대로 보이지만 Layout Json 에서는 빠집니다. 그 줄은 회색 취소선으로 표시. "출력에 다시 포함" 으로 되돌림.
7. **체크 상태 저장**: 층 아래의 "체크 상태" 에서 "저장…" 으로 이름을 붙여 저장하고, 목록에서 고르면 그대로 적용 (Ctrl+Z 로 되돌리기 가능).
   층·요소·묶음의 표시와 출력 제외가 저장됩니다. 묶음은 트리 경로로 저장되므로 비슷한 도면에도 쓸 수 있고, 하나씩 숨긴 물체는 같은 도면에만 적용됩니다. 저장 위치 `%AppData%\LayoutConverter\CheckPresets.json`.
8. 인식 규칙은 exe 와 같은 폴더의 `DxfRules.json`. 수정 후 파일을 다시 열면 반영.
9. "전체 보기": 3D 화면 오른쪽 위의 버튼 (보는 방향은 그대로 전체가 들어오게).
10. 제목 옆의 "사용설명서": 사용 방법 (`MANUAL.md`), 사용 조건 (`LICENSE.txt`, 무료 배포 · 프리웨어), 제3자 소프트웨어 고지, 버전.

## 사용법 (Web 판)

1. .NET 8 SDK 가 있는 PC 에서 `dotnet run --project WebApp/DxfViewer.Web` 실행.
   Windows 에서는 브라우저가 자동으로 `http://localhost:5080` 을 엽니다 (자동으로 열지 않으려면 환경 변수 `NOBROWSER=1`).
   다른 주소·포트: `dotnet run --project WebApp/DxfViewer.Web --urls http://0.0.0.0:5080` (같은 네트워크의 다른 PC 에서 접속할 때. 방화벽 허용 필요).
2. "파일 열기…" 또는 화면에 끌어다 놓기로 도면 (DXF·DWG) 을 올린다 (서버로 업로드 → 서버에서 분석).
3. 층·안 확인 → "3D 생성" (WPF 판과 같음. 파일을 열면 항상 이 화면부터).
4. 3D 보기·요소 트리·Ctrl+클릭 메뉴 (대상은 하늘색 표시)·Shift+드래그 범위 선택·Ctrl+Z 되돌리기: WPF 판 4. 와 같음. 더블클릭: 클릭한 곳을 주시점으로.
5. 표시 | 출력 탭·출력에서 제외·체크 상태 저장: WPF 판 5.~7. 과 같음. "Layout Json 내보내기…" 를 누르면 브라우저의 다운로드로 저장됩니다.
   출력 설정·출력 제외·체크 상태는 브라우저 (localStorage) 에 저장되어 다음 번에 그대로 쓰입니다. "기본값으로" 는 `DxfRules.json` 의 기본값.
   제목 옆의 "사용설명서" 는 사용 방법 (`MANUAL.md`)·사용 조건 (`LICENSE.txt`)·제3자 소프트웨어 고지 (`THIRD-PARTY-NOTICES.txt`)·버전을 앱 안의 창 (`manual.html`, 왼쪽 목차) 으로 엽니다.
6. 인식 규칙은 서버 실행 폴더 (`bin/…/DxfRules.json`) 의 파일. 수정 후 파일을 다시 열면 반영.

- 서버는 최근 도면 4개만 메모리에 둡니다 (임시 파일은 `%TEMP%/LayoutConverterWeb`). 서버를 다시 시작하면 파일을 다시 열어야 합니다.
- 브라우저는 WebGL 을 쓰는 최신 Chrome / Edge / Firefox.
- 인증·HTTPS 는 없습니다. 사내 LAN 안에서만 쓰고 인터넷에 공개하지 마세요.

### 다른 서버 기에 배치 (Windows 서비스)

1. **배포 폴더 만들기** (개발 PC, 저장소 폴더에서):
   `powershell -ExecutionPolicy Bypass -File .\WebApp\publish-server.ps1`
   → `WebApp\publish\LayoutConverterWeb-win-x64\` 와 같은 이름의 `.zip` (약 100MB). .NET 런타임이 들어 있어 서버 기에 .NET 설치가 필요 없습니다.
2. **서버 기에 복사**: 폴더 (또는 zip 을 푼 것) 를 예를 들어 `C:\LayoutConverterWeb` 에 둔다 (사용자 폴더 아래는 피함).
3. **서비스 등록** (서버 기, 관리자 PowerShell, 그 폴더에서):
   `powershell -ExecutionPolicy Bypass -File .\install-service.ps1` (다른 포트: `-Port 8080`)
   - 서비스 `LayoutConverterWeb` 를 자동 시작으로 등록 (실행 계정 LocalService, 비정상 종료 시 1분 후 재시작)
   - 예전 이름의 서비스 `DxfViewerWeb` 가 있으면 멈추고 등록 해제 (그 폴더는 그대로이므로 필요 없으면 지움)
   - Windows 방화벽에 받는 TCP 포트 허용 규칙 추가
   - 끝나면 접속 주소 (`http://<서버 이름>:5080`) 를 표시
4. 다른 PC 의 브라우저에서 그 주소를 연다.
5. **갱신**: 서비스 멈춤 (`Stop-Service LayoutConverterWeb`) → 새 배포 폴더로 덮어쓰기 (`appsettings.json`·`DxfRules.json` 을 고쳤다면 보관) → `Start-Service LayoutConverterWeb`.
6. **제거**: `powershell -ExecutionPolicy Bypass -File .\uninstall-service.ps1` (서비스와 방화벽 규칙 제거, 폴더는 그대로).

### 다른 서버 기에 배치 (Linux 서버, systemd)

Ubuntu 20.04 이상 / Debian 11 이상 / RHEL·Rocky·Alma 8 이상 (x64) 등 systemd 를 쓰는 배포판. 서버에 .NET 설치는 필요 없습니다.

1. **배포 파일 만들기** (개발 PC, 저장소 폴더에서):
   - Windows: `powershell -ExecutionPolicy Bypass -File .\WebApp\publish-server.ps1 -Runtime linux-x64`
   - Linux (.NET 8 SDK 있음): `bash WebApp/publish-server.sh`
   → `WebApp/publish/LayoutConverterWeb-linux-x64.tar.gz` (약 45MB, 풀면 약 100MB). ARM 서버는 `linux-arm64`, Alpine 은 `linux-musl-x64`.
2. **서버에 복사해서 풀기** (예: `scp` 로 복사):
   `mkdir layoutconverter && tar -xzf LayoutConverterWeb-linux-x64.tar.gz -C layoutconverter && cd layoutconverter`
3. **서비스 등록**: `sudo bash install-service.sh` (다른 포트: `--port 8080`, 설치 위치: `--dest /opt/layoutconverter-web` 가 기본)
   - `/opt/layoutconverter-web` 에 복사, 전용 사용자 `layoutconverter` 로 실행하는 서비스 `layoutconverter-web` 를 자동 시작으로 등록 (비정상 종료 시 1분 후 재시작)
   - 예전 이름의 서비스 `dxfviewer-web` 가 있으면 멈추고 등록 해제 (포트는 이어받음. `/opt/dxfviewer-web` 는 그대로이므로 필요 없으면 지움)
   - 업로드 임시 파일은 `/var/lib/layoutconverter-web/uploads`
   - ufw / firewalld 가 켜져 있으면 포트 허용
   - libicu 가 없으면 국제화 없는 모드 (`DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1`) 로 실행 (화면·내보내기에는 영향 없음)
   - 끝나면 접속 주소 (`http://<서버 IP>:5080`) 를 표시
4. **갱신**: 새 tar.gz 를 푼 폴더에서 다시 `sudo bash install-service.sh`. 포트는 그대로 유지되고, 서버에서 고친 `appsettings.json`·`DxfRules.json` 은 `*.bak-날짜` 로 보관됩니다 (필요하면 다시 반영).
5. **제거**: `sudo bash /opt/layoutconverter-web/uninstall-service.sh` (서비스·방화벽 허용 제거, 파일은 그대로). `--purge` 를 붙이면 설치 폴더·임시 폴더·사용자도 삭제.

- 상태: `systemctl status layoutconverter-web` / 로그: `journalctl -u layoutconverter-web -f` / 다시 시작: `sudo systemctl restart layoutconverter-web`
- 서버 설정은 `/opt/layoutconverter-web/appsettings.json` 의 `"LayoutConverter"` (아래 표와 같음, 바꾼 뒤 다시 시작). 인식 규칙은 `/opt/layoutconverter-web/DxfRules.json`.
- 서비스로 실행하지 않고 시험할 때: 푼 폴더에서 `chmod +x LayoutConverter.Web && ./LayoutConverter.Web --urls http://0.0.0.0:5080` (Windows 에서 만든 tar.gz 에는 실행 권한이 기록되지 않음. `install-service.sh` 는 권한을 알아서 맞춤).
- 클라우드 서버 (AWS·Azure 등) 는 보안 그룹에서도 포트를 허용해야 합니다. 인터넷에 공개하지 마세요.

서버 설정은 배포 폴더의 `appsettings.json` 의 `"LayoutConverter"` (예전 이름 `"DxfViewer"` 도 읽음. 바꾼 뒤 Windows 는 `Restart-Service LayoutConverterWeb`, Linux 는 `sudo systemctl restart layoutconverter-web`):

| 키 | 기본값 | 내용 |
|---|---|---|
| `MaxSessions` | 4 | 메모리에 남겨 둘 도면 수. 넘으면 오래된 것부터 지움 (사용자 수 + 여유) |
| `SessionIdleMinutes` | 120 | 이 시간 (분) 동안 쓰지 않은 도면은 지움 (그 뒤 내보내기 하면 "파일을 다시 여세요") |
| `MaxConcurrentJobs` | 1 | 동시에 분석·3D 생성하는 도면 수. 나머지는 "대기 중" 으로 차례를 기다림 |
| `TempDir` | (빈칸) | 업로드 파일 임시 폴더. 비우면 서비스 계정의 `%TEMP%\LayoutConverterWeb` (Linux 서비스는 `/var/lib/layoutconverter-web/uploads`) |
| `LearnedRules` | (빈칸) | 분석 도우미의 질문에 답한 내용 (도면별) 을 저장할 파일. 비우면 Windows 는 `%ProgramData%\LayoutConverter\LearnedRules.json`, 그 밖은 서비스 계정의 LocalApplicationData. Linux 서비스는 `/var/lib/layoutconverter-web/LearnedRules.json` (모든 사용자가 같이 씀) |

- 메모리 기준: 300MB 도면의 분석에 약 3.3GB, 480MB 도면 (K.dxf) 에 약 5.3GB. 큰 도면을 다루면 8GB 이상, 여러 사람이 쓰면 16GB 이상 권장 (`MaxConcurrentJobs` 를 늘리면 그만큼 더 필요).
- 디스크: 열린 도면 수 × 도면 크기 만큼의 임시 공간.
- 서비스로 실행하지 않고 시험할 때: 배포 폴더에서 `LayoutConverter.Web.exe --urls http://0.0.0.0:5080` (방화벽 허용은 따로 필요).
- 오류는 Windows: 이벤트 뷰어 > Windows 로그 > 응용 프로그램 (원본 `LayoutConverterWeb`), Linux: `journalctl -u layoutconverter-web`.
- 내보내기 설정은 각 사용자의 브라우저에 저장되고, 인식 규칙 (`DxfRules.json`) 은 서버의 것을 모두가 같이 씁니다.

## 사용법 (Unity 판)

1. Unity Hub 에서 `UnityApp` 폴더를 연다 (Unity 2022.3 LTS). 처음에는 자동으로 API 호환 수준이 `.NET Framework` 로 설정됩니다.
2. `Assets/Scenes/Main.unity` 를 열어 Play, 또는 `File > Build Settings > Windows` 로 빌드.
3. "파일 열기…" 로 도면 (DXF·DWG) 선택 (exe 인수로 경로를 넘겨도 열립니다).
4. **층·안 확인 화면**
   - 도면 안에서 떨어져 있는 그림 (도면 틀 단위) 을 "영역" 으로 검출해 오른쪽 개요도에 번호와 함께 표시합니다.
   - `1F`, `2층`, `지상 1 층`, `B1` 등의 문자로 층을 자동 인식합니다. 인식하지 못한 영역은 층이 빈칸 (빨강) 이 되므로 입력하세요 (`1`, `2`, `B1` 등).
   - 같은 층에 영역이 여러 개 있으면 (예: `대안` / `ALT` 가 붙은 여러 안, 같은 층의 다른 도면) 그 층에서 사용할 안을 선택합니다.
   - 필요 없는 영역은 체크를 해제합니다.
   - **도면 1 단위 = ○ mm** (기본 1): 1/10 로 그린 도면 (예: AMR 이 100 단위) 이면 `10` 을 넣고 [다시 읽기]. 파일을 이 배율로 다시 읽으므로 3D·Layout Json 치수와 크기 기준 (짧은 선 무시 등) 이 모두 실제 mm 로 맞습니다. CLI 는 환경 변수 `UNIT=10`.
   - **층 맞춤** ("회전" 기본 = 자동): 2층 이상은 바로 아래층의 벽·기둥과 가장 많이 겹치는 회전 (0/90/180/270도) 과 위치를 자동으로 찾습니다 (90도 돌려 그린 층, 건물 일부만 그린 층도 맞춤).
     맨 아래층이 기준이고, 자동 결과가 예전 방식 (벽 범위의 왼쪽 아래 맞춤) 보다 뚜렷이 낫지 않으면 예전 방식 그대로입니다. "위치 보정 X/Y (m)" 는 그 결과에 더해집니다.
     3D 생성 후 "층·안 다시 선택" 으로 돌아오면 영역마다 결과 (예: "→ 자동: 270° (겹침 96%)") 가 나옵니다. 틀렸으면 회전을 직접 고르고 (이때는 왼쪽 아래 맞춤 + 위치 보정) 다시 생성합니다.
   - **도면 틀 맞춤**: 고른 층의 영역이 모두 도면 틀 (같은 크기의 바깥 테두리) 로 그려져 있으면 자동 맞춤 대신 **도면 틀의 왼쪽 아래** 를 서로 맞춥니다 (같은 틀에 층마다 그린 도면은 틀 기준으로 위치가 맞음). 결과 표시는 "→ 도면 틀 왼쪽 아래 맞춤".
   - **점 맞춤**: 영역의 [점 맞춤] 을 누르고, 개요도에서 그 영역의 점 (건물 모서리·기둥 등) → 아래층 영역의 같은 점 을 차례로 클릭합니다. 1쌍이면 위치만 (회전은 기준층과 같음 또는 직접 고른 회전), **2쌍이면 회전 (90도 단위) 도** 맞춥니다. 2쌍을 고르면 자동으로 끝, Esc 또는 [점 맞춤 끝] 으로 1쌍에서 끝낼 수 있습니다.
     클릭한 점은 가까운 선 끝점에 붙습니다. 점을 고르면 위치 보정은 0 이 되고, 그 뒤 위치 보정을 넣으면 점 맞춤 결과에 더해집니다. 기준 영역은 이 층보다 아래층으로 고른 영역이어야 하며, 다른 기준 영역을 클릭하면 처음부터 다시 고릅니다. [지우기] 로 점을 지우면 원래 맞춤 방식으로 돌아갑니다. 결과 표시는 "→ 점 맞춤 (#1 기준, 회전 270°)".
   - **개요도**: 휠로 확대·축소, 드래그로 이동, [전체 보기] 로 처음 크기. 확대하면 보이는 범위를 다시 그려 선이 선명해집니다. 왼쪽 아래에 축척 막대 (1·2·5 × 10ⁿ m, 확대에 따라 바뀜, 도면 1 단위가 1 이 아니면 그 값도) 를 표시합니다.
5. **3D 보기**: 도면을 열면 정면 (도면 아래쪽에서 좌우 기울기 없이 45도 위) 에서 전체를 보여 줌. 왼쪽 패널에서 층·요소별 표시 전환. 오른쪽 드래그: 회전 / 가운데 드래그·Shift+오른쪽 드래그: 이동 / 휠: 확대·축소 (Shift+휠: 5배 폭) / WASD·QE: 이동 / F: 전체 보기

## Layout Json 내보내기 (Dxf2Json 형식)

3D 생성 후 왼쪽 패널의 **"출력" 탭** 에서 설정하고 "Layout Json 내보내기…" 로 저장합니다 (예전의 내보내기 대화상자는 없어짐).

- **출력 대상 = 보이는 것 − 출력에서 제외한 것**. 층·요소·묶음의 체크와 하나씩 숨긴 물체는 "표시" 탭과 같습니다 (체크는 한 곳뿐).
  화면에 보이게 둔 채 출력에서만 빼려면 오른쪽 클릭 "출력에서 제외" (회색 취소선). 주차장·구역·미분류 블록은 처음에 출력에서 제외되어 있습니다 (`layoutExport.disabled`).
  출력 탭 아래에 "출력 대상: N개 층, 물체 N개 (WALL … · BOX …)" 가 나옵니다.
- **종류·모델 칸**: 모든 줄에서 종류 (FLOOR / WALL / BORDER / BOX / DOOR / CONVEYOR / MACHINE / PILLAR / TREE / WORKER) 와 **모델** (Type 22 의 Name) 을 고릅니다.
  **모델 칸은 처음에는 숨겨져 있고**, 트리 줄 오른쪽 클릭 (또는 3D 물체 Ctrl+클릭) 의 **"모델 지정…"** 으로 엽니다. 표시 탭으로 바꾸면 닫힙니다.
  요소 줄의 종류는 요소 전체, 아래 줄 (출처·크기 묶음) 의 종류는 그 묶음만 바꿉니다. 아래 줄의 종류 칸 첫 항목 (WPF 판 `(위 줄)`, Web 판은 괄호 안에 위 줄의 종류) 은 위 줄의 종류를 따릅니다
  (예: `설비 > 레이어: EQ > 0.3×0.3m` 만 WORKER). 종류가 바뀌는 줄에서는 위 줄의 모델 지정을 물려받지 않고 그 종류의 기본 모델을 씁니다.
  모델은 비워 두면 위 줄의 지정 → 종류의 기본 모델 (BOX·MACHINE·DOOR·PILLAR·TREE·WORKER 모델) 을 쓰고, 깊은 줄 (작은 묶음) 의 지정이 우선합니다. 모델 칸의 도움말에 실제로 쓰일 모델이 나옵니다.
  종류·모델 칸을 연 동안 그 행은 노란색, 3D 화면에서는 해당 요소·묶음이 노란색으로 점멸합니다.
  트리 줄 오른쪽 클릭 또는 3D 화면 물체의 Ctrl+클릭 "모델 지정…" 으로 출력 탭의 해당 줄 (모델 칸) 로 바로 갈 수 있습니다.
- **모델 목록**: 모델 칸에서 고를 모델을 한 줄에 1개 "이름, X, Y, 높이" (모델 원래 크기 m) 로 적습니다. BOX 는 Q = 물체 크기 / 원래 크기 (X, Y, 높이), MACHINE 은 Qx·Qy 만 (Qz = 1). 목록에 없는 이름은 종류의 기본 모델 크기를 씁니다.
  기본은 바닥 → FLOOR, 문 → DOOR, 컨베이어 → CONVEYOR, 벽 (벽·자동 추정 벽·창) → WALL, 경계선 → BORDER, 도로 → ROAD, 설비 관련 (설비·형상 추정 설비) → MACHINE, 랙·키팅 → RACK, 차량·지게차·AGV → TRUCK, 기둥 → PILLAR, 수목 → TREE, 작업자 → WORKER, **그 밖 (벽이 아닌 물체) 은 BOX** 입니다. 주차장·구역·미분류 블록은 처음에 출력에서 제외되어 있습니다.
  **작업자** 는 블록 이름·레이어 이름에 `WORKER`·`작업자`·`OPERATOR`·`PERSON` 등이 들어간 것 (또는 문자 `작업자`). 도면의 그림 크기와 관계없이 사람 크기 상자 (0.64 × 0.62, 높이 1.88 m) 를 블록 기준점에 두고, 블록 회전을 방향으로 씁니다 (블록의 아래쪽 (-Y) = 정면).
  종류 칸에서 다른 요소·묶음도 WORKER 로 바꿀 수 있습니다.
  종류를 바꾸면 그 줄 (과 종류가 따라 바뀐 아래 줄) 의 모델도 새 종류의 것으로 바뀝니다 (규칙 파일에 그 종류용 지정이 있으면 그것, 예: 차량 = MACHINE 이면 `A/05/WINCAR_01_0`. 없으면 종류의 기본 모델).
  **기둥** 은 PILLAR 로 나가며 모델은 `A/02/Pillar_6_0` (원래 크기 0.5 × 0.5, 높이 5) 입니다. BOX 처럼 크기·높이에 맞춰 늘립니다 (Q = 크기 / 모델 크기).
  **수목** 은 TREE 로 나가며 모델은 나무 모델 `A/02/Tree1_0` (원래 크기 5.5 × 5.5, 높이 9.3) 이 기본입니다. 나무는 모양이 찌그러지지 않도록 가로·세로·높이를 같은 배율 (도면의 지름 / 5.5) 로 늘립니다 (예: 지름 5.5 m → 높이 9.3 m, 1.4 m → 2.4 m).
  **차량** 은 TRUCK 으로 나가며 모델은 차량 모델 `A/05/WINCAR_01_0` (원래 크기 폭 2.0 × 길이 5.0, 높이 2.19) 이 기본입니다. 가로·세로가 다른 모델이므로 모델의 긴 변을 도면 물체의 긴 변에 맞춰 회전합니다 (Rz). 앞뒤는 도면에서 알 수 없으므로 반대로 놓일 수 있습니다.
- **출력 설정**: FLOOR 높이, WALL 높이·두께, FLOOR/WALL 색 (R,G,B 0~1), DOOR/MACHINE/BOX 모델명과 모델 원래 크기 (DOOR 는 `1.5: 모델A, 3: 모델B, 모델C` 처럼 폭별로 지정 가능. 트리 줄의 모델 칸도 같은 형식), FLOOR 형식 (93 + 94 / 91) 과 바닥 없는 층의 Type (92 / 91), WALL 겹침 정리 (합칠 간격).
- 설정은 `%AppData%\LayoutConverter\LayoutExportSettings.json` 에 저장되어 다음에도 사용됩니다 (종류·출력 제외는 규칙 파일 기본값과 다른 것만 저장. 예전 `%AppData%\DxfViewer` 의 파일은 처음 실행 때 복사). "기본값으로" 는 `DxfRules.json` 의 `layoutExport` 값으로 되돌립니다.
  모델 지정은 트리 경로 (`"EquipmentAuto > 형상: 닫힌 도형 > 1.0×1.0m"` 등) 로 저장되므로, 같은 레이어·블록·크기의 묶음이 있는 다른 도면에도 그대로 적용됩니다.
- 파일 이름 기본값: `<도면명>_YYMMDDhhmmss_Layout.json`

출력 형식 (Dxf2Json `frontend/src/layoutExport.ts` 기반. FLOOR 93 / 94 / 92 는 이 앱에서 추가):

| 순서 | Type | 내용 |
|---|---|---|
| `e[0]` | 0 | 헤더. Name = 도면 파일명, Floor = 층 수, Mx/My = 전체 범위 (93) 크기 (91 형식이면 가장 큰 FLOOR 크기) |
| FLOOR 전체 | 93 | 모든 층의 출력 요소 전체 (바닥 + 바닥 밖의 도로·경계선·랙 등) 를 합친 범위. 바닥이 있는 층마다 1개 (`FLR_01`, `FLR_02` …, 아래층부터 1, 2, …), 모든 층이 같은 크기·같은 중심 (P = 0, 0). Pz = (번호 - 1) × FLOOR 높이 **- 0.05** (1층 = -0.050. 전체에 1개면 -0.050), Qx/Qy = 크기 (m), Group 4 |
| 바닥 없는 층 | 92 (설정으로 91) | 바닥이 하나도 없는 층은 93 대신 이것 1개 (크기 = 전체 범위). 그 층에는 94 가 없음 |
| FLOOR 부분 | 94 | 실제로 바닥이 있는 부분. 바닥 물체마다 외접 사각형 1개. 그 층 93 에 대한 상대 좌표: Px/Py = 93 중심에서의 위치, Pz = 0, Qx/Qy = 크기 |
| (예전 형식) | 91 | "FLOOR 를 93 + 94 로 출력" 을 끄면 층마다 91 1개 (그 층 바닥의 외접 사각형) |
| WALL | 43 | P/Q = 첫 두 점, 3번째 이후 점은 `Points` ("x,y,0,0" 반복) 와 `Oz` (점 수). Mx = 두께, My = 높이, Group 2 |
| BORDER | 42 | 경계선. 점은 WALL 과 같음 (P/Q·`Points`·`Oz`, 이어진 선은 하나로). Name = `BORDER`, Mx = 0.1, My = 0.02, Pz = 0.1 (높이 0.1 m 미만이므로), Ix = 0, `Ox`·`Oy` 키 없음, 색 = 3D 화면의 표시 색, Group 2. 겹침 정리 사용 시 WALL 과 같이 정리 (벽과는 섞지 않음) |
| ROAD | 44 | 도로. 중심선의 점 (P/Q·`Points`·`Oz`, 이어진 선은 하나로. 겹침 정리 사용 시 WALL 과 같이 정리 후 연결). 띠·면으로 그린 도로는 방향 있는 외접 사각형의 긴 축 = 중심선, 짧은 변 = 폭. 선으로만 그린 도로는 폭 = `roadWidth` (기본 3 m), 1 m 보다 짧은 선 조각 (점선 등) 은 뺌. Name = `ROAD`, Pz = 0.1, Mx = 0.2, My = 0.02, Ix = 0, Iy = 1, **Ox = 도로 폭**, Oy = 0.1 (두께), Cr/Cg/Cb = 0.78, 0.78, 0, Wx/Wy/Wz = 0.16, 0.03, 0.03, Group 2 |
| MACHINE | 22 | Name = `M/01/5AM_0` (모델 크기 **2.8 × 3.12, 높이 3.3**). 방향 있는 사각형: P = 중심, M = 크기 (Mz = 0), Q = M / 모델 크기, Qz = 1, Rz = 모델의 긴 변이 물체의 긴 변을 향하는 회전 (도). 기본 모델 `M/01/5AM_0` 만 따로: 물체의 긴 변을 로컬 X 로 보고 Qx = 긴 변 / 2.8 (모델 X), Qy = 짧은 변 / 3.12 (모델 Y), 높이는 작은 쪽 배율에 맞춤: Qz = min(Qx, Qy) 를 0.5 ~ 2 로 제한, Mz = 3.3 × Qz, Mx = 긴 변, My = 짧은 변. 도면에서 가로로 긴 설비 = **Rz 180**, 세로로 긴 설비 = **Rz -90**, 비스듬한 설비는 가로·세로 중 가까운 쪽 기준으로 그 각도만큼 돌림 (45 도에서 바뀜). 차량 `A/05/WINCAR_01_0` 등 다른 모델은 긴 변을 맞추기만 함 (Rz = 회전). 차량 모델은 높이도 5AM_0 과 같이 Qz = min(Qx, Qy) 를 0.5 ~ 2 로 제한, Mz = 2.19 × Qz (그 밖의 모델은 Qz 1, Mz 0). 가로·세로가 같은 모델로 바꾸면 예전처럼 외접 사각형 / Rz 180 |
| RACK | 22 | 랙·키팅. Name = `W/07/s_truck_0` (모델 크기 1.73 × 1.11, 높이 1.68). MACHINE 의 방향 있는 사각형과 같음: P = 중심, M = 평면 크기 (Mz 0), Qx/Qy = M / 모델 크기, Rz = 모델의 긴 변이 물체의 긴 변을 향하는 회전 (도), **Qz = 1 (높이는 모델 그대로)**. 3D 면 그림 = 랙 |
| TRUCK | 22 | 차량·지게차·AGV. Name = `A/05/WINCAR_01_0` (모델 크기 2.0 × 5.0, 높이 2.19). RACK 과 같이 모델의 긴 변을 물체의 긴 변에 맞춤 (Rz = 회전), Qx/Qy = M / 모델 크기, 높이는 작은 쪽 배율: Qz = min(Qx, Qy) 를 0.5 ~ 2 로 제한, Mz = 2.19 × Qz. Cr/Cg/Cb = 0. 3D 면 그림 = 차량 |
| BOX | 22 | Name = `A/02/Frame_Box_0`. 방향 있는 상자: P = 중심, Pz = 띄움 높이, M = 크기·높이 (m), Q = M / 모델 크기 (X 1, Y 1, 높이 1), Rz = 회전 (도). 평면이 정사각형인 모델 (BOX·PILLAR·TREE 기본 모델) 은 회전을 -45 ~ 45 도로 접음 (90 도 돌린 물체 = 가로·세로를 바꾼 Rz 0). 층·안 확인 화면에서 회전·위치 보정을 하면 회전 → 이동 순으로 적용한 결과를 각도 0 으로 봄, Cr/Cg/Cb = 3D 화면의 표시 색 (Type 22 중 색을 내는 것은 BOX 뿐, 나머지는 0). **높이가 0.1 m 미만 (바닥 면·얇은 선 등) 이면 높이는 그대로 두고 놓는 위치 Pz 에 0.1 m 를 더함** (PILLAR·TREE·WORKER·WALL·BORDER 도 같음. Z-fighting 방지) |
| PILLAR | 22 | Name = `A/02/Pillar_6_0`. BOX 와 같은 방법 (모델 크기 0.5, 0.5, 높이 5) 이지만 Cr/Cg/Cb = 0. BOX 와 같은 자리 (도면 순서) 에 섞여 나옴 |
| TREE | 22 | Name = `A/02/Tree1_0`. BOX 와 같으나 Qx = Qy = Qz = 지름 / 5.5, Mz = 9.3 × Q (모양 그대로), Cr/Cg/Cb = 0. BOX 와 같은 자리에 섞여 나옴 |
| CONVEYOR | 82 / 12 | 영역 → 중심선 경로. 층마다 첫 Type 12 앞에 Type 82 |
| DOOR | 22 | Name = 문 폭별 DOOR 모델: **폭 1.5 m 이하 `A/03/ACC700000` (1 × 0.03, 높이 2.1), 3 m 이하 `A/03/ACC700100` (2.1 × 0.03, 높이 2.1), 그보다 넓으면 `A/03/ACC800300` (6 × 0.02, 높이 3)**. Group 3. P = 문 중심, Rz = 문 방향 (도), **Qx = 문 폭 / 모델 폭, Qy = 1 (두께는 모델 그대로)**, Qz = 도면에 높이 (블록 3D 높이·문자) 가 있으면 높이 / 모델 높이, 없으면 1 (모델 높이 그대로). M = (문 폭, 모델 두께, 높이). 벽 가까이의 문은 인식 때 벽에 맞춰 둡니다 (아래 "문 맞춤") |
| WORKER | 22 | Name = WORKER 모델 (기본 `A/07/worker015_0` = S-Prodis 의 `Accessory\07\worker015_0`, 출력 설정에서 변경. 예전 이름 `D/worker015_0` 은 설정을 읽을 때 바꿈). 사람 크기 그대로: Q = 1, M = 표시 상자 크기, 위치 = 중심, Rz = 방향 (-180~180 도, 블록 회전). **1 m 안 (외곽선끼리) 에 MACHINE 이 있으면 가장 가까운 MACHINE 쪽을 봄** (작업자 중심에서 가장 가까운 MACHINE 외곽선 위의 점 쪽. 3D 표시의 정면 = 로컬 -Y. S-Prodis 모델은 Rz 0 에서 도면 위쪽 (+Y) 을 보므로 Rz 는 180도 더함. 3D 표시도 같은 쪽을 봄. 숨긴·출력 제외한 MACHINE 도 봄) |

- Type 22 의 Rz (도) 는 도면의 회전 각도 (반시계 +) 와 반대 방향 (시계 +) 으로 출력합니다.
- 좌표는 m. 93 + 94 형식이면 모든 층·요소가 전체 범위 (93) 중심을 (0,0) 으로 한 공통 좌표라 1F·2F 의 위치 관계가 그대로 나옵니다 (층 맞춤은 층·안 확인 화면: 자동 또는 회전 지정 + 위치 보정). 91 형식이면 각 FLOOR 중심 기준. 숫자는 소수 3자리. "Json 의 요소 1개를 1행으로 출력" (기본 ON) 이면 `e` 배열의 요소를 1행씩 씁니다.
- **Draft.json** ("Draft.json 도 출력", 기본 OFF): Layout Json 과 같은 폴더에 층마다 `Draft1.json`, `Draft2.json` … (번호 = Layout 의 Floor 번호). D:\Dxf2Json 의 Draft.json 과 같은 형식
  (엔티티 1개 = `{"entityId": n,"entityType": "ARC", "points": [ { "x": 1.234,"y": 5.678,"z": 0 }, … ] }` — entityId·entityType 은 1행, 점은 1개 1행, z 는 0. 파일은 `{"Project", "LayoutEditorVersion", "SaveDateTime", "entities": [...]}` (머리 3개는 같이 출력한 Layout Json 과 같은 값), 들여쓰기 2, m 소수 3자리).
- Layout Json·Draft.json 의 `LayoutEditorVersion` = `"Layout Converter <출력한 앱의 버전>"` (예: `Layout Converter 1.0.23`, Directory.Build.props 의 Version).
  내용은 그 층 영역 안의 **모든 선** (LINE·LWPOLYLINE·POLYLINE·ARC·CIRCLE·ELLIPSE·SPLINE, 블록 분해 후. 문자·해치 제외. 곡선은 현의 오차 10mm 이하로 나눔. 겹친 선·X 표시·작은/큰 원·치수·통심·중심선·문자 틀은 뺌 — 인식 방식 참고). 좌표는 **Layout Json 과 같음** (층 맞춤 회전·이동 후, 93 중심 = 원점). FLOOR 범위 (93·92, 91 형식이면 그 층 바닥) 밖은 잘라내므로 Draft 전체 범위의 중심도 원점 (도면 틀·멀리 떨어진 선 때문에 Draft 를 자기 범위 중심에 놓는 프로그램에서 어긋나지 않게). 잘려서 둘로 나뉜 선의 뒷부분은 새 entityId, 잘린 원은 ARC.
  가로·세로 모두 "최소 (m)" (기본 0.1) 보다 작은 선은 뺍니다. entityId = 도면을 읽은 순서의 엔티티 번호. 규칙 `global.draft: false` 면 선을 기록하지 않아 메모리를 아낍니다 (Draft 출력 불가). Web 판은 층마다 따로 내려받습니다. CLI 는 `DRAFT=1` (LAYOUT 과 같은 폴더).
- 벽·울타리·띠 같은 얇은 요소는 중심선으로, 끝점이 0.25 m 이내로 이어지면 하나의 다중점 WALL 로 합칩니다.
  WALL 로 지정한 면적이 있는 요소 (설비 등) 는 닫힌 외곽선 WALL (첫 변의 중점에서 시작해 한 바퀴) 로 출력합니다.
- **WALL 겹침 정리** (기본 ON): 층마다 벽·울타리·띠·창의 선을 모아 출력 전에 정리합니다.
  1. 같은 방향 (1.5도 이내) 이고 "합칠 간격" (기본 0.6 m) 이내에서 구간이 겹치는 선 — 벽의 양쪽 선, 벽 외곽선의 마주보는 변, 같은 선의 중복, 벽 / 자동 추정 벽의 이중 출력 — 을 중심선 1개로 합칩니다 (색은 긴 쪽 카테고리). 중심선 위치는 양쪽 선의 중간이며, 같은 위치의 선 길이 합이 구간의 25% 에 못 미치는 짧은 옆 조각은 위치 계산에서 뺍니다 (긴 벽이 옆 조각 쪽으로 밀리지 않도록).
  2. 벽 끝의 마감선 (벽 두께만큼의 짧은 직교선) 을 지웁니다.
  3. L / T 접합부의 끝점을 상대 벽 중심선에 맞춥니다 (연장 / 잘라냄). 같은 두 끝점을 잇는 중복 선은 하나만 남깁니다.
  샘플 도면에서 같은 선 위에 겹친 WALL 길이는 72~76% → 0~0.3%, WALL 요소 수는 약 1/2~1/7 이 됩니다.
- FLOOR 사각형은 인식된 바닥판 (벽·기둥 범위) 입니다. 91 형식에서는 FLOOR 가 없으면 내보낼 수 없습니다 (93 + 94 형식은 바닥 없는 층이 92 / 91 로 나감).
- **종류 추가** (PILLAR, 크레인, 문자 등): `Core/Export/LayoutExportSettings.cs` 의 `LayoutType` 에 값을 추가하고 `LayoutExporter.Build` 에 출력 처리를 추가합니다. 카테고리와의 대응은 `DxfRules.json` 의 `layoutExport.types` 또는 출력 탭의 종류 칸에서 지정합니다.

```jsonc
"layoutExport": {
  "floorHeight": 8, "wallHeight": 3, "wallThickness": 0.1,
  "floorColor": [ 0.71, 0.81, 0.48 ], "wallColor": [ 0.91, 0.51, 0.10 ],
  "machineModel": "M/01/5AM_0", "machineModelSize": [2.8, 3.12, 3.3],
  "doorModel": "1.5: A/03/ACC700000, 3: A/03/ACC700100, A/03/ACC800300",  // 문 모델: "폭(m 이하): 모델" 을 쉼표로, 마지막 = 그보다 넓은 문 (모델 이름 하나만 쓰면 모든 문)
  "boxModel": "A/02/Frame_Box_0", "boxModelSize": [ 1, 1, 1 ],   // X, Y(평면), Z(높이)
  "rackModel": "W/07/s_truck_0",               // 랙·키팅 모델 (원래 크기는 models: 1.73, 1.11, 1.68)
  "truckModel": "A/05/WINCAR_01_0",            // 차량 (TRUCK) 모델 (원래 크기는 models: 2.0, 5.0, 2.19)
  "workerModel": "A/07/worker015_0",              // 작업자 모델 (Q = 1)
  "pillarModel": "A/02/Pillar_6_0", "treeModel": "A/02/Tree1_0",  // 기둥·나무 모델 (원래 크기는 models)
  "useDisplayColor": true,                     // FLOOR/WALL 색 = 3D 표시 색
  "splitFloor": true,                          // FLOOR = 93 (전체 범위) + 94 (바닥 부분). false 면 층마다 91
  "noFloorType": 92,                           // 바닥이 하나도 없는 층의 Type (92 또는 91)
  "defaultType": "BOX",                        // 지정 없는 카테고리
  "types": { "Slab": "FLOOR", "Door": "DOOR", "Conveyor": "CONVEYOR", "Label": "NONE",
             "Wall": "WALL", "WallAuto": "WALL", "Window": "WALL", "Boundary": "BORDER", "Road": "ROAD",
             "Equipment": "MACHINE", "EquipmentAuto": "MACHINE", "Rack": "RACK", "Vehicle": "TRUCK",
             "Worker": "WORKER", "Column": "PILLAR", "Tree": "TREE" },
  "disabled": [ "Parking", "Zone", "Unknown" ],  // 처음에 출력에서 제외
  "roadWidth": 3,                              // ROAD 의 Ox: 선으로만 그린 도로의 폭 (띠·면은 도면의 폭)
  "hideContained": true, "containRatio": 0.7,  // 겹친 요소 숨기기
  "optimizeWalls": true, "wallMergeDistance": 0.6,      // WALL 겹침 정리
  "models": [ { "name": "A/02/Tree1_0", "size": [ 5.5, 5.5, 9.3 ] },    // 모델 목록 (이름 + 원래 크기). 사용자 목록에 없어도 추가됨
              { "name": "A/02/Pillar_6_0", "size": [ 0.5, 0.5, 5 ] },
              { "name": "A/05/WINCAR_01_0", "size": [ 2.0, 5.0, 2.19 ] },
              { "name": "W/07/s_truck_0", "size": [ 1.73, 1.11, 1.68 ] },
              { "name": "A/03/ACC600000", "size": [ 1.05, 0.05, 2.1 ] },
              { "name": "A/03/ACC700000", "size": [ 1, 0.03, 2.1 ] },
              { "name": "A/03/ACC700100", "size": [ 2.1, 0.03, 2.1 ] },
              { "name": "A/03/ACC800300", "size": [ 6, 0.02, 3 ] } ],
  "nodeModels": { "Vehicle": "A/05/WINCAR_01_0" },  // 트리 경로 → 모델 (예: "Equipment > 블록: PUMP"). 사용자 지정이 없는 경로에는 추가됨
  "nodeTypes": { },                            // 트리 경로 → 종류 (아래 줄만 다른 종류로. 보통은 출력 탭에서 지정)
  "modelLooks": { "A/05/WINCAR_01_0": "vehicle" }  // 모델 → 3D 면 그림 (트리 줄에서 이 모델을 고르면 그 그림)
}
```

## 인식 방식

1. **레이어 이름·블록 이름·문자** 를 `DxfRules.json` 의 정규식과 대조 (위에 있는 카테고리 우선)
   - 블록 이름 일치 → 그 블록을 하나의 물체 (방향 있는 상자) 로 배치
   - 규칙에 없는 블록은 도형 수가 `explodeLimit` (20,000) 이하면 분해해서 안의 도형을 인식하고, 넘으면 "미분류 블록" (처음에 숨김·출력 제외).
     단 **가로 또는 세로가 `containerSize` (5 m) 를 넘는 블록** (설비 라인 전체를 담은 "그릇" 블록 등) 은 도형 수와 상관없이 분해합니다 (그릇 블록 분해로 읽는 도형 합계 `containerTotalLimit` 1,000만 개까지).
   - 레이어 이름 일치 → 닫힌 도형은 돌출, 열린 선은 벽·띠·울타리로 생성
   - **인식·Draft 에서 빼는 선** (`global.drop`, 층·안 확인 그림에는 그대로 보임): 끝 출력 로그에 빼낸 수가 나옵니다.
     - 겹친 선: 양 끝이 같은 (1mm) LINE 은 하나만 (같은 분류끼리. 모든 레이어)
     - X 표시: 길이가 같고 중점이 같은 엇갈린 두 LINE (사각형 안의 X, 길이 100mm 이상. 모든 레이어)
     - 아래는 규칙에 안 걸린 레이어만: 반지름 0.1 m 미만 원 (`smallCircle`), 반지름 1~3 m 원 (`circleMin`~`circleMax`),
       치수·통심·중심선 (레이어 이름 `layers`, 선종류 `linetypes` — CENTER·DASHDOT 등. ByLayer·ByBlock 도 따라감),
       글자에 꼭 맞는 문자 틀 (`textFrames`: 닫힌 폴리라인 꼭짓점 6개 이하 또는 LINE 4개 직사각형 안에 글자 폭 ≥ 긴 변의 40%·높이 ≥ 짧은 변의 36%
       (주석·문자 레이어 `textFrameLayers` 의 틀은 25%) 인 문자가 있고, 안쪽 다른 선 ≤ 2개. "9m x 3m" 같은 크기 문자는 남김.
       작업대처럼 이름만 적은 작은 물체는 글자가 틀보다 작아 남음). CLI `ISO=1` 로 판정 과정 출력
   - 문자 일치 (`소화기`, `책상`, `컨베이어` 등) → 기본 크기의 물체를 문자 위치에 배치
2. **벽 레이어의 두 선**: 벽 레이어에서 나란한 두 선 (간격 50mm ~ `wallPairMaxThickness` 600mm) 은 실제 두께의 벽 1개로 만들고, 짝이 없는 부분만 기본 두께로 만듭니다.
3. **형상 판별** (레이어·블록 이름이 없어도, `global.shapeAuto` 로 켜고 끔). 형상으로 만든 물체는 원래 카테고리 (문·계단·기둥·도로) 또는 "설비 (형상 추정)" 에 들어갑니다.
   - **밀집 선 덩어리**: 복잡하게 얽힌 선 (1 m 칸 안의 선 길이 합 15 m 이상인 칸이 2칸 이상 이어진 곳) 은 덩어리 전체를 설비 1개로 만들고, 그 선은 벽 추정에 쓰지 않습니다 (설비 안의 짧은 평행선이 벽이 되지 않도록). 10 m 보다 긴 선은 넣지 않습니다. 10 m (`denseMaxSize`) 보다 큰 덩어리는 (밀집 선 덩어리·이어진 선 덩어리 모두) 선이 가장 적은 줄 (통로) 에서 잘라 나누고 (나란한 두 라인이 하나로 붙지 않도록), 상자 방향은 선의 주 방향에 맞춥니다. 단 닫힌 Polyline·해치 등 **도형 하나가 감싼 덩어리** (덩어리가 그 도형 넓이의 절반 이상) 와 닫힌 도형으로 찾은 설비는 하나의 요소로 보고 나누지 않습니다. `shapeAuto.dense` 등으로 조정.
   - 도로: 미분류의 선을 이어 붙인 닫힌 고리 두 개 (길이 ≥ 100m) 가 일정한 간격 (폭 2~40m) 으로 나란히 한 바퀴 돌면 (트랙·순환 도로) 그 사이를 "도로·통로" 띠로 (약 100m 씩 나눔, 출처 "형상: 두 줄 고리 (폭 …m)"). 1103_Layout_R7 의 위쪽 긴 고리 (폭 15m) 등
   - 문: 약 90도 (70~110도) 의 호 (반지름 0.3~3m) + 경첩 (호 중심) 에서 한쪽 끝까지의 문짝 선 → 다른 쪽 끝 (닫힌 문 위치) 에 문
   - 계단: 같은 길이·같은 간격 (200~400mm) 의 평행선 5개 이상
   - 기둥: 같은 크기 (0.2~1.5m) 의 작은 정사각형·원·칠한 도형이 6개 이상, 3개 이상이 한 줄 (X 또는 Y 가 같음) 위, 서로 1.5m 이상 떨어짐
   - 설비 (형상 추정): 미분류의 닫힌 도형 (짧은 변 ≥ 0.5m, 긴 변 ≤ 30m, 다른 도형 안에 든 것·원 제외) 과 서로 이어진 선 덩어리 (선 4개 이상).
     둘레의 절반 이상이 벽을 따라가는 도형은 방, 문자가 6개 이상 든 도형은 표제란·범례·표, 단순한 사각형 안에 큰 문자 (글자 높이 ≥ 짧은 변의 20%) 만 있고 다른 선이 없는 것은 방·구역 이름의 틀 (단 "9m x 3m" 처럼 크기를 적은 것은 물체로 둠), 100㎡ 이상인데 중심 ±30m 안에 벽이 12개 미만인 도형은 건물 밖의 외형·주차장·도면 틀로 보고 제외. 같은 크기 도형이 맞닿아 4개 이상 줄지은 것은 무늬 (바닥 블록 등) 로 보고 제외. 길이가 폭의 8배를 넘는 가늘고 긴 덩어리 (배관 등) 제외
   - 설비 레이어 등 상자형 카테고리에서 선으로만 그린 물체: 이어진 선 덩어리의 외접 사각형 (20m 이하)
4. **벽 자동 추정**: 어떤 규칙에도 걸리지 않은 직선 중 평행한 2개 선 (간격 80~600mm, 겹침 500mm 이상, 길이 ≥ 두께×2) 을 벽으로 봅니다 ("벽 (자동 추정)" 으로 따로 표시). 벽 방향·두께·중심선은 두 선의 실제 방향으로 잽니다 (같은 직선 위의 선끼리는 벽이 되지 않음).
   같은 간격 (150~650mm) 으로 4개 이상 나란한 선 (계단·그레이팅 등) 은 제외하고, 형상으로 판별한 설비·계단·기둥 안의 추정 벽, 나란히 놓인 설비 사이 틈, 바닥 블록 무늬 위의 추정 벽은 지웁니다.
5. **문 맞춤**: 문 (블록은 도면의 문 기호 전체) 에서 0.5 m 안에 벽·창이 있으면 그 벽 안의 문으로 봅니다. 문의 두께는 그대로 둡니다.
   - 벽 사이 (벽 끝과 벽 끝 사이의 빈 곳. 짧게 가로지른 벽 끝 마감선은 그 중심선을 경계로) 를 문 기호가 70% 이상 덮으면: 방향 = 벽 방향, 폭 = 벽 사이 거리, 위치 = 그 사이의 가운데 (벽 중심선 위)
   - 벽 사이가 아니면 (벽이 문 앞을 지나감 등): 방향 = 벽 방향 (문 기호가 가장 길게 따라 놓인 벽), 위치 = 벽 중심선 위, 폭·높이 = 도면 (문 기호의 벽 방향 길이)
   - 문의 방향은 벽 방향 그대로, 문 중심선 = 벽 중심선. 벽 끝에 직각으로 닿기만 한 문은 돌리지 않습니다.
6. 설비 안의 `H : 14m` / `450H` 같은 문자는 높이로 (품번 속의 H — `V600-H11`, `ATP38XL050-A-H37` 처럼 앞뒤에 글자·숫자·`-` 가 붙은 것과 MText 서식 코드 `\H0.5x;` 는 제외), 어느 물체에도 들어가지 않은 `9m x 3m` 같은 크기 문자는 "구역" 으로 바닥에 표시합니다.
7. 실명·설비명 문자는 라벨로 띄워 표시합니다.
8. **분석 도우미의 답** (도면별): 3D 생성 뒤 규칙에 없는 블록·레이어 중 영향이 큰 것 (블록: 개수 × 넓이 (2 미만은 묻지 않음), 레이어: 추정한 물체 수 × 3 + 선 수 × 0.02) 을 최대 5개 묻습니다.
   추천 답이 같고 그 모양이 80% 이상인 레이어, 추천 답·크기 (5%) 가 같은 블록은 한 질문으로 묶고 ([하나씩 묻기] 로 나눔), 앞 질문과 같은 물체를 절반 이상 가리키는 질문과 추천이 '지금 그대로' 인 것은 묻지 않습니다.
   이미 답한 것 (반영 전 포함)·[나중에] 를 누른 것은 그 도면을 여는 동안 3D 를 다시 만들어도 묻지 않고, [그만 묻기] 를 누르면 그 도면을 여는 동안 더 묻지 않습니다.
   답은 `LearnedRules.json` (`{"version":2,"drawings":[{file,hash,updated,blocks:{이름:카테고리 id|"ignore"|"skip"},layers:{…}}]}`) 에 도면 (파일 내용 SHA-256, 없으면 같은 파일 이름) 별로 저장되고,
   그 도면을 읽을 때 레이어·블록 이름 규칙보다 먼저 적용합니다. `ignore` = 인식에서 뺌 (개요도·Draft 에는 남음), `skip` = 지금대로 (다시 묻지 않음).
   추천 답은 블록 안 문자 → 가는 모양 → 지금 결과의 다수 → 크기·모양 순, 레이어는 그 선으로 만든 물체의 60 % 이상인 종류로 정합니다. CLI: `STORY=1` (분석 글·질문 출력), `LEARNED=파일` (답 파일 적용).

주요 기본값 (`DxfRules.json` 에서 변경 가능): 벽 4.0m, 문 2.1m, 설비 1.5m, 층고 4.5m, 천장 없음.

## 인식 규칙 조정

도면마다 레이어 이름이 다르므로 잘 인식되지 않는 요소는 규칙에 추가하세요.

```jsonc
{ "id": "Conveyor", "name": "컨베이어", "mode": "Box",
  "blocks": [ "CONV", "컨베이어" ],   // 블록 이름 (정규식)
  "layers": [ "CONV" ],               // 레이어 이름
  "texts":  [ "컨베이어$" ],          // 문자
  "height": 0.8, "color": "#FFB300" }
```

`mode`: `Wall` / `Box` / `Door` / `Window` / `Flat` / `Fence` / `Stair` / `Marker`

### 바닥 위 요소의 표시 높이

3D 화면에서는 바닥판 위의 요소 (바닥판 외 전부) 를 0.02 m 띄워 그립니다. 바닥 면과 같은 높이의 면이 깜빡이는 것 (Z-fighting) 을 막기 위한 표시 전용 보정이며 Layout Json 의 Pz 는 그대로입니다 (`SceneObject.ViewLift`).

### 면 그림 (출력 종류에 맞춤)

3D 화면에서 상자 모양 물체는 모양은 그대로 두고, 면에 그림 (텍스처) 을 붙여 출력될 모양과 비슷하게 보이게 합니다 (표시 전용, Layout Json 출력은 그대로).
삼각형 수는 거의 늘지 않으므로 큰 도면에서도 가볍습니다.
어떤 그림을 붙일지는 **출력 탭의 종류** (아래 줄의 종류 포함) 로 정하며, 종류를 바꾸면 3D 화면도 바로 바뀝니다.
줄에서 **모델** 을 지정했고 그 모델에 정해진 그림이 있으면 그 그림을 씁니다: WORKER·MACHINE·RACK·TRUCK·BOX 기본 모델 → 작업자·설비·랙·차량·상자 그림, `modelLooks` 의 모델 (차량 `A/05/WINCAR_01_0` → 차량 그림).
상자 모양은 그대로이므로 크기는 도면의 크기입니다 (예: 0.3 m 사각을 WORKER 로 하면 가는 상자에 작업자 그림. 출력은 사람 크기 모델 Q = 1).

| 출력 종류 | 그림 | 정면 | 옆면 | 뒷면 | 윗면 |
|---|---|---|---|---|---|
| MACHINE | `machine` (설비) | 큰 판 + 미닫이 문 (정사각 창) + 조작반 + 기둥 | 흰 외장 + 작은 창 + 서랍장 | 어두운 기계부 (주름 덮개) + 높은 판 (세로 창) | 열린 안쪽: 작업대·기둥·주축 |
| RACK (랙·키팅) | `rack` | 기둥 + 주황 보 + 짐 4단 | 끝 틀 (기둥 + 사선 가새) | 정면과 같음 | 짐 윗면 |
| TRUCK (차량·지게차·AGV) | `vehicle` | 마스트 + 포크 | 차체 + 창 + 바퀴 | 균형추 + 뒷등 | 지붕 (보호 틀) |
| WORKER | `worker` | 사람 정면 | 사람 옆모습 (왼쪽·오른쪽이 다름) | 사람 뒷모습 | 안전모 + 어깨 |
| BOX | `box` | 요소 색 + 어두운 모서리 (출력 색 Cr/Cg/Cb 와 같은 색) | 같음 | 같음 | 같음 |
| 그 밖 (WALL·DOOR·FLOOR·CONVEYOR·출력 안 함) | 없음 | 단색 | | | |

- 랙·차량은 규칙 파일 카테고리의 `"look": "rack"` / `"vehicle"` 이 있으면 MACHINE 이라도 제 그림을 씀. 그 밖의 `look` 값은 지금은 쓰지 않음 (그림은 출력 종류로 정함).
- 원통 (수목 등)·선 모양 물체에는 그림을 붙이지 않음.

- 어느 면이 정면인지: 가장 긴 변 = 정면, 그 반대쪽 = 뒷면, 나머지 = 옆면 (차량은 짧은 변이 정면·뒷면). 도면에서 앞뒤 방향은 알 수 없으므로 정면·뒷면이 바뀌어 보일 수 있음.
  작업자는 블록 방향 그대로 (블록의 아래쪽 = 정면) 이고, 작업자 그림은 요소 색을 거의 곱하지 않음 (사진 색 그대로).
- 각 면에는 그림 1장을 면 크기에 맞춰 늘려 붙임 (반복하지 않음). 윗면도 1장.

- 그림에는 요소 색을 살짝 곱해서 씀 (요소마다 색감이 조금 다름). 상자는 요소 색을 그대로 곱함.
- 모두 단색 상자로 되돌리려면 `global` 의 `"lookTextures": false`.
- 그림은 `UnityApp/Assets/StreamingAssets/Textures/{look}.png` (2560×512 = 512×512 칸 5개: 정면 | 옆면 | 뒷면 | 윗면 | 옆면 2, 윗면 그림의 위쪽 = 뒤. 옆면 2 = 반대쪽 옆면으로 작업자만 다른 그림, `box.png` 는 흰 바탕 + 어두운 모서리). 바꾸려면 같은 배치로 그린 PNG 로 교체하거나 `python Tools/make_textures.py` (Pillow + numpy) 를 고쳐서 다시 만듦.
  작업자 그림은 `Tools/texture_src/worker_*.png` (받은 4방향 화면) 에서 사람만 오려 만듦.

## 라이선스·상표

- 이 프로그램 (Layout Converter) 은 **무료 배포 프로그램 (프리웨어)** 이며 소스 코드는 공개하지 않습니다. 사용 조건은 `LICENSE.txt`:
  무료 사용 (업무용 포함)·고치지 않은 배포본의 무료 재배포는 가능, 판매·대여·유료 서비스 제공·개조·역컴파일은 금지, 무보증·책임 제한.
  `DxfRules.json` 등 사용자가 고쳐 쓰도록 만든 설정 파일은 고쳐도 됨. 배포할 때는 `LICENSE.txt` 와 `THIRD-PARTY-NOTICES.txt` 를 함께 넣습니다 (빌드·배포 폴더에 자동 복사).
  배포 패키지에는 실행 파일만 넣고 소스 (이 저장소) 는 넣지 않습니다.
- 사용하는 라이브러리는 모두 MIT 라이선스입니다: ACadSharp 3.8.30 (DXF·DWG 읽기), HelixToolkit.Wpf 2.27.3 (WPF 3D), three.js r170 (Web 3D), .NET 런타임·ASP.NET Core.
  저작권 표시와 라이선스 전문은 `THIRD-PARTY-NOTICES.txt` 에 있고, 빌드·배포 폴더에 자동으로 복사되며 앱의 "사용설명서" (제3자 소프트웨어 고지) 에서 볼 수 있습니다. 배포할 때 이 파일을 빼지 마세요.
  라이브러리를 추가·갱신하면 이 파일도 고칩니다.
- DWG·DXF 는 Autodesk 가 자사 형식에 대해 상표를 주장하는 이름입니다. 이 앱은 Autodesk 와 관계가 없고, 이 이름은 읽을 수 있는 파일 형식을 설명할 때만 씁니다 (제품 이름에는 넣지 않음).
  DWG 읽기는 ACadSharp (자체 구현) 로 하며 Autodesk RealDWG·ODA SDK·LibreDWG (GPL) 는 쓰지 않습니다. DWG 파일을 쓰지 않고, "TrustedDWG" 표시도 쓰지 않습니다.

## 샘플 도면 검증 결과 (Core 만, CLI 로 확인)

| 도면 | 영역 검출 | 주요 인식 |
|---|---|---|
| 1103_Layout_R7 | 도면 틀 3개 → 1F 의 안 3개 (선택식) | 랙, 도로 (위쪽 긴 고리 = 두 줄 고리, 폭 15m), 경계선 (A-SITE-BOND), 벽, 기둥, 크레인, 차량 |
| 동우일렉트릭 평면도 | 1F / 2F 자동 인식 | 벽 (대부분 자동 추정), 문 (블록 + 형상), 기둥·계단·설비 (형상), 위생기구, 책상 |
| M.dxf | 2개 영역 (층 문자 없음 → 입력) | 벽, 기둥, 설비, 수목, 주차장, 문, 창, 계단 |
| 설비배치도 26년 | 2개 영역 모두 1F → 안으로 선택 | 경계선, 도로, 벽 (자동 추정), 설비·계단 (형상) |
| 초고압 TAPING | 1개 영역 | 선으로 그린 설비 (선 덩어리) |

## 알려진 제한

- 층 자동 맞춤·점 맞춤은 90도 단위 회전만 찾습니다 (비스듬히 돌린 층은 안 됨). 위·아래층의 벽·기둥이 거의 겹치지 않으면 왼쪽 아래 맞춤이 되므로 점 맞춤 또는 회전·위치 보정으로 맞추세요.
- 여닫이문 블록은 문 방향을 알 수 없어 블록 아래 변에 얇은 판으로 두고, 0.5 m 안에 벽이 있으면 벽에 맞춥니다 (위 "문 맞춤"). 벽이 없으면 블록 아래 변 그대로입니다.
- 블록의 크기는 호 (arc) 를 실제로 그려진 부분만으로 잽니다 (예전에는 원 전체로 잡아 여닫이 문·호로 그린 나무 기호가 약 2배로 커졌음).
- 소화기·의자는 전용 블록이나 문자가 없는 도면에서는 인식할 수 없습니다 (규칙 추가로 대응).
- 벽 자동 추정은 설비의 잔선을 벽으로 잘못 검출할 수 있습니다 ("벽 (자동 추정)" 을 숨기거나 내보내기에서 해제 가능).
- 형상 판별은 추정입니다. 나란히 붙은 상자 두 개 사이 틈은 벽과 구별되지 않을 때가 있고, 설비가 벽에 맞닿아 그려져 있으면 설비로 판별되지 않을 수 있습니다. 필요 없으면 "설비 (형상 추정)" 을 숨기거나 `shapeAuto` 에서 끄세요.
- 기계 상세도 (레이아웃이 아닌 도면) 는 형상 판별·벽 자동 추정이 많이 틀립니다.
- ACadSharp 는 문자 코드 변환에 `System.Text.Encoding.CodePages` 를 사용합니다. Unity 에서 관련 오류가 나면 NuGet 의 `System.Text.Encoding.CodePages` (netstandard2.0) 를 `Assets/Plugins` 에 추가하세요.

## CLI 검증

```bash
cd Tools/DxfSceneCli
dotnet run -c Release -- ../../UnityApp/Assets/StreamingAssets/DxfRules.json <도면.dxf> [출력.json] [영역번호,…]
# Layout Json 도 출력하려면 환경 변수 LAYOUT=<경로> 지정 (ONELINE=0 이면 여러 행 형식)
# 선택 영역의 원본 도형을 장면 좌표 (m) 로 출력하려면 RAW=<경로> (인식 결과와 겹쳐 보기용)
# 큰 도형의 고립 판정 과정 (주위 벽 수, 제외/유지) 을 보려면 ISO=1
```
