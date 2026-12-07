# 서버 기에 복사할 배포 폴더 만들기 (개발 PC 에서 실행)
#
# 사용법 (저장소 폴더에서):
#   powershell -ExecutionPolicy Bypass -File .\WebApp\publish-server.ps1                     # Windows 서버용
#   powershell -ExecutionPolicy Bypass -File .\WebApp\publish-server.ps1 -Runtime linux-x64  # Linux 서버용
# 결과: WebApp\publish\LayoutConverterWeb-<Runtime>\ 폴더와 같은 이름의 .zip (Linux 용은 .tar.gz)
#   .NET 이 설치되지 않은 서버에서도 실행되도록 런타임을 포함 (self-contained, 약 100MB)
param(
    [string]$Runtime = "win-x64"
)
$ErrorActionPreference = "Stop"

$proj = Join-Path $PSScriptRoot "DxfViewer.Web\DxfViewer.Web.csproj"
$out = Join-Path $PSScriptRoot "publish\LayoutConverterWeb-$Runtime"
if (Test-Path $out) { Remove-Item $out -Recurse -Force }

dotnet publish $proj -c Release -r $Runtime --self-contained true -o $out -p:DebugType=none
if ($LASTEXITCODE -ne 0) { Write-Host "빌드 실패" -ForegroundColor Red; exit 1 }

if ($Runtime -like "linux*") {
    # Linux 용은 tar.gz (Windows PowerShell 의 zip 은 경로 구분자가 \ 라 Linux 에서 폴더가 깨짐)
    $zip = "$out.tar.gz"
    if (Test-Path $zip) { Remove-Item $zip -Force }
    tar -czf $zip -C $out .
    if ($LASTEXITCODE -ne 0) { Write-Host "tar.gz 만들기 실패" -ForegroundColor Red; exit 1 }
} else {
    $zip = "$out.zip"
    if (Test-Path $zip) { Remove-Item $zip -Force }
    Compress-Archive -Path "$out\*" -DestinationPath $zip
}

Write-Host ""
Write-Host "배포 폴더: $out" -ForegroundColor Green
Write-Host "압축 파일: $zip ($([math]::Round((Get-Item $zip).Length / 1MB)) MB)"
if ($Runtime -like "linux*") {
    Write-Host "Linux 서버에 복사해서: mkdir layoutconverter && tar -xzf LayoutConverterWeb-$Runtime.tar.gz -C layoutconverter && cd layoutconverter && sudo bash install-service.sh"
} else {
    Write-Host "이 폴더 (또는 zip 을 푼 것) 를 서버 기에 복사하세요. Windows 서버는 그 안의 install-service.ps1 로 서비스 등록"
}
