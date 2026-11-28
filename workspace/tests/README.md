# 测试说明

这里保存 Claude 自动继续助手的测试代码，覆盖界面、会话判断、自动输入和发布流程。

## 常用命令

在项目根目录运行：

```powershell
# 编译并测试，保留现有程序
powershell.exe -NoProfile -ExecutionPolicy Bypass -File ".\workspace\scripts\build.ps1" -NoPublish -Test

# 使用已有程序，验证真实 Windows 控制台读写
powershell.exe -NoProfile -ExecutionPolicy Bypass -File ".\workspace\tests\run-console-fixture.ps1" -UseBuiltApp
```

测试使用独立配置和自建控制台，不向你的真实 Claude 会话发送内容。控制台测试前先退出普通助手窗口，避免它发现测试会话。

完整命令、覆盖范围和桌面验收清单见 [测试维护指南](GUIDE.md)。真实 Claude 发送测试需要另行明确授权。
