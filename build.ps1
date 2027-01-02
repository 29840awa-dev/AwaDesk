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

function Find-Iscc {
    $cmd = Get-Command ISCC.exe -CommandType Application -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }

    $candidates = @(
        "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
        "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
        "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
    )
    foreach ($p in $candidates) {
        if ($p -and (Test-Path -LiteralPath $p)) {
            return $p
        }
    }
    return $null
}

function Get-ProjectVersionInfo([string]$ProjPath) {
    [xml]$xml = Get-Content -LiteralPath $ProjPath -Encoding UTF8
    $ver = $null
    $fileVer = $null
    foreach ($pg in $xml.Project.PropertyGroup) {
        if ($pg.Version -and -not $ver) { $ver = "$($pg.Version)".Trim() }
        if ($pg.FileVersion -and -not $fileVer) { $fileVer = "$($pg.FileVersion)".Trim() }
    }
    if (-not $ver) { $ver = "1.0.0" }
    if (-not $fileVer) {
        $parts = $ver.Split('.')
        while ($parts.Count -lt 4) { $parts += "0" }
        $fileVer = ($parts[0..3] -join '.')
    }
    return @{ Version = $ver; FileVersion = $fileVer }
}

if ($Installer) {
    if ($Publish -or $Configuration -ne "Release") {
        throw "-Installer 仅用于 Release 构建，请勿与 -Publish 或 -Configuration Debug 同时使用。"
    }
    $Iscc = Find-Iscc
    if (-not $Iscc) {
        throw "未找到 Inno Setup 6 编译器 (ISCC.exe)。请安装 Inno Setup 6 或将 ISCC.exe 所在目录加入 PATH。"
    }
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
    $verInfo = Get-ProjectVersionInfo $HostProj
    $Version = $verInfo.Version
    $FileVersion = $verInfo.FileVersion
    $Name = "AwaDesk-v$Version-win-x64-Setup"
    $DistDir = Join-Path $Root "dist"
    New-Item -ItemType Directory -Path $DistDir -Force | Out-Null

    # 独立暂存目录，避免混入旧版构建产物
    $Stage = Join-Path $DistDir ("staging-" + [guid]::NewGuid().ToString("N"))
    try {
        Write-Host "正在发布自包含 Windows x64 宿主 (v$Version)..." -ForegroundColor Yellow
        dotnet publish $HostProj -c Release -r win-x64 --self-contained true -p:DebugType=None -o $Stage
        if ($LASTEXITCODE -ne 0) {
            throw "自包含宿主发布失败 (exit code: $LASTEXITCODE)"
        }

        Write-Host "正在调用 Inno Setup 打包安装包 ($Name.exe)..." -ForegroundColor Yellow
        & $Iscc /Q "/DAppVersion=$Version" "/DAppFileVersion=$FileVersion" "/DPublishDir=$Stage" "/O$DistDir" "/F$Name" (Join-Path $Root "installer\AwaDesk.iss")
        if ($LASTEXITCODE -ne 0) {
            throw "安装包构建失败 (exit code: $LASTEXITCODE)"
        }

        $Setup = Join-Path $DistDir "$Name.exe"
        $Hash = (Get-FileHash -LiteralPath $Setup -Algorithm SHA256).Hash.ToLowerInvariant()
        "$Hash  $Name.exe" | Set-Content -LiteralPath "$Setup.sha256" -Encoding ascii
        Write-Host "`n构建完成！安装包：$Setup" -ForegroundColor Green
        Write-Host "SHA256 校验文件：$Setup.sha256" -ForegroundColor Green
    }
    finally {
        if (Test-Path -LiteralPath $Stage) {
            Remove-Item -LiteralPath $Stage -Recurse -Force
        }
    }
}
elseif ($Publish) {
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