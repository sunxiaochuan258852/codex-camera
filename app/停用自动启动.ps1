chcp 65001 > $null
[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new()
$ErrorActionPreference = 'Stop'
$taskName = 'CodexCamera-AutoStart'
$cameraExe = Join-Path $PSScriptRoot 'CodexCamera.exe'
$existing = Get-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue
if ($existing) {
    if ($existing.Actions.Execute -ne $cameraExe -or $existing.Actions.Arguments -ne '--watch') { throw '同名任务不属于本目录，未修改。' }
    Stop-ScheduledTask -TaskName $taskName
    Unregister-ScheduledTask -TaskName $taskName -Confirm:$false
}
# 只结束本目录创建的相机及启动器，不影响 Codex。
Get-CimInstance Win32_Process -Filter "Name='CodexCamera.exe'" | Where-Object { $_.ExecutablePath -eq $cameraExe } | ForEach-Object { Stop-Process -Id $_.ProcessId -ErrorAction SilentlyContinue }
Write-Output '已停用自动启动并关闭小相机；需要时仍可手动双击 CodexCamera.exe。'
