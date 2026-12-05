# DXF / DWG 3D 뷰어 (Web) Windows 서비스 제거 (배포 폴더는 그대로 둠)
#
# 사용법 (관리자 PowerShell 에서):
#   powershell -ExecutionPolicy Bypass -File .\uninstall-service.ps1
param(
    [string]$Name = "DxfViewerWeb"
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

# 설치 때 만든 방화벽 규칙 제거
Get-NetFirewallRule -DisplayName "DxfViewerWeb TCP *" -ErrorAction SilentlyContinue | Remove-NetFirewallRule
