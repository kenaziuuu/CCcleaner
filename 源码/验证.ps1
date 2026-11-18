[CmdletBinding()]
param([switch]$Offline, [switch]$Legacy)
$ErrorActionPreference = 'Stop'
$repository = Split-Path -Parent $PSScriptRoot
$edition = if ($Legacy) { 'legacy' } else { 'win-x64' }
$testFolder = Join-Path $repository "test-results\$edition"
$buildFolder = Join-Path $testFolder 'app'
New-Item -ItemType Directory -Path $testFolder -Force | Out-Null
& (Join-Path $PSScriptRoot '重新编译.ps1') -OutputDirectory $buildFolder -Offline:$Offline -Legacy:$Legacy
$executable = Join-Path $buildFolder 'C盘缓存清理器.exe'
$report = Join-Path $testFolder '隔离测试结果.json'
$testProcess = Start-Process -FilePath $executable -ArgumentList '--self-test',('"{0}"' -f $report) -WindowStyle Hidden -Wait -PassThru
if ($testProcess.ExitCode -ne 0) { if (Test-Path -LiteralPath $report) { Get-Content -LiteralPath $report -Raw -Encoding UTF8 | Write-Host }; throw '隔离测试失败。' }
$result = Get-Content -LiteralPath $report -Raw -Encoding UTF8 | ConvertFrom-Json
if (-not $result.Passed) { throw '测试报告未通过。' }
Write-Host ('全部通过，共 ' + $result.Count + ' 项。测试仅操作独立沙盒，不清理真实缓存。')
