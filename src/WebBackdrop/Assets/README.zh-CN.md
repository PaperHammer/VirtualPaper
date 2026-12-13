# Monaco 运行资源

[English](README.md) | [简体中文](README.zh-CN.md)

VirtualPaper 使用 Monaco 0.55.1，并将其内置 DOMPurify 更新到 3.5.0 后重新构建，覆盖 GHSA-hrxw-jjj6-2g2j 和 GHSA-qm7q-q8h9-jg8q。编辑器 API 和 AMD 加载器保持 0.55.1。只修改 `package.json` 无法更新 JS 中已经打包的净化器。

在仓库根目录复现安全补丁（需要 PowerShell 7.2+、Node.js 22.12+ 和 npm）：

```powershell
pwsh -NoProfile -File .github/scripts/rebuild-monaco.ps1
```

脚本校验上游源码包和 DOMPurify 包的校验和，仅按上游锁文件还原 LSP／AMD 构建需要的根依赖，并还原 LSP 客户端自己的锁定依赖，全程禁用安装脚本。未使用的上游测试／服务端工具（包括 `glob`）不再安装。脚本替换 core 包中的净化器源码，然后执行上游的 LSP 和 AMD 构建。结果暂存到新的、已被 Git 忽略的 `TestResults/monaco-rebuild-*/runtime/package` 目录，不会自动修改受版本控制的资源。

随包的 `package.json` 仅记录运行依赖及上游版本、许可证信息，不携带上游开发依赖和构建脚本。重建使用校验过的上游源码及锁文件，不把随包清单作为 npm 构建项目。

用暂存的 `min` 整体替换 `monaco-editor-0.55.1/package/min`，并复制暂存的 `package.json` 和 `DOMPurify.LICENSE`。清除旧哈希文件，避免混合两次构建。保留 Monaco 许可证及第三方声明。不要提交上游源码目录、`node_modules`、ESM 源码或压缩包。

重新构建完整 Release 解决方案，运行相关 Web／包体项目测试并检查编辑器运行资源。完整 UI 验收时，再验证真实 Web 编辑器的打开、编辑、保存和重新打开。确认包内 JS 实际包含 DOMPurify 3.5.0，不能只检查元数据。后续升级上游 Monaco 时，应先确认其实际内置净化器版本，再移除此补丁。
