chcp 65001 > $null
[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new()
$ErrorActionPreference = 'Stop'
$taskName = 'CodexCamera-AutoStart'
$cameraExe = Join-Path $PSScriptRoot 'CodexCamera.exe'
if (-not (Test-Path -LiteralPath $cameraExe)) { throw '找不到 CodexCamera.exe，请先编译。' }
$userName = [System.Security.Principal.WindowsIdentity]::GetCurrent().Name
# 由任务计划程序独立启动，避免跟随 Codex 的子进程一起结束。
$action = New-ScheduledTaskAction -Execute $cameraExe -Argument '--watch' -WorkingDirectory $PSScriptRoot
$trigger = New-ScheduledTaskTrigger -AtLogOn -User $userName
$principal = New-ScheduledTaskPrincipal -UserId $userName -LogonType Interactive -RunLevel Limited
$settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit ([TimeSpan]::Zero) -MultipleInstances IgnoreNew -RestartCount 3 -RestartInterval (New-TimeSpan -Minutes 1) -StartWhenAvailable
$description = '当前用户登录后检测 Codex 窗口，自动启动截图按钮；不改动 Codex 程序。'
$existing = Get-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue
if ($existing -and ($existing.Actions.Execute -ne $cameraExe -or $existing.Actions.Arguments -ne '--watch')) { throw '同名任务指向其他程序，未覆盖。' }
Register-ScheduledTask -TaskName $taskName -Action $action -Trigger $trigger -Principal $principal -Settings $settings -Description $description -Force | Out-Null
Start-ScheduledTask -TaskName $taskName
Write-Output '已启用：Windows 登录后自动运行，Codex 打开时自动显示小相机。'
