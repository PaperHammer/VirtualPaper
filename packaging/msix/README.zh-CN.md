# Core 入口 MSIX 打包

UI 构建／发布包含 `Plugins/UI/Legal`：各语种离线隐私、AI 与版权说明及许可原文，EXE 输出也使用同一份内容。`Test-MsixPackage.ps1` 拒绝缺少任一源法律文档的包。Partner Center 仍需配置公开的隐私政策 URL，见[文档维护说明](../../doc/legal/README.md)。

[English](README.md)

独立的 `VirtualPaper.Package.wapproj` 收集 Core 及现有 `Plugins/UI`、`Plugins/PlayerWeb`、`Plugins/ScrSaver`、`Plugins/ML`、`Plugins/Shaders`、`BuiltInWallpapers` 布局。开始菜单和开机启动入口都是 Core，再沿原生产路径启动子进程。WAP 工程不加入普通解决方案默认构建，现有 Inno 工作流继续服务 EXE 通道。

## 本地预览

需要 Windows、PowerShell 7.2+、Visual Studio MSBuild、MSIX Packaging Tools、Windows SDK 10.0.26100。在仓库根目录执行：

```powershell
pwsh -NoProfile -File .github/scripts/Build-Msix.ps1
# 已完成完整 Release 解决方案构建时：
pwsh -NoProfile -File .github/scripts/Build-Msix.ps1 -SkipSolutionBuild
```

脚本按原 Any CPU 映射重建 Release 解决方案，再为四个进程发布自包含 .NET／Windows App SDK 运行文件，装配 WinUI 资源、打包并检查实际产物。发布阶段把各进程构建输出重定向到 `packaging/msix/obj`，拒绝普通 EXE 输出中残留的自包含 CLR，并比较普通输出文件指纹，确保发布前后不变。属性仅作用于本次调用；UI 工程旧的 `IsMsixRelease` 保持 false。每次产物使用 `packaging/msix/AppPackages` 下的新目录。生成文件、安装包、证书不提交。

默认身份 `PaperHammer.VirtualPaper.Preview`、`CN=PaperHammer`、版本 `1.0.0.0` 仅用于本地预览。默认输出未签名包；侧载可传入 `-CertificateThumbprint '<40 位证书指纹>'`，并用 `-Publisher` 指定与现有受信任开发证书相同的主题。脚本不创建／信任证书，不安装、注册或启动应用。侧载还需准备清单声明的 `Microsoft.VCLibs.140.00.UWPDesktop` 框架；Web 播放需要测试机器上的 WebView2 Evergreen Runtime。

## 正式商店包

在 Partner Center 保留产品后，填写 [StoreIdentity.json](StoreIdentity.json)：

| JSON 字段 | Partner Center 中的值 |
| --- | --- |
| `StoreId` | Store ID |
| `IdentityName` | Package/Identity/Name |
| `Publisher` | Package/Identity/Publisher，保留 `CN=` 前缀 |
| `PublisherDisplayName` | Package/Properties/PublisherDisplayName |

这些都是可提交的公开标识，密钥、令牌和证书不放入此文件。本地商店打包和 CI 默认读取该文件；优先级为显式参数 > `MSSTORE_*` 环境变量 > JSON。普通预览包和隔离验收仍使用各自的独立身份。必需字段为空时，在构建或创建证书前报错。

```powershell
pwsh -NoProfile -File .github/scripts/Build-Msix.ps1 -Store -PackageVersion '1.0.1.0'
```

`-Store` 拒绝预览／测试身份，要求三项清单身份字段；提交 API 还要求 `StoreId`。包版本每段不超过 65535、首段非零、第四段为零，与现有 EXE 产品版本分别管理。身份参数只写入 `obj` 下的生成清单。商店会为通过审核的 MSIX 重新签名，提交无需购买签名证书。

## 运行边界和验收

- MSIX 停用 EXE／插件补丁执行，并正常释放插件启动锁。
- MSIX 在库启动前复制缺失的内置壁纸文件夹，已有文件夹整目录保留，与 Inno 一致；不引入用户数据／配置迁移。
- WinUI PRI 在包根目录合并，保留嵌入 XBF、字符串和 URI 名称，只把文件候选路径指向 `Plugins/UI`。使用微软的 [PRIINFO 索引器](https://learn.microsoft.com/en-us/windows/uwp/app-resources/makepri-exe-format-specific-indexers#priinfo)。
- `test/Test-MsixPackage.ps1 -PackagePath '<application.msix>'` 检查实际包入口／启动任务、自包含运行文件、翻译、模型、Shader 和资源索引，不代表安装及 UI 验收通过。
- `test/Run-MsixTests.ps1` 覆盖安装后的启动、Core/UI 通信、语言、应用功能、同包重装／配置保留、正常退出和卸载。不连接日常运行实例。Inno 冒烟和非打包 UI 测试不能替代 MSIX 验收。

Pre-merge 并行生成 EXE 和 MSIX，分别进行安装冒烟和扩展 UI 验收。Pre-release 通过已合并 PR 的 `channel:msstore` 标签选择正式商店渠道。核对公开身份，并填写 `msstore_current_version`（已上传的最高包版本，包括待提交版本），无需 Partner Center API 凭据。GitHub 产出 EXE／插件草稿；从同次运行下载 **package-msix** 中已验收的上传包，以及 **store-upload** 中的文案、截图和 **UPLOAD.md**，再手动上传。详见[工作流说明](../../.github/workflows/README.zh-CN.md)。CI 使用 `Run-MsixTests.ps1 -PackageArtifact <package.json> -Mode Smoke|UI` 消费已有包，不重新打包；项目／冒烟门禁和 CI 扩展 UI 策略保持不变。

完整本地 MSIX 回归入口：在未锁定桌面以管理员运行 `pwsh -NoProfile -File test/Run-MsixTests.ps1`，详见[测试指南](../../test/README.zh-CN.md)。自动生成本轮测试身份／证书，执行八组项目测试，并对实际签名安装包运行已有真实扩展 UI 套件。安装、首次自动打开 UI、重装后配置保留、新配置、正常退出及卸载均为必需阶段；结束后清理临时证书信任和测试包，失败或跳过不能通过。Shell 激活通过显式 `--virtualpaper-test-session`／`--virtualpaper-test-data-root` 参数传递已有测试会话／数据目录隔离；普通启动行为不变，子进程继续继承隔离环境变量。

报告包括 `msix-acceptance.json`、所有项目 TRX／覆盖率、四份原始 UI 报告和 `msix-summary.md`。对已完成结果执行 `pwsh -NoProfile -File test/Summarize-MsixTestResults.ps1 -Root '<结果目录>'` 可重新严格校验阶段及原始项目／UI 报告，不补跑缺失测试。单独 MSIX UI 可用 `Run-UIOperationTests.ps1 -PackageFullName '<本轮测试包全名>' -NoBuild -Configuration Release`；日常 Store／预览身份会被拒绝。

包含 Windows App SDK 运行时 DLL 的目录还保留物理 `Microsoft.WindowsAppRuntime.pri`。只把字符串合并到根 `resources.pri` 不够：SDK 的 [PickerLocalization.cpp](https://github.com/microsoft/WindowsAppSDK/blob/release/1.8-stable/dev/Interop/StoragePickers/PickerLocalization.cpp) 会按文件名打开模块旁的 PRI。包内容检查要求这些物理文件存在，真实导入／导出 UI 会实际使用它们。

WPF 进程的中间目录在 Common.targets 创建条目前设置，输出目录随后重定向；WinUI 保留 MSIX SDK 自己的早期导入钩子。压包前检查 Core 编译后 XAML，缺失即失败。
