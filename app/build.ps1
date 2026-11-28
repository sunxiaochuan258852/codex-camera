chcp 65001 > $null
[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new()
$ErrorActionPreference = 'Stop'
# 使用系统自带编译器，不下载依赖。
$frameworkDir = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$compileArgs = @('/nologo', '/target:winexe', '/platform:x64', '/optimize+', '/codepage:65001',
    ('/out:' + (Join-Path $PSScriptRoot 'CodexCamera.exe')),
    ('/win32manifest:' + (Join-Path $PSScriptRoot 'app.manifest')),
    '/reference:System.dll', '/reference:System.Core.dll', '/reference:System.Drawing.dll', '/reference:System.Windows.Forms.dll',
    ('/reference:' + (Join-Path $frameworkDir 'WPF\UIAutomationClient.dll')),
    ('/reference:' + (Join-Path $frameworkDir 'WPF\UIAutomationTypes.dll')),
    ('/reference:' + (Join-Path $frameworkDir 'WPF\WindowsBase.dll')),
    (Join-Path $PSScriptRoot 'CodexCamera.cs'),
    (Join-Path $PSScriptRoot 'AutoStart.cs'))
& (Join-Path $frameworkDir 'csc.exe') @compileArgs
if ($LASTEXITCODE -ne 0) { throw '编译失败' }
Write-Output (Join-Path $PSScriptRoot 'CodexCamera.exe')
