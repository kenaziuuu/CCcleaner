[CmdletBinding()]
param(
    [string]$OutputDirectory,
    [switch]$Legacy,
    [switch]$Offline
)
$ErrorActionPreference = 'Stop'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { throw '请先安装 .NET 10 SDK。' }
$project = Join-Path $PSScriptRoot 'CacheCleaner.csproj'
$repository = Split-Path -Parent $PSScriptRoot
$target = if ($Legacy) { 'net48' } else { 'net10.0-windows' }
if (-not $OutputDirectory) {
    $OutputDirectory = if ($Legacy) { Join-Path $repository 'artifacts\legacy' } else { $repository }
}
$destinationFolder = [IO.Path]::GetFullPath($OutputDirectory)
$publishArguments = @('publish', $project, '-c', 'Release', '-f', $target, "-p:TargetFrameworks=$target", '-o', $destinationFolder)
if (-not $Legacy) {
    $publishArguments += @('-r', 'win-x64', '--self-contained', 'true', '-p:PublishSingleFile=true', '-p:IncludeNativeLibrariesForSelfExtract=true', '-p:EnableCompressionInSingleFile=true')
}
if ($Offline) {
    $offlineFolder = Join-Path $PSScriptRoot 'offline-packages'
    New-Item -ItemType Directory -Path $offlineFolder -Force | Out-Null
    $publishArguments += @('--source', $offlineFolder, '-p:NuGetAudit=false')
}
& dotnet @publishArguments
if ($LASTEXITCODE -ne 0) { throw '编译未成功。首次编译需要联网还原 SDK 构建依赖；发布目录中的程序也需要先退出。' }
Write-Host ('编译完成：' + (Join-Path $destinationFolder 'C盘缓存清理器.exe'))
