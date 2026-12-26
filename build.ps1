<#
.SYNOPSIS
    构建「陶瓦联机」桌面客户端并打包为单个 EXE。

.DESCRIPTION
    产物：dist\陶瓦联机.exe（内含未经修改的 Terracotta 0.4.2 核心与运行依赖）。
    构建仅需要 .NET SDK（任意较新版本，用于编译 net48 目标）；
    运行程序本身只需要 Windows 10 1903+ / Windows 11 自带的 .NET Framework 4.8。

.EXAMPLE
    pwsh -File build.ps1
    pwsh -File build.ps1 -Dotnet "C:\Program Files\dotnet\dotnet.exe"
#>
param(
    [string]$Dotnet = "",
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$proj = Join-Path $root "src\TerracottaClient\TerracottaClient.csproj"
$binDir = Join-Path $root "src\TerracottaClient\bin\$Configuration"
$dist = Join-Path $root "dist"

if (-not $Dotnet) { $Dotnet = "dotnet" }

Write-Host "==> 构建 $proj ($Configuration)" -ForegroundColor Cyan
& $Dotnet build $proj -c $Configuration
if ($LASTEXITCODE -ne 0) { throw "构建失败（退出码 $LASTEXITCODE）" }

$built = Join-Path $binDir "TerracottaClient.exe"
if (-not (Test-Path $built)) { throw "未找到构建产物：$built" }

New-Item -ItemType Directory -Force -Path $dist | Out-Null
$target = Join-Path $dist "陶瓦联机.exe"
Copy-Item $built $target -Force

# 单文件交付：运行库配置不是必需的（默认即 .NET Framework 4.x）
Get-ChildItem $dist -Filter "*.config" -ErrorAction SilentlyContinue | Remove-Item -Force

Write-Host "==> 完成" -ForegroundColor Green
Get-ChildItem $dist | Select-Object Name, @{N="大小";E={"{0:N2} MB" -f ($_.Length / 1MB)}} | Format-Table -AutoSize
Write-Host "产物：$target"
