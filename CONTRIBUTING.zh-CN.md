# 参与 VirtualPaper

[English](CONTRIBUTING.md) | [简体中文](CONTRIBUTING.zh-CN.md)

欢迎贡献代码、翻译、文档和问题反馈。参与时请遵守[行为规范](CODE_OF_CONDUCT.zh-CN.md)；安全漏洞请按照[安全政策](SECURITY.zh-CN.md)报告。

## 开始之前

- 提交新问题前，先搜索已有的 [Issue](https://github.com/PaperHammer/VirtualPaper/issues) 和 Pull Request。
- 使用对应的问题表单反馈缺陷、功能建议、文档或翻译问题。缺陷报告请包含应用版本、Windows 版本、复现步骤和预期行为；上传日志和截图前移除个人信息。
- 较大功能、架构调整和新增依赖，请先通过 Issue 讨论方案。

## 开发与验证

VirtualPaper 使用 .NET 10、WPF、WinUI 3 和 WebView2，完整构建需要 Windows 环境。环境要求和进程入口见[开发文档](doc/README.zh-CN.md)和[开发与构建指南](doc/development-guide.md)。

在 Visual Studio Developer PowerShell 中，从仓库根目录构建完整 Release 解决方案：

```powershell
msbuild src/VirtualPaper.sln /t:Build /p:Configuration=Release '/p:Platform=Any CPU' /restore /m
```

解决方案会提供各项目的架构映射。运行专项项目测试前，请一起构建应用与测试依赖。例如，修改 Core 后可以运行：

```powershell
pwsh -NoProfile -File test/Run-ProjectTests.ps1 -JobId test-core -ResultsDirectory TestResults/core-review
```

按改动范围选择相关检查，并使用新的结果目录。在 PR 中说明执行命令、实际结果，以及跳过或无法执行的检查。仅修改文档时，检查链接和格式即可，无需重新构建应用。

[测试指南](test/README.zh-CN.md)列出了各项目任务、真实 UI 测试与完整验收。真实 UI 测试需要处于活动状态且未锁定的 Windows 桌面。安装验收会修改已安装文件及注册信息，请在干净测试环境执行，保留现有的日常安装与用户数据保护。专项测试不能替代完整安装验收。

CI 工作流由维护者手动触发；推送分支或创建 PR 不会自动开始验收。CI 与发布规则见[工作流指南](.github/workflows/README.zh-CN.md)。

## 翻译与素材

- 产品文案维护在 `localization/Strings/<locale>/Resources.resw`，支持语言信息维护在 `localization/LanguageCatalog.json`。遵循[本地化指南](localization/README.zh-CN.md)，不要修改生成的翻译输出。
- 新素材和依赖应有明确来源，并允许随应用分发；按需保留原始许可证与署名，参见[版权与许可证说明](doc/legal/zh-CN/README.md#版权与许可证)。
- 不提交构建产物、`TestResults`、下载的模型、压缩包或临时文件。生成或内置的第三方 bundle 应按对应文档重新构建，不直接修改生成内容。

## 提交 PR

- 功能、修复、翻译和文档 PR 从 `dev` 创建分支，并以 `dev` 为目标。`dev` 到 `main` 的发布流程由维护者单独处理。
- 每个 PR 保持单一目标，说明问题、改动后的行为及验证结果，并按需关联 Issue。
- 可见的界面变化请附截图，说明实际检查的主题、语言和窗口大小。
- 同步更新受影响的文档与本地化源文件，保留用户数据、无关改动及现有进程职责边界。
- 遵循附近代码的约定。使用 AI 辅助的贡献同样需要审查与验证；仓库专用说明见 [AGENTS.md](AGENTS.md)。
