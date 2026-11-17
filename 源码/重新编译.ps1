[CmdletBinding()]
param(
    [string]$OutputDirectory = (Split-Path -Parent $PSScriptRoot),
    [switch]$Offline
)
$ErrorActionPreference = 'Stop'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { throw '请先安装 .NET 8 或更高版本的 SDK。' }
$project = Join-Path $PSScriptRoot 'CacheCleaner.csproj'
$destinationFolder = [IO.Path]::GetFullPath($OutputDirectory)
$publishArguments = @('publish', $project, '-c', 'Release', '-r', 'win-x64', '-p:SelfContained=false', '-p:PublishSelfContained=false', '-p:PublishSingleFile=true', '-p:NuGetAudit=false', '--ignore-failed-sources', '-o', $destinationFolder)
if ($Offline) {
    $offlineFolder = Join-Path $PSScriptRoot 'offline-packages'
    New-Item -ItemType Directory -Path $offlineFolder -Force | Out-Null
    $publishArguments += @('--source', $offlineFolder)
}
& dotnet @publishArguments
if ($LASTEXITCODE -ne 0) { throw '编译未成功。首次编译需要联网还原 SDK 构建依赖；发布目录中的程序也需要先退出。' }
Write-Host ('v1.1 编译完成：' + (Join-Path $destinationFolder 'C盘缓存清理器.exe'))
