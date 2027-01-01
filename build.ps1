param(
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Release",
    [switch]$SkipFrontend,
    [switch]$Publish,
    [switch]$Installer
)

$ErrorActionPreference = "Stop"
$Root = Split-Path -Parent $MyInvocation.MyCommand.Path
$FrontendDir = Join-Path $Root "frontend"
$HostDir = Join-Path $Root "host"
$HostProj = Join-Path $HostDir "AwaDesk.csproj"

if ($Installer) {
    if ($SkipFrontend -or $Publish -or $Configuration -ne "Release") {
        throw "-Installer 仅用于完整 Release 构建，请单独使用。"
    }
    $Iscc = (Get-Command ISCC.exe -CommandType Application -ErrorAction Stop).Source
}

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
if ($Installer) {
    $Version = "1.00"
    $Name = "AwaDesk-v$Version-win-x64-Setup"
    $DistDir = Join-Path $Root "dist"
    # 只打包本次发布的文件，避免带入旧版前端资源或其他构建产物。
    $Stage = Join-Path $DistDir ("staging-" + [guid]::NewGuid())
    try {
        dotnet publish $HostProj -c Release -r win-x64 --self-contained true -p:DebugType=None -o $Stage
        if ($LASTEXITCODE -ne 0) { throw "宿主发布失败 (exit code: $LASTEXITCODE)" }

        & $Iscc /Q "/DAppVersion=$Version" "/DPublishDir=$Stage" "/O$DistDir" "/F$Name" (Join-Path $Root "installer\AwaDesk.iss")
        if ($LASTEXITCODE -ne 0) { throw "安装包构建失败 (exit code: $LASTEXITCODE)" }

        $Setup = Join-Path $DistDir "$Name.exe"
        $Hash = (Get-FileHash -LiteralPath $Setup -Algorithm SHA256).Hash
        "$Hash  $Name.exe" | Set-Content -LiteralPath "$Setup.sha256" -Encoding ascii
        Write-Host "安装包：$Setup（校验文件：$Setup.sha256）" -ForegroundColor Green
    } finally {
        if (Test-Path -LiteralPath $Stage) { Remove-Item -LiteralPath $Stage -Recurse -Force }
    }
} elseif ($Publish) {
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
