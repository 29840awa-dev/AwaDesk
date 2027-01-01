param(
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Release",
    [switch]$SkipFrontend,
    [switch]$Publish
)

$ErrorActionPreference = "Stop"
$Root = Split-Path -Parent $MyInvocation.MyCommand.Path
$FrontendDir = Join-Path $Root "frontend"
$HostDir = Join-Path $Root "host"
$HostProj = Join-Path $HostDir "AwaDesk.csproj"

Write-Host "==========================================" -ForegroundColor Cyan
Write-Host "  AwaDesk 一键构建 ($Configuration)" -ForegroundColor Cyan
Write-Host "==========================================" -ForegroundColor Cyan

if (-not $SkipFrontend) {
    Write-Host "`n[1/2] 正在检查 TypeScript 类型并构建前端 (React + Vite -> host/wwwroot)..." -ForegroundColor Yellow
    Push-Location $FrontendDir
    try {
        npx tsc --noEmit
        if ($LASTEXITCODE -ne 0) {
            throw "前端 TypeScript 类型检查失败 (exit code: $LASTEXITCODE)"
        }

        npm run build
        if ($LASTEXITCODE -ne 0) {
            throw "前端 Vite 构建失败 (exit code: $LASTEXITCODE)"
        }
    }
    finally {
        Pop-Location
    }
}

Write-Host "`n[2/2] 正在构建 C# (.NET 10) 原生宿主..." -ForegroundColor Yellow
if ($Publish) {
    $PublishDir = Join-Path $Root "dist\AwaDesk"
    dotnet publish $HostProj -c $Configuration -o $PublishDir --no-restore
    if ($LASTEXITCODE -ne 0) {
        throw "宿主发布失败 (exit code: $LASTEXITCODE)"
    }
    Write-Host "`n构建完成！发布目录：$PublishDir" -ForegroundColor Green
}
else {
    dotnet build $HostProj -c $Configuration --no-restore
    if ($LASTEXITCODE -ne 0) {
        throw "宿主编译失败 (exit code: $LASTEXITCODE)"
    }
    $OutExe = Join-Path $HostDir "bin\$Configuration\net10.0-windows10.0.19041.0\AwaDesk.exe"
    Write-Host "`n构建完成！可执行文件：$OutExe" -ForegroundColor Green
}