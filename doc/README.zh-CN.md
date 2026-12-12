# VirtualPaper 开发文档

[English](README.md) | [简体中文](README.zh-CN.md)

这些文档面向需要阅读、调试或维护 VirtualPaper 的贡献者，介绍当前源码和 CI 配置。产品亮点见根目录的 [README](../README.md)，详细选项及用法见[功能指南（英文）](features.md)。

## 指南

以下详细指南目前使用中文编写。

- [项目概览](project-overview.md)：产品范围、技术栈、主要进程和源码模块。
- [架构](architecture.md)：Core、依赖方向、壁纸运行时和数据流。
- [壁纸库](../src/VirtualPaper.WpSettingsPanel/Utils/README.zh-CN.md)：完整索引查询、个人标签、分页与首次导入 Windows 壁纸。
- [开发与构建](development-guide.md)：环境要求、构建、测试和建议的阅读顺序。
- [打包说明](../packaging/README.zh-CN.md)：EXE/MSIX 构建入口、产物位置和验收。
- [微软商店 MSIX](../packaging/msix/README.zh-CN.md)：Core 入口打包、本地预览和商店身份参数。
- [WebBackdrop](webbackdrop.md)：Web 壁纸项目格式、编辑器、文件树、预览和保存。
- [素材生成工具](../resources/tools/README.zh-CN.md)：内置壁纸与应用图标生成。
- [隐私、AI 处理与版权说明](legal/README.md)：各支持语言的离线文档与许可证原文。

## 源码入口

| 主题 | 入口 |
| --- | --- |
| Core 启动与服务注册 | [VirtualPaper/App.xaml.cs](../src/VirtualPaper/App.xaml.cs) |
| WinUI 启动 | [VirtualPaper.UI/App.xaml.cs](../src/VirtualPaper.UI/App.xaml.cs) |
| 壁纸运行时选择 | [RuntimeFactory.cs](../src/Workloads.Entry/RuntimeFactory.cs) |
| 系统音频采集与音乐响应 | [SystemAudio](../src/VirtualPaper/Cores/SystemAudio/)、[架构说明](architecture.md#系统音频与音乐响应) |
| Web 项目编辑器 | [WebEditor.xaml.cs](../src/WebBackdrop/Views/Components/WebEditor.xaml.cs) |
| Web 项目文件树 | [WebFileTreeControl.xaml.cs](../src/WebBackdrop/Views/Tools/WebFileTreeControl.xaml.cs) |
| Web 项目清单 | [WebDesignFileUtil.cs](../src/WebBackdrop/Models/SerializableData/WebDesignFileUtil.cs) |
| 共用项目系统与文件监视 | [ProjectSystem](../src/VirtualPaper.Common/Utils/ProjectSystem/) |
| 源文案与 XAML 资源生成 | [语言资源](../src/VirtualPaper.UIComponent/Localization/README.zh-CN.md) |
| CI、版本管理与发布 | [工作流指南](../.github/workflows/README.zh-CN.md) |
| 多语言商店详情、更新说明与截图 | [商店发布材料](../resources/store/README.zh-CN.md) |

## 文档维护

新增或调整模块结构时，请更新模块职责、依赖关系和关键入口。描述应以源码中可确认的行为为依据；涉及部署环境、外部服务或计划中的设计时，请明确标注假设。
