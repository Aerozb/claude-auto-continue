# Claude 自动继续助手

Windows 上的 Claude Code 自动继续工具：当前一轮停下后，向选中的原生 `claude.exe` 控制台发送“继续”或自定义文字，可同时管理多个会话。

## 上手

需要 Windows 10/11、.NET Framework 4.8、Windows PowerShell 5.1。助手与 Claude 使用相同权限级别；不需要 Node.js、Python 或 NuGet。

从 [Releases](https://github.com/Aerozb/claude-auto-continue/releases/latest) 下载 `AutoContinue-Windows-v2.3.0.zip`，完整解压后双击根目录的 `AutoContinue.exe`。保留同级 `app/` 文件夹，不要只复制一个 EXE，也不要直接在压缩包内运行。

点击“刷新”，勾选会话，设置内容、等待时间和次数上限，再点击“开始运行”。按 **Ctrl+Alt+Q** 或点击“暂停运行”停止后续发送。

首次启动默认暂停；再次打开只显示已有助手。关闭窗口默认留在托盘，完全退出使用托盘右键菜单。设置与日志保存在 `%LOCALAPPDATA%\AutoContinue\`；登录启动为可选设置，移动目录后需重新设置。

## 从源码构建

下载源码的使用者可在项目根目录运行以下命令，编译并执行隔离回归测试；可执行软件压缩包无需构建：

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File ".\workspace\scripts\build.ps1" -Test
```

构建完成后双击根目录 `AutoContinue.exe`。构建脚本与开发文档仅在源码仓库中提供。

## 使用限制

- 只能判断当前一轮是否停下，不能判断整个任务是否完成。
- 默认保留输入草稿。“强制覆盖发送”可能取消或清空当前输入，应按需要明确开启。
- 暂停不会撤回消息，已入队的按键仍可能被 Claude 接收。
- 单会话模式可读取本机 Claude JSONL 判断活动；多会话模式各自读取控制台状态。会话记录不会随仓库分发。
- Windows Terminal、WSL、新版 Claude 界面布局、多 DPI 环境需单独验证。

开发与测试入口见 [AGENTS.md](AGENTS.md)。Lucide 图标许可见 [第三方声明](app/THIRD-PARTY-NOTICES.txt)，本项目未另行指定开源许可证。
