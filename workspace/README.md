# 开发目录

源码在 [src/](src/)，构建入口是 [scripts/build.ps1](scripts/build.ps1)，固定图标在 [assets/](assets/)。

从项目根运行 `powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\workspace\scripts\build.ps1 -NoPublish -Test` 做隔离构建与回归。完整方法见 [测试指南](tests/GUIDE.md)，实现约束见 [开发文档](docs/README.md)。

此源码仓库不包含历史日志、真实会话、旧二进制、恢复资料或测试截图。生成的构建和包受 .gitignore 排除。
