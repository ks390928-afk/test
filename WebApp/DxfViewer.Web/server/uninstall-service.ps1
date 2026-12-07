# Layout Converter (Web) Windows 서비스 제거 (배포 폴더는 그대로 둠)
#
# 사용법 (관리자 PowerShell 에서):
#   powershell -ExecutionPolicy Bypass -File .\uninstall-service.ps1
param(
    [string]$Name = "LayoutConverterWeb"
)
$ErrorActionPreference = "Stop"

$me = [Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()
if (-not $me.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Host "관리자 권한으로 PowerShell 을 열어 다시 실행하세요" -ForegroundColor Red
    exit 1
}

$svc = Get-Service -Name $Name -ErrorAction SilentlyContinue
if ($svc) {
    if ($svc.Status -ne "Stopped") { Stop-Service -Name $Name -Force }
    sc.exe delete $Name | Out-Null
    Write-Host "서비스 '$Name' 을 제거했습니다"
} else {
    Write-Host "서비스 '$Name' 이 등록되어 있지 않습니다"
}
# 이름 바꾸기 전 서비스 (DxfViewerWeb) 가 남아 있으면 함께 제거
$prev = Get-Service -Name "DxfViewerWeb" -ErrorAction SilentlyContinue
if ($prev -and $Name -ne "DxfViewerWeb") {
    if ($prev.Status -ne "Stopped") { Stop-Service -Name "DxfViewerWeb" -Force }
    sc.exe delete "DxfViewerWeb" | Out-Null
    Write-Host "이전 이름의 서비스 'DxfViewerWeb' 도 제거했습니다"
}

# 설치 때 만든 방화벽 규칙 제거
Get-NetFirewallRule -DisplayName "$Name TCP *" -ErrorAction SilentlyContinue | Remove-NetFirewallRule
Get-NetFirewallRule -DisplayName "DxfViewerWeb TCP *" -ErrorAction SilentlyContinue | Remove-NetFirewallRule
