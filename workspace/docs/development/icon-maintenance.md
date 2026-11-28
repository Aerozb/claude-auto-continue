# 图标维护说明

应用品牌图来自项目原创设计，按钮功能图标来自 Lucide；二者分别维护。日常导航见 [品牌图标](../../assets/brand/README.md) 和 [功能图标](../../assets/lucide/README.md)。

## 品牌图标

- 生成源为 `workspace/src/IconMaker.cs`，使用 .NET Framework / System.Drawing，无额外依赖。需单独编译该文件，再以 `IconMaker.exe OUTPUT.ico [ASSET_DIRECTORY]` 调用；第二个参数指定 PNG / SVG / 预览图输出目录。正式 ICO 与品牌图片分别位于 `workspace/src/AutoContinue.ico` 和 `workspace/assets/brand/`。
- `build.ps1` 明确排除 `IconMaker.cs`，只读取既有图标并嵌入应用，不会重生成或覆盖图片。改生成源后须先更新导出资源，再构建应用。
- SVG 的 viewBox 为 256×256；透明 PNG 提供 1024px 和 256px，其中 256px 图嵌入为 `AutoContinue.Brand.png`。
- ICO 包含 16、20、24、32、40、48、64、96、128、256px。小尺寸单独调整笔画并超采样；前九帧为带 AND 掩码的 32 位 BGRA DIB，256px 为 RGBA PNG。
- 预览图展示深浅背景与小尺寸，主标志使用 256px 图，不从 64px 放大。
- 托盘根据系统小图标尺寸选帧。不同显示器缩放率、Explorer 图标缓存和 Windows 版本分别验证；移动主窗口不代表任务栏屏幕的 DPI 改变。

## Lucide 资源

- `svg/` 保留上游原始字节；完整来源和 SHA256 见 `SOURCES.json`，完整许可证见 `LICENSE`，分发时保留 ISC 和相关 Feather 派生内容的 MIT 条款。
- 图标集合为 `play`、`pause`、`layout-dashboard`、`settings`、`info`、`refresh-cw`、`folder-open`、`circle-check`、`clock`、`shield-check`、`terminal`、`panel-bottom-close`、`pin`、`external-link`。
- 渲染保持原始 24×24 viewBox、无填充、2 单位描边和圆角连接；仅在内存中把 `currentColor` 设为黑色，输出 96×96 透明 PNG。
- 浏览器按 `deviceScaleFactor=1`、CSS 尺寸截图，使用 `omitBackground: true`、`animations: 'disabled'`。PNG 为 8 位 RGBA，RGB 全黑，保留 alpha 抗锯齿。
- 转换使用本轮独立 headless 浏览器，禁用 JavaScript、阻止网络并设置 CSP；不连接日常浏览器。运行前核对 SVG / LICENSE 哈希，结束关闭自建实例。

从项目根运行，变量按本机环境赋值；脚本不会自动安装工具：

```powershell
$iconNode = (Get-Command node).Source
$iconPython = (Get-Command python).Source
$iconPlaywright = '<本机 playwright 模块目录>'
$iconBrowser = '<本机 Chromium / Edge EXE>'

& $iconNode '.\workspace\assets\lucide\render-icons.cjs' --playwright $iconPlaywright --browser $iconBrowser
& $iconPython '.\workspace\assets\lucide\verify-icons.py'
```

Node、Playwright、浏览器以及 Python / Pillow 仅供开发生成和校验，不是应用运行依赖。实际工具版本、参数和成品 SHA256 记录在 `RENDERED.json`，重生成后同步更新并运行检查。

校验覆盖名称集合、来源与成品哈希、96×96 / RGBA / 全黑 RGB、alpha 的透明与不透明值及中间抗锯齿值、可见内容不触边。还需目视检查全部图标，确认无背景和裁断；应用嵌入、运行时着色、DPI 和发布包由应用验收覆盖，不能以图片检查代替。
