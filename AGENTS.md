# Claude 自动继续助手维护约定

独立 Windows 桌面项目，C# 5 / .NET Framework 4.8 / WinForms，系统 `csc.exe` 构建，无 csproj 或 NuGet 依赖。沟通与新文档使用中文，用户入口见 README.md。

## 目录与阅读入口

- `workspace/src/`：当前源码，`launcher/` 为根启动器；固定图标在 `workspace/assets/`。
- `workspace/scripts/build.ps1`：构建、隔离回归和可选 ZIP 打包；`app/THIRD-PARTY-NOTICES.txt` 保留完整第三方版权。
- `workspace/tests/GUIDE.md`：测试入口与覆盖；`workspace/docs/development/` 包含运行结构、输入协议、helper 协议及图标维护。
- 改 GUI/调度先读 runtime-contracts.md，改输入先读 input-protocol.md 和 helper-protocol.md，改资源先读 icon-maintenance.md。

## 隐私与配置

- 不提交任何真实设置、日志、JSONL 会话、屏幕截图、个人路径、账号令牌、私钥、浏览器资料或真实验收记录。测试仅用虚构数据和独立临时目录。
- 路径从脚本位置、环境变量或系统 API 推导；必要配置保存在本机 `%LOCALAPPDATA%/AutoContinue/`，不写进源码默认值。
- `.gitignore` 排除 EXE、构建/缓存/测试产物；不复制历史二进制。第三方图标的来源、许可证和哈希必须保留，不为项目擅自添加许可证。
- PowerShell 兼容 5.1，含中文脚本保存 UTF-8 BOM；现有 CMD 保留编码与 CRLF。

## 核心约束

- 正常打开默认暂停；仅明确 `--start/--toggle` 开始。重复普通打开不改变运行状态，单实例隔离到机器、用户和 Windows 会话。
- 目标以 PID + 创建时间识别，各自计时、计数、冷却、取消与 helper；输入前复核身份、忙碌、队列和取消，读取失败不算空闲。
- 默认保留任何草稿；普通替换与强制覆盖均须明确开启。文字和回车分阶段，送达未确定时接续核验，不重复发送整段。
- 暂停阻止后续输入；已入队事件可能被消费。`sent` 不能代替完整消息和模型回复证据。
- 自动工作不激活窗口，只有用户点“显示窗口”才请求前台。日志不记录草稿、全屏、会话正文或原始请求。

## 构建、验证与清理

在项目根运行：

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File ".\workspace\scripts\build.ps1" -NoPublish -Test
```

仅在 `%TEMP%` 独立目录构建并运行模拟输入、隔离设置、私有 helper 和发布事务回归，不启动产品 GUI、不操作真实 Claude。`-Test` 去掉 `-NoPublish` 后生成根启动器和 app 程序；`-Package` 隐含测试并生成 ZIP，与 `-NoPublish` 互斥。

真实 Claude、原生控制台输入、桌面显示、多 DPI 和双机验证均为单独范围；未经明确授权不运行，不能把隔离回归当成这些范围已通过。原生 fixture 的方法见测试指南。

清理仅针对本轮创建且核验归属的临时目录和进程，在 finally 中收尾；不关闭既有窗口，不更改自启，不清理用户配置。发布写入失败保留恢复备份并报告；不要批量删除 `%TEMP%` 或 `%LOCALAPPDATA%`。报告实际测试和未测边界。
