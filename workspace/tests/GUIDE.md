# 本地回归与实际环境验收

本目录保存固定测试源码、fixture 和入口脚本。本文记录完整测试方法与验收标准，简明入口见 [README.md](README.md)。命令从**项目根**执行；链接相对本目录。源码约定见 [AGENTS.md](../../AGENTS.md)。开发资料见 [文档索引](../docs/README.md)，本仓库不分发真实会话或历史测试证据。

## 完整入口

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File ".\workspace\scripts\build.ps1" -NoPublish -Test
powershell.exe -NoProfile -ExecutionPolicy Bypass -File ".\workspace\scripts\build.ps1" -Test -Package
powershell.exe -NoProfile -ExecutionPolicy Bypass -File ".\workspace\tests\run-console-fixture.ps1" -UseBuiltApp
```

第一条仅在本机 staging 编译和回归，保留生产 EXE 与根启动器；第二条用于正式构建与发布，先正常退出当前机器 GUI，并协调其他机器不同时发布。`-NoPublish` 与 `-Package` 互斥，`-Package` 隐含 `-Test`。编译、测试配置、报告及 ZIP staging 均使用本机 `%TEMP%` 下独立 GUID 目录，finally 中核对归属后清理，不使用共享 `workspace/obj/`；固定图标资产只读。构建和所请求测试成功后才复制正式文件。默认测试不向真实 Claude 输入，原生测试仅使用脚本自行创建的控制台。

build 不把 TEMP / TMP 再嵌套到自己的 staging 内，各 suite 自行从本机 TEMP 创建并清理 GUID 目录，避免“构建目录 + 测试目录 + helper 内容哈希 + 临时文件名”的长路径超过 Win32 MAX_PATH。

独立重跑现有启动器 / 发布包：

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File ".\workspace\tests\run-launcher-tests.ps1" -UseBuiltLauncher
powershell.exe -NoProfile -ExecutionPolicy Bypass -File ".\workspace\tests\run-publication-tests.ps1"
powershell.exe -NoProfile -ExecutionPolicy Bypass -File ".\workspace\tests\verify-release.ps1"
powershell.exe -NoProfile -ExecutionPolicy Bypass -File ".\workspace\tests\run-console-fixture.ps1" -ParserOnly
```

参数用途：

- `run-launcher-tests.ps1 -LauncherPath $launcherPath`：使用调用方给定的已构建启动器，优先于 `-UseBuiltLauncher` 的生产路径选择。`-ReportDirectory $reportDirectory` 可把报告交给调用方的本机测试目录，调用方负责用毕清理。
- `run-console-fixture.ps1 -AppPath $appPath`：使用指定主程序；省略路径与 `-UseBuiltApp` 时编译独立 helper。`-ParserOnly` 只运行画面解析回归，不创建原生控制台，不算原生输入验证。
- `run-console-fixture.ps1 -CaseFilter 'submit-*'`：定向复现匹配模式，仍先执行全部纯解析用例；定向通过不替代完整原生回归。失败诊断只包含本脚本私有 fixture 的有限初始单元、阶段和事件统计，不采集用户控制台。
- 原生回归前退出本机普通助手 GUI，避免后台发现 / 标题读取与临时假 `claude.exe` 交错。helper 等待 15 秒，与生产引擎相同；私有目标最长 30 秒。JSON 证据短暂占用时最多重读 1500 ms，只重读同一结果，不重新执行发送。
- 这些路径变量由当前本机测试目录或构建结果派生，不写固定机器路径。

测试结果输出到 stdout；脚本内部临时报告随本机 staging 清理。源码仓库不收录历史运行报告。发布核验更新 `workspace/releases/verification.json`，执行结论和清理状态在任务中报告，文档仅维护当前方法。

脚本产生的本轮临时报告、配置、截图与缓存按项目清理约定收尾；显式指定外部报告目录时由调用方读取结果、记录结论并清理。保留既有历史证据及真实环境恢复备份，不按名称模糊批量删除。

## 自动化覆盖

| Suite / 入口 | 范围 |
|---|---|
| `ReviewTests` | 新默认值与旧配置保留、数值和 Unicode 边界、深克隆、多选身份、两种输入开关、原子设置保存、日志轮转、helper 内容缓存、只读标题缓存 / 并发 / 取消 |
| `ConsoleBridgeTests` | 完整画面回放、普通 / fullscreen 提示符、NBSP / 双宽单元、明确编辑器命令模式、普通与强制草稿策略、确认 / 忙碌界面、输出活动签名、宽空白行解析性能 |
| `EngineTests` | 启动等待、日志索引、静默 / 冷却 / 去重、唯一目标绑定、PID 复用、强制选项快照、暂停 / 快速恢复 / 迟到回执、模式切换回执、超时与部分写入 |
| `HelperTransportTests` | 真实私有 helper 进程的回执文件锁、半写 JSON、零输入丢回执重试、已尝试输入丢回执不重试、取消、Unicode / 长度边界、诊断不含正文；不调用原生输入 API |
| `MultiSessionEngineTests` | 真实产品协调器上的并行替身：两个选中各自发送、未选目标零发送、单会话阻塞和异常隔离、独立统计、日志独立、响应等待、替换后重排去重 |
| `ModernControlsTests` | 蓝白配色、数字两端连续背景、屏幕外真句柄裁切宿主与逐像素检查、输入居中、双缓冲滚动、菜单原生布局、标题原位更新与选择 / 滚动 / 状态不变、键盘 / 禁用、图标缓存释放 |
| `MainFormTests` | 隔离设置存储的加载 / 修改 / 保存 / 重开、两个开关优先级与运行锁定、主品牌无菜单、默认预设五项恢复、后台刷新按钮不闪烁、定时器 / 资源处置；不操作真实用户设置 |
| `TargetWindowTests` | 传统控制台 / Windows Terminal owner 映射、两个同宿主进程的独立窗口、循环与缺失映射、过期身份和非只读回执；不请求用户窗口前台 |
| `AppIconTests` | 十尺寸 ICO、DIB / PNG payload、透明度、品牌图与原生图标加载 |
| `run-launcher-tests.ps1` | 私有假目标的中文 / 空格路径、无关工作目录、引号 / 反斜杠 / 空参数、退出码、共享运行缓存和参数转发 |
| `run-publication-tests.ps1` | 本机私有发布目标的持锁预检、有限重试、原目标完整性、缺失目标、写入 / 回读校验失败、逆序回滚与恢复备份保留；正式产物哈希不变 |
| `run-console-fixture.ps1` | 真正 Win32 控制台读取和输入，空框 / 草稿 / 替换 / 多行、只读标题、Vim 模式转换各阶段、状态变化、取消、部分写入等原生场景 |
| `verify-release.ps1` | 源码根文件（含 .gitignore，排除 .git 元数据）及两个运行子目录、ZIP 十文件、逐文件 SHA256、两套程序集身份与完整许可 / 图标资源 |

具体用例数量以当次结果为准，不在方法说明中重复维护版本统计。

## 必须保持的回归断言

### 多会话与输入

- 两个选中目标按 PID + 创建时间分别发送，一个未选中目标没有输入；同 PID 的不同创建时间不复用旧会话。
- A 的 helper 阻塞、输入待核验或达到上限时，B 正常推进；A 的待核验保持运行并独立调用 `recover`，不重复调用完整发送。全局暂停及时取消所有会话。
- 同身份暂停 / 恢复和勾选切换保留计数、冷却及响应去重；显式重置后才开启新计数。
- 多选不依赖全局目录或同一 JSONL；A 的输出变化不解除 B 的响应等待。
- 强制覆盖在单会话也按控制台静默计时，不依赖缺失或无关的 JSONL；ready 中未知输入、疑似确认与非空闲标题标记仍保持真实诊断值。预演与发送两条路径均覆盖。忙碌及只读超时后重新等待完整静默时间。
- 替换关闭时保留任何草稿，包括“继续”；替换开启时仅已确认草稿清空一次，空框不触发 Ctrl+C。
- 清空后重新验证空框、身份、忙碌 / 确认、队列和取消；异常保留阶段并按发送间隔重新核验，不立即循环清空。清空导致的 viewport 重排不当新回复。
- 强制覆盖优先于普通替换，但保留普通开关值；两种开关克隆、保存、重开与运行禁用均覆盖。
- 强制模式禁用空闲标题控件但保留开 / 关两种原值，关闭强制后还原；摘要与短 tooltip 显示独立控制台静默和明确忙碌等待。
- 历史正文中的确认短语和旧编号选项不阻塞当前空输入；真实当前选择取消后再提交，取消无效时保留待确认回执。强制准备可从未知提示符开始，但回车前必须凭完整草稿和输入几何确认本轮文字。
- 新版权限页脚包括重绘残留快捷键文字时仍识别边框内空输入；缺尾部固定结构的反例仍保持不匹配。
- 权限页脚带 PR 状态、后台 shell 数量和管理入口时，使用实测 120×30 几何回放；覆盖状态段顺序 / 缺失 / 重复 / 上限、草稿、Vim、忙碌、真实选项菜单、光标及重复发送基线。`status-footer*` 原生 fixture 复核默认空框完整消息与单次回车、只读 probe 零输入、草稿保护 / 显式替换、忙碌、残缺页脚、待处理输入、输出变化、暂停及重复触发，回执事件数须与实际消费一致。
- `paste-submit*` 在文字消费后 400 ms 内收到回车时模拟粘贴换行，核对实际提交内容而非只数入队事件。覆盖短句、长文本、中英文引号和脚本命令形态，以及普通空框 / 强制清草稿；脚本路径从项目根派生，只作为字符串，不执行其中命令。
- 完整草稿逐字确认覆盖双宽字符、第零列与缩进两种软换行、换行空格、缩短页脚、历史选项和当前菜单；原生光标在上方分隔线时覆盖输入区唯一可视光标。草稿与几何连续稳定至少 650 ms，空闲标题改名、状态栏重绘及光标闪烁不打断等待。`管理员:` / `Administrator:` 的忙碌前缀参与拦截。
- 外来输入、暂停、忙碌、菜单、队列阻塞或回车无确认返回 `input-submit-pending`，不立即计成功；引擎保持监控并按间隔自动调用 `recover`。完整可提交的同一句草稿只补回车；先前回车已生效时零输入补记；遗失回执不凭活动猜成功。覆盖手动暂停 / 快速恢复、迟到结果、重置、换绑、次数上限及旧响应去重。忙碌标题但原草稿仍在时不记成功。
- 原生 `submit-softwrap-zero` / `submit-animated` / `submit-ignore-first-enter` 分别覆盖终端软换行、持续重绘、首个回车未生效后的跨 helper 接续；`recover` 直接接续既有完整草稿、不同草稿保留和忙碌等待。以实际提交正文、一次真实提交及累计消费事件数验收，不只数单次回执。
- 普通编辑器没有 INSERT 标记也可识别，普通编辑器与 INSERT 状态不补 `i` / Esc；普通替换在明确 NORMAL / VISUAL 时等待。
- 强制覆盖下 NORMAL 只切一次 `i`；VISUAL 先 Esc、确认 NORMAL 再 `i`、确认 INSERT 后才清空和发送。每阶段覆盖忙碌 / 确认、画面变化、队列、超时、取消及部分事件，待核验时保留运行和阶段，手动暂停仍立即生效。

### 标题刷新与 UI

- live title helper 只读取目标控制台标题，事件数、模式事件数与清空标志都为零；先后复核 PID + 创建时间。未知输入区也可只读标题，不依赖发送区解析。
- `window` helper 在未知输入区也只返回本控制台句柄和标题，零输入、不读草稿；原生 fixture 验证非零句柄。会话行“显示窗口”按钮在运行锁定时仍可点击，派发精确身份的副本，不改变选择 / 计数 / 状态；等待只禁用本按钮。窗口映射按 owner 链，不按标题或共享进程猜测。
- 标题最多 4 路后台读取，每路等待上限 2500 ms；单轮门闩、取消、迟到结果与服务 Dispose 均覆盖，不在 GUI 线程附加控制台。
- 相同身份原位刷新标题，不重建行、不改变选择、滚动、计数或运行状态；失败保留旧标题并提示待刷新，成功空标题替换为占位，复用 PID 不继承缓存。
- 蓝白主题、数字两端与编辑区背景一致、单行文字在多种高度与缩放下居中；快速来回滚动回到同一位置后像素稳定，未聚焦数字输入不被滚轮改值。
- 数字编辑器须创建真实句柄，在不同宽度、38 / 57 px 高度、字体、RTL、启用 / 禁用和滚动后检查：原生 spinner 槽位位于独立宿主裁切区域之外，右侧像素不含白色或淡蓝色残块；随后仍能输入、增减、按上下键。只检查 `Visible=false` 或背景属性不足以覆盖原生布局重设。
- 默认预设按钮恢复 5 / 5 / 1 / 0 / 0；已有设置在用户未点击预设时保持原值。后台标题刷新不反复禁用刷新按钮，主动发现仍有独立状态。
- 创建真实会话列表句柄，覆盖 2 / 3 / 8 行与缩放后的小视口、宽窄切换、增减行数；只出现需要的竖滚条，不出现横滚条，末行可完整滚入视口，选择和横向位置保持。

### helper、性能与清理

- 宽控制台空白行不触发确认正则高阶回溯；性能回归保留实际耗时上限。
- helper 原子写完有效回执但迟迟退出时，先接收结果，次数只记一次，保留冷却并收尾 helper。
- 只读 probe 超时后仍运行且能在下一次恢复；真实 send 未获确定结果使用分阶段接续，保持监控、不重写完整原句。`CheckNow` 也不越过接续的最短间隔。
- 部分按键和迟到回执保留待核验状态，快速恢复不被旧结果自动暂停、不并发输入；手动暂停、reset / rebind 代次隔离仍覆盖。
- 临时 helper 请求 / 回执与取消事件不复用。测试退出后无自行创建的残留进程、服务、配置或 staging 文件。
- 内部 started/attempt 证据：合法本机同目录路径、CreateNew / Flush、普通 probe 零 attempt、真实发送有 attempt、旧协议不推断零写、路径异常零输入；清空前后模式切换累计 6 / 8 事件仍正确计数。回执事件数逐项等于原生 fixture 实际事件数。
- `HelperTransportTests` 通过测试 runner 专用入口启动真实替身，只产生文件和回执，不附加用户控制台；生产 `Program` 不含此入口。locked / partial 只重读结果，零输入丢回执按新一轮检查重试；已尝试输入后遗失回执只调用 `recover`，不重复完整发送，手动暂停停止后续输入。每例核对调用类型、次数与计数，finally 等待 worker 退出并清理。

### 发布事务

- `build.ps1 -Test` / `-Package` 同时运行本机发布 fixture。生产发布默认以 8 秒总预算、250 ms 间隔重试全部原目标独占打开；原目标全部持锁后才创建缺失目标，预检失败不改变原文件。
- 真正改写前，原字节、存在状态和 SHA256 清单保存在本机 `publish-recovery/publish-<GUID>/`，不依附 build staging；逐项写入后 `Flush(true)` 并回读校验。
- 故障注入覆盖后项写入失败、原文件恢复长度、原缺失目标回到缺失、回滚失败保留备份；成功和完整回滚清理本轮备份。正式恢复失败的备份须保留供恢复，测试专用备份在断言后精确清理。
- 脚本结束核对正式三文件哈希未变、fixture 和自建恢复备份无残留。HGFS 跨机器锁仍需宿主实测，不把本机锁 fixture 等同双机同时发布验证。

## 桌面验收清单

离屏测试不替代下列实际窗口操作。使用独立测试配置或先备份用户设置，最终恢复参数并保持暂停。

1. 首页 / 设置 / 原理页蓝白排版与快速来回滚动；路径输入垂直居中，日志正常行距、长行、小窗口无重叠和缺字。
2. 托盘右键菜单的背景、边框、选中、禁用、分隔线与图标，菜单无额外黑色滚动三角；主品牌图右键不再显示菜单。原生菜单 fixture 与真实托盘右键入口分别记录，不相互替代。
3. 会话多选鼠标与键盘切换、刷新保留选择、退出提示和每行计数；后台标题更新不改变勾选 / 滚动 / 计数。逐个点“显示窗口”核对所选身份对应的真实窗口、最小化恢复、运行中可点击和非永久置顶；后台刷新不触发前台。Windows Terminal 多窗口与单窗口多标签分别记录，不把 owner 映射替身等同真实桌面验收。
4. 数字控件两端无白色突兀色块，输入、上下键、加减、最小 / 最大边界、禁用及焦点正常；未聚焦时滚轮滚动页面，不改数字。
5. 两种替换开关的保存 / 重启恢复、强制优先和原值保留、运行时锁定，tooltip 短行不横跨屏幕；默认预设一键五项恢复，日志来源说明与多选语义一致。
6. 主按钮、热键、托盘启停、收起恢复和单实例；默认及登录启动保持暂停。
7. 物理多 DPI、读屏软件、第二虚拟机、真实 Claude 分别记录环境和结果；未做的单列，不沿用旧轮次结论。

## 图标与框架注意事项

生产 / 测试共用源码保留 `.NETFramework,Version=v4.8` 目标声明，测试 EXE 复制生产 config。手工 csc 如果漏目标声明，`Icon.ToBitmap()` 可能退回旧 PNG 分支；程序集目标声明应单独保留，安装了 4.8 或复制 config 并不等价。

多帧 ICO 的 `new Icon(stream, 256, 256)` 在某些 Framework 路径会选取 128px，测试需核对实际尺寸，并单独验证真实 256px PNG payload、CRC、透明度及单帧加载。

## 真实 Claude 验证

仅在用户明确要求时执行，使用新建独立会话、固定 PID + 创建时间与 JSONL、每会话上限 1 和可核对短回执。保留原登录态、凭据、会话与用户项目。`sent` 包含完整输入入队及提交后的状态变化，但正式送达通过仍需核对完整用户消息与 Claude 回执，接口错误另行记录。

长句回归从调用方测试参数或用户当前配置读取原文，不在固定源码写入机器路径。通过 `RealClaudeHostFixture.cs` 创建独立控制台和真实已安装 Claude，关闭测试会话的工具及 MCP，并使用仅确认收件的系统提示；文字中的命令作为待测正文，不执行。两个选中窗口各限一次，核对 JSONL 用户正文逐字相等、随后存在助手回复、输入框清空、每会话计数为 1 且暂停；未选中的窗口保持零输入。零事件的负面 send、失败 / 超时 / 取消与重试边界由原生 fixture 补齐。

`Read-MultiSessionEvidence.ps1` 为只读证据采集器：计划列出两个明确 SessionId、ReadyMarker / ReceiptMarker，`RunDirectory` 指向该计划目录；只匹配这两个 GUID 的 JSONL，不启动进程、不发输入、不改设置、不自行轮询。

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File ".\workspace\tests\Read-MultiSessionEvidence.ps1" -PlanPath $planPath -Label baseline
powershell.exe -NoProfile -ExecutionPolicy Bypass -File ".\workspace\tests\Read-MultiSessionEvidence.ps1" -PlanPath $planPath -Label after
```

`$planPath` 必须指向本轮计划，不使用已结束的历史目标。返回 0 仅表示证据身份完整；2 表示缺失 / 损坏 / 未完成记录，3 表示匹配多文件或范围异常。精确继续计数、助手标记、消息行号分别核对，避免把初始说明里的标记当回执。测试结束暂停助手、恢复设置并清理核对过的测试进程。
