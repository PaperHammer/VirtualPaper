# CI/CD 工作流

[English](README.md) | [简体中文](README.zh-CN.md)

三个主入口均仅通过 `workflow_dispatch` 手动运行；`package-acceptance.yml` 仅接受 `workflow_call` 调用。推送、修改标签及合并不会自动触发。输入 PR 或源码分支决定源码，Run workflow 选择的分支决定工作流定义；新定义应先进入默认分支。

| 工作流 | 输入 | 打包渠道 |
| --- | --- | --- |
| Pre-merge Check | 未合并的同仓 PR；可选 ML 集成测试 | 始终 EXE + MSIX |
| Pre-release | 已合并的 `dev → main` PR | 始终 EXE；PR 有 `channel:msstore` 时增加 MSIX |
| Manual Package | 源码分支；EXE、MSIX 或 Both | 仅打包所选格式，不执行验收或发布 |

## 手动分支打包

打开 **Actions → Manual Package → Run workflow**，填写 `source_branch`（默认 `dev`），通过 `package_format` 选择 `EXE`、`MSIX` 或 `Both`。工作流只检出一次源码分支，记录实际 SHA，构建 Release 解决方案后上传 `package-exe` / `package-msix`，产物保留 30 天。两种格式共用构建；EXE 打包失败不会阻止已选择的 MSIX 继续执行。每份产物均包含记录源码 SHA、版本和哈希的 `package.json`。产品版本沿用源码分支，不递增版本号。

MSIX 复用已签名的 CI 侧载包：每次运行采用独立测试身份及 `1.0.0.0` 包版本，附带公开的 `acceptance.cer`，供测试机器建立证书信任；产品版本单独记录。下次运行会使用新身份，因此这些包不用于商店提交或跨版本升级。只上传公钥证书，签名私钥由打包脚本删除。

目标机器还需安装 `Microsoft.VCLibs.140.00.UWPDesktop`，版本至少为 `14.0.30704.0`，与现有 MSIX 验收入口的前提一致。

此工作流只构建、打包，无需 PR、标签、发布凭据或 Partner Center 配置；不运行项目测试或安装／UI 验收、不回写 PR 状态、不同步版本、不创建 tag 或发布草稿，保留打包脚本自带的载荷校验。工作流成功仅表示产物生成，不代表通过验收。源码分支需包含当前 .NET 10 解决方案及打包脚本。

## 构建和验收

安装后的 UI 验收入口仅在一次性的 GitHub-hosted Windows VM 上准备 1920×1080 会话显示区域，并保存调整前后证据。准备失败生成失败报告；本机／自托管显示设置和桌面可用性规则保持不变。选择器提交／关闭诊断及虚拟列表绑定等待见[测试说明](../../test/README.zh-CN.md#安装冒烟与独立-ui-验收)。

MSIX UI job 另在既有 UI 报告产物内保留宿主专属 WER 证据（实际崩溃时最多一份完整转储）、runner／驱动／桌面快照、实际 WinUI／运行时版本和实时用例阶段日志。WER 临时注册仅针对一次性 CI 测试宿主，退出时清理；不修改正式应用的崩溃配置，也不重试失败用例。诊断范围详见同一测试说明。

常规安装版 UI 验收优先使用 UIA 和键盘，包括打开原生选择器及托盘菜单，继续要求正式持久化和正常退出。真实鼠标侧键、悬浮与右键检查独立为本地显式选择的 `-Module MouseInput`，不进入扩展集必需清单；常规通过不代表鼠标专项通过。桌面检查及所选项目／冒烟／报告门禁保持不变。

覆盖率按产品源码所属模块展示。八组常规项目的正式报告按规范化源码路径和行号合并，命中取并集，每行只计一次；报告缺失或损坏仍阻塞。该指标仅代表已采集的产品源码，安装版 UI、脚本契约及未采集进程仍单独验收。

共享构建和测试使用 .NET 10。EXE 首次安装及静默升级均检测并补装 x64 Desktop Runtime 和 Web 预览所需的 ASP.NET Core Runtime；MSIX 为每个进程发布已修补的自包含 .NET 10。安装包命名、更新路由和应用标识保持不变。

首次从 .NET 8 迁移的发布必须是完整产品发布：使用 `version:*` 标签，不添加 `update-plugins` 或 `update-plugin-*` 标签。插件补丁不会安装新的系统运行时，也不会替换 Core。

工作流契约检查项目文件激活声明和图标帧。MSIX 打包还检查实际包内的关联参数与图标，安装后的资源管理器激活仍属于桌面验收项。

EXE／MSIX 安装版扩展 UI 报告声称通过时，要求每个已选宿主用例恰好出现一次，包括多语言、壁纸整理、预设、反馈及硬件检查。契约对照必需清单与宿主登记，逐项拒绝缺少或重复的用例；可选真实空闲测试和显式 MSIX 配置阶段仍独立执行。受控反馈夹具不替代真实推理、安装版应用用例或干净机运行时补装。

必需的信息布局用例另覆盖实时替换标签、清空／恢复、完整长文字换行，以及亮暗主题和宽窄窗口下的重开。

扩展屏保预览用例通过真实 Core 启动链路检查八种特效选项、额外信息保存、壁纸／文本渲染和输入后正常退出，也可用 `-Module ScreenSaver` 单独执行。真实空闲等待和会话锁定不在该用例范围内。诊断截图仅使用静态 PNG，不录制 GIF。

共用 UI 测试要求包含 `ProjectActivation` 模块，验证真实 Core/UI 的项目打开链路，不修改日常文件关联。

必需的 `LockScreen.ReadOnlyPreviewAndReopen` 用例在两轮 UI 会话中检查新增标签页、预览／不可用状态和刷新。不设置系统锁屏图片、不打开 Windows 设置；这些持久化系统操作继续排除在无人值守验收之外。

共享真实 UI 测试集新增壁纸整理与效果预设管理用例，详见[测试清单](../../test/README.zh-CN.md#壁纸库)。标准／扩展测试集均包含两项，渠道隔离及冒烟必须通过且无跳过的门禁保持不变。本地源码／编译检查与实际执行 UI 用例分别记录。

两个主入口中相同阶段使用一致的显示名称，包括 `Build Release` 和 `Test Summary`。 Windows 和 Ubuntu 的 run 块均默认使用 PowerShell（`pwsh`），包括打包门禁和汇总。

1. 校验 PR，固定源码 SHA 和版本；Pre-release 另行固定本次发布的渠道选择。使用 Visual Studio MSBuild 与解决方案 Any CPU 映射，完整构建一次 Release，包含两个测试宿主。
2. `package-exe`、`package-msix` 与项目测试并行，消费同一构建。EXE 使用 Inno Setup 6.7.1，MSIX 在独立目录发布自包含程序，不能改变 EXE 输出。`packages-ready` 在最终汇总时要求选中的包全部生成成功，不再阻挡各渠道验收。
3. Release 构建完成后，九组共享项目测试各运行一次，与打包并行，不等待 `packages-ready`。Artifact Tests 仅消费构建产物，不检出源码；预期文案和映射已嵌入测试程序集。`tests-passed`（Tests Passed）先以 `project_results` JSON 输出九组任务结果，再判定是否全部通过，不检出源码、下载产物或重复测试。Summary 读取该输出，不再直接依赖九组任务，仍校验原始报告。各渠道验收只等待自己的包和 `tests-passed`，不等待另一种包；项目测试失败、取消、跳过或结果缺失时不开始安装。
4. `test-exe-acceptance`、`test-msix-acceptance` 调用同一个 `package-acceptance.yml` 模板，每路启动互无依赖的 Smoke、UI Acceptance 两个 job，共四个 job 并行使用独立的全新 GitHub-hosted Windows VM。每个 job 自行检出同一固定源码、下载并核验对应构建与安装包、安装及卸载，分别保留报告。
5. `Summarize-PipelineTests.ps1` 校验两个汇总关卡、各项目及选中渠道的任务结果和原始冒烟/UI 报告（每渠道两份）、TRX/覆盖率、安装生命周期、真实 UI、源码 SHA 和包哈希。包校验、项目测试和冒烟失败／跳过，身份不符或上传／报告缺失仍阻塞。两个工作流仅允许扩展 UI 运行失败及合法的环境跳过；记录真实步骤结果，继续显示 Failed／Skipped，不伪装为通过。未选择商店渠道显示 `NotSelected`，不能算测试通过。
6. Pre-merge 在 PR head 回写 `pre-merge-check`。Pre-release 验收后仍按原规则同步 main/dev 版本，随后 `Draft Release (GitHub)` 和选中的 `Prepare Microsoft Store upload` 独立执行，最后汇总两路产出。

MSIX 打包在检出源码后、下载构建产物前恢复 `~/.nuget/packages`，避免生成的 `bin/obj` 影响 key。独立的 `nuget-msix` 缓存 key 包含依赖文件、SDK 选择及 MSIX 发布配置，依次回退到旧 MSIX 缓存和共享构建缓存；未命中时仍正常执行 restore。

仅 UI job 使用任务级 `continue-on-error`，运行步骤及检查保留失败标记。父流程汇总要求冒烟整个 job（含报告上传）的 `smoke_result=success`，UI 同时失败也不能豁免。另要求 `ui_upload_result=success`，验证上传报告并保留真实 `ui_run_result`；上传失败或缺失仍阻塞。宿主崩溃／超时且尚未写出报告时，运行脚本生成 Failed 诊断报告，记录错误及可用的退出码，不补造用例结果。已有报告不会被替换，本地严格验收仍失败。

子流程的两个独立 job 均固定使用 `windows-latest`，各自拒绝非 GitHub-hosted runner，因此每个 Smoke／UI job 使用独立 Windows VM 和桌面；不要求或承诺云端物理宿主不同。同一台自托管 Windows 上的两个 runner 进程不满足隔离要求。冒烟和 UI 各自安装、配置、卸载，互不等待或复用。冒烟及其清理失败仍阻止整体验收，但独立 UI job 可继续完成并上传诊断报告。需要活动且未锁定的 Default 桌面、Explorer、有效显示器、安装/证书信任所需提升权限、运行库和预置模型。桌面不可用必须明确跳过：冒烟仍阻止门禁，扩展 UI 有上传报告时可不阻塞；不能放宽检测或将跳过算作通过。

EXE UI 使用 `Run-InstallerTests.ps1 -ExtendedUIReportPath ...`，自行安装后对已安装 Core 运行扩展 UI，继续完成生命周期并卸载。它不借用冒烟安装，也不以 Release 目录代替安装体验证。已有安装、AppId 和快捷方式保护仍然有效。

MSIX 使用 `Run-MsixTests.ps1 -PackageArtifact ... -Mode Smoke|UI`，直接安装已有签名包，不重新构建。通过 AUMID 激活 Core，检查 Core/UI 包身份与正常退出，最后卸载并删除本轮证书信任。冒烟覆盖首次自动 UI、同包重装、保留/全新配置和内置壁纸；扩展 UI 在独立安装上执行。

MSIX 入口复用已有 x64 VC AppX 框架；仅可丢弃的 GitHub-hosted CI 在缺失时下载并安装微软签名的框架，本地入口要求提前准备。

`package.json` 绑定渠道、源码 SHA、身份/版本和包哈希。跨 job 只传公开证书，打包 job 删除不可导出的私钥。WAP 会分别签名上传包和侧载包：除 `AppxSignature.p7x`、`AppxMetadata/CodeIntegrity.cat` 外，全部应用载荷必须一致；两个包各自保留哈希。正式身份只允许在可丢弃的 GitHub-hosted CI 上验收，并需本轮新建注册的归属证据；本地日常商店安装保护不放宽。

## PR 和版本规则

Pre-merge 支持同仓功能/修复分支进入 `dev`，以及 `dev → main`。后者必须恰好有一个 `version:major`、`version:minor`、`version:build`、`version:revision`。运行前验证合并快照，回写成功前再次核对 PR head/base/版本；这些值变化后需手动重跑。它始终验收两种安装包，修改 `channel:msstore` 不影响检查结果。

Pre-release 仅接受最新合并的同仓 `dev → main` PR，必须恰好有一个版本标签，且 `main` 仍指向该合并提交。发布流程自行执行完整验收，不读取或要求 Pre-merge 的工作流状态。`channel:msstore` 在本次发布开始时决定发布渠道；本次发布运行期间修改渠道、版本或插件标签，仍会阻止版本写入和草稿。

四个版本标签递增产品 `AssemblyVersion` 对应位置并将右侧归零。`update-plugins` 或 `update-plugin-ui/playerweb/scrsaver/ml/shaders` 保留产品版本及既有插件包/tag 兼容格式，跳过产品版本同步；选择商店渠道时仍生成完整 MSIX。

发布元数据从正式发布、草稿和组件清单分配 `YYMMRxx` 构建号；草稿占用的号码仍保留，每月上限 R99。所有 GitHub 发布继续附带独立 `app_comp_manifest.json`。旧发布无清单时可以先完整发布建立基线；仅插件发布要求已有正式清单。

Store 包版本独立于 `AssemblyVersion`：`2611R02` 映射为 `1.2611.2.0`，产品第四段或仅插件更新也会递增。选择 `channel:msstore` 时填写 **msstore_current_version**：Partner Center 中已上传的最高包版本，包括待提交／待发布的版本；仅首次上传填写 `0.0.0.0`。符合现有格式的商店构建号与 GitHub 历史一起参与下一个 `YYMMRxx` 的分配。准备和最终导出均检查新版本高于此输入，不调用商店 API；手动上传前须再次核对实际最高版本。

版本同步仅在 `main` 修改版本字段并创建版本提交，再通过 `--no-ff` 将更新后的 `main` 合入最新 `dev`。`dev` 保留自身开发历史，同时接收同一个 main 版本提交及 main 独有改动。本地两条提交历史准备成功后才原子推送 `main`、`dev`，不强推或绕过保护。文本冲突块采用 main（`-X theirs`）；仍未解决的冲突路径按 main 的文件版本或删除状态处理。dev 中不冲突的改动保留，包括同一文本文件内其他不冲突的块，不将整个 dev 文件树覆盖成 main。Git 操作失败时撤销本轮待提交合并；推送拒绝仍不推进两条远端分支，并阻止草稿。重跑复用 main 版本提交，已完成的合并不重复创建；`RELEASE_PAT` 需要符合仓库规则的写入权限。

## GitHub 草稿与商店手动上传

已合并 PR 的精确 `channel:msstore` 标签选择商店输入校验、正式 MSIX 打包／安装验收和 `export-msstore`。未选择时跳过这些步骤，`msstore_current_version` 留空即可。GitHub 草稿和商店导出共享既有验收／版本同步门禁，彼此独立执行。包校验、项目测试和冒烟门禁，以及扩展 UI 的现有 CI 策略保持不变。

GitHub 保留原 EXE/插件的发布 tag 和更新资产，不额外创建 MSIX 专属 GitHub Release，保持现有客户端更新选择逻辑。草稿不会自动公开或标为 latest。

流水线生成正式商店身份的包，并以载荷相同的测试签名侧载包执行安装验收。`Export-StoreUpload.ps1` 再检查源码 SHA、产品／包版本、身份、哈希和载荷一致性。已验收的 `.msixupload`／`.appxupload` 保留在 **package-msix**；**store-upload** 包含各语种 Markdown、引用的截图、`listings.json`、材料哈希、`store-upload.json` 和中英文 **UPLOAD.md**，引用原包而不重复存储大文件。侧载 `.msix` 和 `acceptance.cer` 用于验收，不用于商店上传。

从同一次运行下载 **package-msix** 和 **store-upload**。打开 Partner Center 中的产品，在“程序包”上传 **UPLOAD.md** 指定的文件，再复制各语种文案并上传截图。`listings.json` 仅供参考，不是门户 CSV 导入模板。检查分级、隐私、价格、市场和发布设置后手动提交。流水线不连接 Partner Center，不创建、上传、认证或发布商店提交，无需 Entra 租户、工作／学校账号、client ID 或 client secret；旧自动提交脚本已删除。

已审查输入继续维护在 [resources/store](../../resources/store/README.zh-CN.md)：`listings/<locale>.json`、`releases/<计算后的产品版本>.json` 和 `screenshots/`。准备阶段提前检查，最终导出使用同一固定源码快照。首次上传（`0.0.0.0`）的条目更新说明留空，可阅读 Markdown 保留版本说明；旧 job rerun 仍使用原材料。

## 补充检查与版本标签

Pre-merge 默认排除分类为 `Integration` 的 ML 测试，勾选 **Also run real model inference tests** 可纳入；Pre-release 始终包含。常规 ML 测试需要预先准备模型，不下载模型，文件缺失时记录跳过；选中的测试存在跳过会阻塞工作流。完整 UI 的 ModelInference 用例缺少模型时直接失败。本地运行常规模型集成测试：

```powershell
dotnet test src/VirtualPaper.ML.Test/VirtualPaper.ML.Test.csproj --configuration Release --filter "TestCategory=Integration" --settings src/test.runsettings
```

两个安装包渠道的扩展验收还强制要求四项 `HardwareAcceleration` UI 用例齐全：延迟到重启生效的启动策略、软件模式 Web/绘图链路，以及实际 CPU/请求 GPU 的超分与风格迁移后高清处理。模型必须随包提供，包括 AdaIN 外部权重。报告区分 GPU 成功执行和 CPU 回退；不支持 GPU 的硬件可验证正常回退，但不能记为 GPU 执行成功。详见[硬件加速 UI 验收说明](../../test/README.zh-CN.md#硬件加速)。

已关闭、已合并或 fork PR 的输入会被拒绝，且不改变之前的检查状态。对于有效的未合并 PR，工作流在其 head SHA 上设置 `pre-merge-check: pending`。写入成功或失败之前，会再次核验 PR 提交、目标和版本标签。状态属于 PR 提交，而非手动运行表单所选分支。参阅 [GitHub commit status API](https://docs.github.com/en/rest/commits/statuses)。

PR 有新提交后需要手动重跑：旧 SHA 的成功状态不能满足新提交的必需检查。修改标签不会触发运行；修改版本标签后应重跑 Pre-merge。发布渠道和插件标签由 Pre-release 独立选择，修改它们无需重跑 Pre-merge。

运行过程中修改 PR、目标提交或版本选择，会阻止检查成功。手动取消可能留下 pending 状态，合并前需重新运行。

## 版本标签

| 标签 | 递增位置，其右侧字段归零 | 从 `0.5.2.0` 递增后的结果 |
| --- | --- | --- |
| `version:major` | 第一位 | `1.0.0.0` |
| `version:minor` | 第二位 | `0.6.0.0` |
| `version:build` | 第三位 | `0.5.3.0` |
| `version:revision` | 第四位 | `0.5.2.1` |

这些标签控制四段产品版本。缺失或存在多个版本标签都会阻止发布；不再根据来源分支决定递增位置。

独立插件更新使用 `update-plugins` 或 `update-plugin-ui/playerweb/scrsaver/ml/shaders`，保留既有插件构建号和兼容客户端的标签格式。带有插件更新标签时，产品版本保持不变，也不创建产品版本同步提交。`dev → main` PR 仍需恰好选择一个四段版本标签。

产品版本同步仅修改 `src/VirtualPaper/VirtualPaper.csproj` 中的 `AssemblyVersion`、`packaging/inno/setup.iss` 中的 `MyAppVersion`/`MyAppVersionText`，以及 `README.md` 的版本徽章。`.sln` 没有产品版本，`app_comp_manifest.json` 是生成产物。main 的版本提交合回 dev，不再单独生成 dev 版本提交；下一次 dev 合入 main 时沿用这段共同的发布历史。

组件清单仅生成一次，供发布附件和插件补丁复用，并通过 `GITHUB_TOKEN` 获取；网络、权限、下载或解析错误会停止发布。历史发布缺少清单时，可通过完整发布建立基线；插件补丁必须有有效的已发布基线，已有清单损坏时不得退回无基线处理。完整发布更新所有随包插件构建号，插件发布仅更新选定项。月内序号达到 R99 后停止，新月份重新开始，构建机器时钟落后于历史编号时也会报错。

若版本同步或一路产出已成功，而后续步骤失败，应在原运行选择 **Re-run failed jobs**。匹配的 GitHub 草稿可重用，商店导出为离线操作。版本同步已推进 `main` 后，不要重新启动整个工作流。

## 仓库配置

带 `channel:msstore` 运行 Pre-release 前核对以下公开身份，并填写运行输入 `msstore_current_version`。缺失或无效时在构建／版本同步前失败；Pre-merge 仍使用独立测试身份。

四项公开标识填写到 [packaging/msix/StoreIdentity.json](../../packaging/msix/StoreIdentity.json)，本地／CI 商店打包和离线导出共用该默认配置。公开的 `MSSTORE_*` 环境变量仍可覆盖，不使用身份验证凭据。

| 名称 | 类型 | 内容 |
| --- | --- | --- |
| `StoreId` / `MSSTORE_APPLICATION_ID` | JSON／可选 Repository variable 覆盖 | 产品 Store ID |
| `IdentityName` / `MSSTORE_IDENTITY_NAME` | JSON／可选 Repository variable 覆盖 | Package/Identity/Name |
| `Publisher` / `MSSTORE_PUBLISHER` | JSON／可选 Repository variable 覆盖 | Package/Identity/Publisher |
| `PublisherDisplayName` / `MSSTORE_PUBLISHER_DISPLAY_NAME` | JSON／可选 Repository variable 覆盖 | PublisherDisplayName |

Pre-release 不读取商店 API 身份验证变量或密钥。`msstore_current_version` 是每次运行的输入，不是密钥。当前产品已上架，应填写实际已上传的最高包版本，不是产品 `AssemblyVersion`，也不能填首次上传的占位版本。

- 为 `main` 要求 PR 和 `pre-merge-check` 状态。若 `dev` 也应仅允许 PR，请配置相同保护。若允许直接推送到 `dev`，推送不会触发这些手动工作流；Pre-merge Check 仍要求一个未合并的 PR。
- 删除 `Check Source Branch`、`ci-check/pre-publish-tests` 等过时的必需检查，新工作流不再提供这些状态。
- 可考虑要求 PR 分支与目标分支保持最新，目标分支变化后重新运行检查。
- `RELEASE_PAT` 必须允许版本同步机器人在仓库规则下更新 `main` 和 `dev`。`dev` 需要允许 main 合回产生的合并提交；若启用线性历史限制，应为机器人设置适当豁免或调整该规则。权限不足时同步失败，工作流不会通过强制推送绕过保护。
- 一次性创建四个固定的 `version:*` 标签。
- 修改本地工作流不会删除远端 `release`、`bugfix` 等旧分支。确认没有未合并工作后再单独清理。

保留四个 `version:*` 标签，并添加 `channel:msstore`。分支规则要求 `pre-merge-check`，旧检查名称另行移除。修改本地文件不会远端创建标签或修改保护；工作流运行期间不要手动创建同名 tag 或发布草稿。

## 报告和本地验证

工作流契约还会运行 `test/Test-LegalDocuments.ps1`，检查全部语种离线说明、章节标识、链接、界面文案与声明原文。产物测试检查随包文件字节，MSIX 校验要求完整法律文档。文档公开后，另行在 Partner Center 配置公开的隐私政策 URL。

跨版本升级使用独立本地入口 `test/Run-UpgradeTests.ps1`，输入两个源码／安装包快照及各自匹配的测试工具，不替代强制同包覆盖安装，也不触发工作流。区域格式／字体用例纳入原有真实 UI 清单；准备方式与截图检查见[测试指南](../../test/README.zh-CN.md)。

原始报告使用 `test-results-*`，汇总使用 `test-summary-*`/`release-test-summary`。`store-upload.json` 记录源码 SHA、正式身份、产品／商店包／基线版本、包和材料哈希，明确 `Uploaded=false`。包／交接材料／汇总保留 30 天，构建／原始报告保留 7 天；上传支持覆盖重试，下载保留摘要校验。交接产物缺失会阻塞最终汇总。

运行 `pwsh -NoProfile -File .github/scripts/validate-test-workflow.ps1` 验证 DAG（打包 → 全部共享项目测试 → 渠道子流程）、固定 hosted VM 隔离、独立冒烟/UI、严格报告失败/跳过/缺失、包载荷、版本同步、插件包，以及商店材料离线校验、包引用和版本门禁。它不安装应用，也不连接 Partner Center/GitHub。完整本地入口仍为 EXE 的 `test/Run-Tests.ps1` 和 MSIX 的 `test/Run-MsixTests.ps1`，详见[测试说明](../../test/README.zh-CN.md)。

该入口同时运行语言生成契约：清单／key／占位符一致性，UI/Core/Common/安装器/MSIX 输出，临时第三语种，过期输出检测和源目录保护。两个渠道共用[语言清单与文案](../../localization/README.zh-CN.md)。包体检查核验实际应用翻译及 MSIX 语种声明，不能用框架卫星资源目录代替产品翻译覆盖。

资源载荷契约还拒绝不完整／过期的 UI 字典及缺失的 Core/Common 资源；产物 runner 在运行 TRX 测试前检查真实 Release 资源，已安装 EXE 与最终 MSIX 使用同一严格校验。真实 UI 用例遍历全部语种，并增加德／法／俄语布局样本。法语安装为本地／手动可选入口，不改变 CI 必需的默认中英文冒烟顺序。

默认壁纸组维护在 `resources/UserDefaults`，随共用 Release 输出交付 EXE 与 MSIX。Core 测试验证配置部署和追加合并不会覆盖用户数据，Artifact Tests 用内嵌预期校验交付配置。已注册的扩展 UI 用例 `Library.WallpaperLoop.ManageAddAndClose` 仅验证编辑，沿用现有 UI 验收策略。
