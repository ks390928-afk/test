# Layout Converter (Web) 를 Windows 서비스로 등록하고 시작
#
# 사용법 (관리자 PowerShell 에서, 이 스크립트가 있는 배포 폴더에서):
#   powershell -ExecutionPolicy Bypass -File .\install-service.ps1             # 포트 5080
#   powershell -ExecutionPolicy Bypass -File .\install-service.ps1 -Port 8080  # 다른 포트
# 다시 실행하면 서비스를 새로 등록 (포트 변경·폴더 이동 후 등). 제거는 uninstall-service.ps1
param(
    [int]$Port = 5080,
    [string]$Name = "LayoutConverterWeb"
)
$ErrorActionPreference = "Stop"

# 관리자 권한 확인
$me = [Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()
if (-not $me.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Host "관리자 권한으로 PowerShell 을 열어 다시 실행하세요" -ForegroundColor Red
    exit 1
}

$dir = $PSScriptRoot
$exe = Join-Path $dir "LayoutConverter.Web.exe"
if (-not (Test-Path $exe)) {
    Write-Host "LayoutConverter.Web.exe 가 없습니다: $exe" -ForegroundColor Red
    exit 1
}

# 이미 등록되어 있으면 멈추고 지움 (이름 바꾸기 전 서비스 DxfViewerWeb 도)
foreach ($n in (@($Name, "DxfViewerWeb") | Select-Object -Unique)) {
    $old = Get-Service -Name $n -ErrorAction SilentlyContinue
    if (-not $old) { continue }
    Write-Host "기존 서비스 $n 을 멈추고 지웁니다"
    if ($old.Status -ne "Stopped") { Stop-Service -Name $n -Force }
    sc.exe delete $n | Out-Null
    for ($i = 0; $i -lt 20 -and (Get-Service -Name $n -ErrorAction SilentlyContinue); $i++) { Start-Sleep -Milliseconds 500 }
}
Get-NetFirewallRule -DisplayName "DxfViewerWeb TCP *" -ErrorAction SilentlyContinue | Remove-NetFirewallRule

# 서비스 등록 (자동 시작, 이 서버의 모든 네트워크 주소에서 접속 허용)
New-Service -Name $Name -DisplayName "Layout Converter (Web)" `
    -Description "도면 (DXF·DWG 읽기 지원) 을 인식해 3D 로 확인하고 Layout JSON 으로 변환하는 Web 서버" `
    -BinaryPathName "`"$exe`" --urls http://0.0.0.0:$Port" -StartupType Automatic | Out-Null

# 실행 계정: LocalService (권한이 적은 내장 계정). 배포 폴더 읽기 권한을 줌 (S-1-5-19 = LocalService)
icacls $dir /grant "*S-1-5-19:(OI)(CI)RX" /T /Q | Out-Null
# 분석 도우미의 기억한 답 (도면별, 모든 사용자 공유): %ProgramData%\LayoutConverter\LearnedRules.json 에 쓸 수 있게
$data = Join-Path $env:ProgramData "LayoutConverter"
New-Item -ItemType Directory -Force -Path $data | Out-Null
icacls $data /grant "*S-1-5-19:(OI)(CI)M" /T /Q | Out-Null
$svc = Get-CimInstance Win32_Service -Filter "Name='$Name'"
$r = Invoke-CimMethod -InputObject $svc -MethodName Change -Arguments @{ StartName = "NT AUTHORITY\LocalService"; StartPassword = "" }
if ($r.ReturnValue -ne 0) { Write-Host "실행 계정을 LocalService 로 바꾸지 못했습니다 (코드 $($r.ReturnValue)). LocalSystem 으로 실행합니다" -ForegroundColor Yellow }

# 비정상 종료 시 1분 후 자동 재시작
sc.exe failure $Name reset= 86400 actions= restart/60000/restart/60000/restart/60000 | Out-Null

# 방화벽: 받는 TCP 포트 허용
$rule = "LayoutConverterWeb TCP $Port"
if (-not (Get-NetFirewallRule -DisplayName $rule -ErrorAction SilentlyContinue)) {
    New-NetFirewallRule -DisplayName $rule -Direction Inbound -Protocol TCP -LocalPort $Port -Action Allow | Out-Null
}

# 시작하고 응답 확인
Start-Service -Name $Name
$ok = $false
for ($i = 0; $i -lt 30 -and -not $ok; $i++) {
    Start-Sleep -Seconds 1
    try { $ok = (Invoke-WebRequest -Uri "http://localhost:$Port/" -UseBasicParsing -TimeoutSec 3).StatusCode -eq 200 } catch { }
}
if (-not $ok) {
    Write-Host "서비스가 응답하지 않습니다. 이벤트 뷰어 > Windows 로그 > 응용 프로그램 에서 원본 '$Name' 의 오류를 확인하세요" -ForegroundColor Red
    exit 1
}

Write-Host ""
Write-Host "설치 완료. 다른 PC 의 브라우저에서 다음 주소를 여세요:" -ForegroundColor Green
Write-Host "  http://$($env:COMPUTERNAME):$Port"
Get-NetIPAddress -AddressFamily IPv4 -ErrorAction SilentlyContinue |
    Where-Object { $_.IPAddress -notlike "127.*" -and $_.IPAddress -notlike "169.254.*" } |
    ForEach-Object { Write-Host "  http://$($_.IPAddress):$Port" }
Write-Host ""
Write-Host "설정: $dir\appsettings.json (동시 처리 수 등), 인식 규칙: $dir\DxfRules.json"
Write-Host "설정을 바꾼 뒤에는 서비스 다시 시작: Restart-Service $Name"
