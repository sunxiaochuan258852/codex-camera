# Codex 小相机

在 Windows 版 Codex 或 dot 的输入栏旁显示截图按钮。点击按钮、拖动框选，松开后图片会粘贴到刚才的聊天草稿里，发送由用户确认。

## 使用

1. 打开 Codex 或 dot 聊天，然后运行 `app/CodexCamera.exe`。
2. 点击小相机并框选屏幕。按 Esc 或鼠标右键可取消。切换聊天后，程序会重新核对粘贴目标。
3. 拖动小相机可以调整位置。右键菜单可恢复默认位置。两种界面分别保存位置。

需要随 Windows 登录并跟随 Codex 启动时，运行 `app/启用自动启动.ps1`。要关闭此功能，运行 `app/停用自动启动.ps1`。

## 截图与本地记录

小相机在本机完成截图和粘贴。选区会进入 Windows 剪贴板并交给目标聊天应用，附件何时上传取决于目标应用的处理方式。用户在草稿中确认是否发送消息。剪贴板历史与同步由 Windows 设置管理。

粘贴失败时，选区可能保存在 `work/recovery/`。诊断和运行日志位于 `work/`，可能记录窗口位置、进程标识、图片尺寸和错误信息。按钮位置记录位于 `app/` 下的 `camera-position.txt` 或 `dot-camera-position.txt`。这些运行产物已列入 Git 忽略规则。

## 构建与自测

使用 64 位 Windows 的 .NET Framework 4.x 编译器。在仓库根目录打开 PowerShell 并运行以下命令。

```powershell
.\app\build.ps1
Start-Process -FilePath .\app\CodexCamera.exe -ArgumentList '--self-test' -Wait
Get-Content -LiteralPath .\work\self-test.txt -Encoding UTF8
```

自测使用合成图形验证框选、裁剪及按钮定位。
