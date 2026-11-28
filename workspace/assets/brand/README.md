# AutoContinue 应用图标

本目录保存助手的原创蓝紫色“循环 + 播放”图标，不是 Anthropic 或 Lucide 的官方标志。

| 文件 | 用途 |
|---|---|
| [AutoContinue.svg](AutoContinue.svg) | 矢量图 |
| [AutoContinue-1024.png](AutoContinue-1024.png) | 高清透明图片 |
| [AutoContinue-256.png](AutoContinue-256.png) | 程序内使用的图片 |
| [AutoContinue-preview.png](AutoContinue-preview.png) | 深浅背景预览 |
| [AutoContinue.ico](../../src/AutoContinue.ico) | Windows 程序图标 |

修改图标请编辑 [IconMaker.cs](../../src/IconMaker.cs)，单独编译并运行它来生成 ICO 和图片，再构建应用。应用构建只读取现有图标，不会自动重生成。

生成参数和显示验证见 [图标维护说明](../../docs/development/icon-maintenance.md)。
