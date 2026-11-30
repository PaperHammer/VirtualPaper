# 架构说明

## 运行时视图

```text
VirtualPaper.UI (WinUI 管理与创作界面)
        │ gRPC / 命名管道客户端
        ▼
VirtualPaper (WPF 后台核心进程)
        │ 创建、控制、暂停或销毁
        ├────────► VirtualPaper.PlayerWeb (Web/视频播放)
        ├────────► StaticImg / Shader 相关运行时
        └────────► VirtualPaper.ScreenSaver
```

`VirtualPaper/App.xaml.cs` 是后台核心的组合根，注册壁纸控制、显示器、播放策略、更新、原生系统服务和各 gRPC Server。`VirtualPaper.UI/App.xaml.cs` 是前端组合根，注册各 Panel、ViewModel、gRPC Client、文件加载器和创作运行时。

## 依赖方向

整体依赖可概括为：

```text
UI / Panels / Workloads
        │
        ├──► UIComponent ──► Models ──► Common
        ├──► Grpc.Client ──► DataAssistor / Grpc.Service
        └──► PlayerWeb.Core / ML / Shader
```

维护时应尽量保持底层共享项目不反向依赖具体页面。跨进程能力通过客户端接口暴露，页面和 ViewModel 不直接操作后台核心实例。

## 壁纸播放状态

Core 中的播放状态分为判断、调度和执行三部分：

```text
PlaybackCoordinator ──► IWallpaperPlaybackPolicy.Evaluate(屏保是否运行)
        │                         │
        │                 WallpaperPlaybackState 列表
        ▼                         │
IWallpaperControl.ApplyPlaybackStates ◄──┘
        │
        └──► 当前播放器的播放、静音与视差控制
```

`WallpaperPlaybackPolicy` 根据手动状态、锁屏、远程会话、电源及前台应用规则计算结果，不引用壁纸主控、播放器或屏保服务。`WallpaperPlaybackState` 通过显示器 ID 限定作用范围；ID 为 `null` 表示全部播放器，某项状态为 `null` 表示保持该项不变。暂停规则同时要求静音，“仅在桌面播放声音”不会覆盖暂停决定。结果按原有规则顺序执行，每次判断拥有独立列表。

`PlaybackCoordinator` 负责周期调用：没有运行中的壁纸时跳过判断，将当前屏保运行状态作为输入，再把整批结果交给主控。主控每批只获取一次播放器快照，按原顺序合并每个播放器适用的全局与单屏状态，后出现的非空字段覆盖前值，再执行最终的播放、音频和视差操作，每项最多一次。状态只在本轮合并，不跨轮缓存。Core 启动时启动调度任务，退出时先取消并等待任务结束，再释放服务，避免退出后的状态调用。

屏保服务本身也依赖壁纸主控，因此不让主控反向依赖屏保或调度器。`PlaybackStatus` 仍用于手动播放、暂停和静音及托盘通知；Normal/Loop 模式的管理不属于这条状态判断链路。

## 壁纸播放模式

`WallpaperControl` 仍是播放入口和播放器的唯一管理者，只依赖非泛型 `IWallpaperPlayModeFactory` 统一创建入口。Core 统一通过 `SetWallpaperAsync` 接收 `WallpaperModeRequest.Normal` 或 `WallpaperModeRequest.Loop`，主控不再直接依赖 Normal 或 Loop 专属工厂。现有 RPC `SetWallpaper` 在服务端转换为 Normal 请求后进入同一条链路，客户端协议保持兼容。

`WallpaperPlayModeFactory` 根据创建请求分发给 `NormalModeFactory` 或 `LoopModeFactory`。两个专属工厂继续实现 `IWallpaperPlayModeFactory<TRequest>`，统一异步创建并返回 `IWallpaperPlayMode`。Normal 使用已经准备好的播放数据，保留用户选择的运行类型、效果路径和预览意图；Loop 使用分组 ID。工厂都不持有主控或播放器，库解析通过独立的 `WallpaperLibraryResolver` 完成，不引入反向依赖。

`SetWallpaperAsync` 在工厂创建前登记待处理请求，关闭目标或释放主控会取消创建和等待播放器锁的请求。同一目标的新请求会取消尚未接管播放器的旧请求，独立显示器之间互不影响；工厂忽略取消而晚到的模式仍会被释放。创建成功后，在同一把模式锁内从待处理请求交接为播放会话，再由内部 `ApplyPlayModeAsync` 接管模式的停止和释放；创建失败不改变原有播放会话。原有播放器执行逻辑在此内部方法中复用，从模式读取 `WallpaperPlayRequest`，然后创建、更新或嵌入播放器并保存布局。`LoopMode` 保存组内启用 UID 的顺序快照，通过异步解析方法取得播放数据；取片按本次顺序或随机规则选择，每个成员最多检查一次，跳过缺失、损坏或运行类型未知的素材。取片被取消时不推进位置，也不会把晚到的解析结果应用到桌面。模式按需实现 `IWallpaperPlayModeRunner`：首次应用后，主控注入通用的 `IWallpaperPlayModeContext`，并在线程池启动模式的 `RunAsync` 任务，随模式停止一起取消。LoopMode 自己负责顺序/随机、计时、上一张/下一张、暂停/继续和失败暂停；普通模式无需后台运行能力。上下文提供通用播放器操作与通知；播放器恢复完成通过每个会话自己的 `PlayerRestoreCompleted` 事件发布，在模式锁外调用订阅者。LoopMode 初始化时订阅，停止或释放时退订，旧上下文的迟到通知会被忽略。`IWallpaperPlayModeRunner` 只保留初始化与后台运行，不定义恢复钩子。计时使用可注入的 TimeProvider，暂停、继续和手动下一张会使旧计时失效；LoopMode 的准备回调在主控取得播放器锁后再次核对计时版本，避免延迟任务重复切换。

Core 注册的 `LoopModeFactory.CreateAsync(groupId)` 从用户配置读取分组，首次取片时委托 `WallpaperLibraryResolver` 扫描 `WallpaperLibraryDirectories` 定义的库根目录，以基本元数据中的 UID 定位成员，不依赖 UID 与目录名一致。扫描属于模式的取消生命周期，查找快照只由当前模式持有，不建立全局缓存。解析器统一处理目录定位、元数据读取、UID 校验与当前库路径，重复 UID 优先采用普通用户库，整体迁移后仍可解析。图片和动图使用普通图像运行时，视频和 Web 使用各自运行时，这些默认选择规则保留在 Loop 工厂中，不触发深度推理。解析只读素材和元数据，运行配置由主控按实际布局加载或创建；已有配置不会被默认值覆盖，创建失败不会删除已入库的素材目录。切换间隔与随机选项属于本次运行请求；间隔默认 300 秒，可设置 1–86400 秒；分组文件不保存显示器、布局或本次计时状态。

主控用会话列表管理当前模式，待处理请求和接管后的会话使用同一个 `WallpaperModeTargetScope`：`Per` 每个显示器一个目标，`Duplicate` 和 `Expand` 各自使用一个共享目标。添加新会话前统一移除重叠目标，保证同一目标只保留一个模式；切换到共享布局时替换所有单屏模式，切回单屏时移除共享模式。更换失败且旧播放器仍在运行时保留旧绑定，复制布局部分成功时保留实际已生效内容的绑定。

用户关闭目标时先移除模式并取消待完成的加载，再关闭播放器；关闭共享目标会关闭整个布局。模式停止统一使用 `StopPlayModes`，调用方通过 `PlayModeStopScope` 明确选择全部、指定目标或仅失效会话，移除后在锁外取消并释放模式。内部替换与 WorkerW 重建只关闭播放器，避免误停当前模式。单屏布局重建及复制布局会并行启动各屏进程，整批启动结束后再按顺序挂接和登记，最后统一通知并保存一次布局。个别屏幕失败不阻止其他屏幕成功；已取消、已退出或已移除显示器上的候选播放器不会登记。重建完成前保留模式的加载状态，避免中途清理其他仍待登记的模式。显示器移除和主控释放会清理对应模式；普通模式失去最后一个播放器时也会回收，轮播模式保留以供后续调度。RPC 通过统一入口启动模式，后续使用 `GetPlayMode<IWallpaperLoopMode>` 取得当前模式，直接调用上一张/下一张、随机选项、暂停/继续、停止与状态查询；WallpaperControl 不实现这些轮播命令。暂停只停止轮播计时，手动下一张在暂停时仍可使用；继续后等待完整间隔，不补执行错过的切换。停止轮播将模式转换为普通模式，保留现有播放器和特效；切换失败时暂停并反馈，避免无限重试。运行状态通过独立的 PlayModeChanged 流通知界面，不复用会触发布局保存的 WallpaperChanged 通知。浮窗按选中的显示器控制目标，关闭时解除事件与刷新任务，已经发出的操作由独立的两分钟超时范围负责收尾。轮播运行状态持久化尚未接入，现有分组与布局文件格式保持不变。

顺序播放的上一张按组内顺序倒退并循环；随机播放按启用项数量避重：1–4 项仅排除当前项，5–6 项优先避开最近 3 次，7 项及以上优先避开最近 5 次；正常情况下至少留下两个候选。最近播放按实际生效事件记录，上一张/历史前进也计入；失效候选被跳过后，按较早播放的顺序放宽历史限制，当前项始终最后考虑，只有它可用时继续保留它。随机模式的上一张沿实际播放历史回退，下一张优先前进已有历史，走到末尾再重新随机选择。历史只记录实际生效的壁纸，最多保留最近 256 项，不保存到分组文件。随机选项可在启动前选择，也可运行中修改；修改播放顺序保留当前壁纸与暂停状态，重新计算完整切换间隔。缺失的历史项会被跳过，已无可回退内容时不会暂停当前播放或改变计时。

选片按需提供下一候选，不缓存跨切换的候选队列。顺序播放直接计算下标；随机播放仅按实际尝试记录索引交换，不预先分配或打乱整个分组。锁内只读取游标及最多 256 项历史、5 项近期记录，素材解析在锁外执行。本次已确认不可用的成员不会重复读取，下次选片重新检查；临时记录仅属于本次调用，不持有播放器或注册事件。

播放策略经主控按显示器合并后，通过上下文的 `IsPlaybackPaused` 与 `PlaybackStateChanged` 通知模式。主控不实现轮播计时；LoopMode 将策略暂停与手动/故障暂停分开，任一原因存在即停止计时，策略恢复不能解除手动或故障暂停，恢复后等待完整间隔。独立屏分别处理；复制布局的全部现存播放器暂停时才停止共享计时，跨屏按实际播放器处理。静音及视差暂停不影响计时，重复策略结果不重新计时。上下文初始化读取最新暂停快照，停止/释放时退订，旧上下文迟到通知无效；策略缓存只保存显示器 ID 和布尔值，更新时清理已断开的 ID。播放器暂时退出但模式仍在时，协调器继续评估规则，避免策略暂停后无法恢复。定时选片在异步解析结束后再次检查轮次，过期结果不应用也不消耗候选位置。

## 壁纸运行时选择

创作工作区通过 `IRuntimeFactory` 请求适合文件类型的运行时。当前 `Workloads.Entry/RuntimeFactory.cs` 的映射为：

| 文件类型 | 运行时 |
| --- | --- |
| `FDesign`, `FImage` | `StaticImg.MainPage` |
| `FWebDesign` | `WebBackdrop.MainPage` |

运行时创建后调用 `Initialize(file, type)`。新增创作文件类型时，需要同时检查文件类型识别、项目文件加载器、DI 注册和运行时工厂映射。

## 依赖注入与服务定位

两个主要进程分别构建自己的 `ServiceProvider`。部分 WinUI 控件通过 `AppServiceLocator.Services` 获取 ViewModel 或窗口服务，例如 `WebFileTreeControl` 获取瞬态 `WebFileTreeViewModel`。这意味着：

- 控件只能在服务定位器完成初始化后创建；
- 新增 ViewModel 时必须在对应进程的 `App.ConfigureServices` 中注册；
- 瞬态 ViewModel 的状态归控件/页面实例所有，单例 ViewModel 则需注意跨页面残留状态；
- 单元测试应优先构造 ViewModel 及其依赖，减少依赖全局服务定位器。

## 项目文件加载

管理 UI 注册多个 `IProjectFileLoader`：图片、设计文件和 Web 项目加载器，再由 `ProjectFileLoaderRegistry` 选择。文件加载器负责把磁盘文件转换为工作区可消费的项目；运行时工厂负责创建实际编辑界面，两者职责不同。

## 主 UI 硬件加速策略

`UiHardwareAccelerationEnabled` 默认开启，通过现有设置服务持久化。RPC 使用可选字段：旧响应缺少字段时按开启处理，旧客户端保存时省略字段则保留服务端已有值。`VirtualPaper.UI` 启动后创建唯一的 `UiHardwareAccelerationPolicy`，固定本次 UI 会话的偏好；性能页只更新保存值，并在它与启动值不同时提示下次启动主界面生效。

`UiWebViewEnvironment` 统一创建 UI 使用的 WebView2 环境并复用同一分区的初始化任务。UI 数据目录位于原 WebView2 根目录的 `UI/GPU` 或 `UI/Software` 下，Markdown 预览再使用独立子分区。软件模式增加 `--disable-gpu` 启动参数；按模式隔离目录可以避免重开 UI 时旧浏览器进程尚未退出造成选项冲突。桌面播放器与屏保不消费 UI 策略，继续使用原有目录。

主 UI 的依赖注入从同一启动策略创建 `InferenceDevicePolicies`，分别管理超分辨率、风格迁移和深度估计。关闭加速时，保留 CPU 任务与分块并发，不展示 GPU 选择或推理后端。开启后，新建超分任务默认勾选「使用 GPU 加速」，风格迁移禁用自身 GPU 选项并单独提供后续高清处理的 GPU 选择。深度图沿用既有界面、生成流程和设备策略，不新增选项。推荐说明由已验证的模型策略提供，不在启动时在线跑分。选项依据本次启动的策略显示，保存但尚未重启生效的全局开关不会改变它们。

超分和风格迁移的任务数据保存只读的设备选择快照，后续更改或重开新建面板不影响已提交任务。`WithPreference` 派生不可变偏好，同时共享同种模型本次 UI 会话内的 GPU 故障记录；显式选择 CPU 不会因为此前 GPU 故障而被误标为回退。两种任务通过同一个 `IInferenceModelProvider<ISuperResolution>` 获取模型租约：`InferenceModelPool` 允许同设备任务复用同一模型，保留 CPU 并发；不同设备选择需要等待所有当前租约释放后，在后台释放旧模型并创建新实例，不同时驻留两套后端。等待可取消，模型创建失败不会遗留不可用实例，关闭池时正在使用的模型由最后一个任务释放。GPU 会话禁用内存模式并采用顺序执行，同一个会话的完整模型调用串行化，超分 Tile 也不并发使用该会话。模型的 `LoadModel/Run` 与 RPC 保留原接口；继续使用现有 FP32 模型，不提供处理档位。

深度模型通过单例 `IDepthEstimateFactory` 创建，由生成流程的 `using` 释放；根 DI 容器不再解析并长期跟踪可释放的瞬态模型。每个实例仍使用共享的深度设备策略。`DepthMapCache` 只缓存最近一个模型的 SHA-256，按完整路径、长度、最后写入时间和创建时间失效；缓存访问在现有生成门控内串行执行，文件读锁阻止计算期间写入/替换。源图片仍每次计算内容哈希，生成文件名和原有缓存键保持兼容。受管理的模型文件更新后需改变文件指纹；同时刻意保留全部元数据的外部字节改写不属于此缓存的失效保证。

当前内置 AdaIN 图与原生 ONNX Runtime 1.20.0／1.23.2 的 DirectML Reshape 路径已验证不兼容，固定形状及图优化设置不能消除错误。`AdaInModelCompatibility` 仅对该图 SHA-256 和实际原生运行库版本组合（通过 OrtEnv 查询，不能使用 C# 绑定程序集版本）直接选择 CPU，省去首次 GPU 失败；CPU-only 会话保留 CPU 并发；主动优选 CPU 或已知不兼容均显示 CPU 处理。在 GPU 偏好下，其他图或运行库版本继续尝试 GPU。兼容限制不修改全局设置，也不禁用其他模型的 GPU 策略。

`OnnxInferenceSession` 在初始化时只针对明确的 DirectML／设备故障创建 CPU 会话；执行时还处理 ONNX 原生 `RuntimeException`（算子兼容错误可能没有设备名），释放旧会话并完整重试本次模型调用一次。取消、明确的无效参数／模型错误和普通文件错误继续向调用方传播；CPU 重试仍失败则直接返回错误，不再次重试。每种模型的 GPU 故障记录保留到本次 UI 退出，避免重复尝试故障设备。`InferenceState` 分开记录全局许可、实际设备和选择原因（关闭、CPU 偏好、模型不支持、GPU 偏好或 GPU 故障）；只有 GPU 故障才标记 CPU 回退。任务卡片通过阶段订阅累计 CPU／GPU，混合任务显示 CPU + GPU，并保留故障回退说明；关闭硬件加速时隐藏设备状态，阶段结束解除订阅并保留结果状态。风格迁移的后续超分失败只重试超分，不重做已经完成的风格迁移。

## 主 UI 界面动画

主 UI 的“性能 → 界面动画”统一控制导航、主题切换、壁纸卡片、智能演示及接入共享样式的控件过渡。沿用 `NavigationAnimationsEnabled` JSON/RPC 字段以保留旧偏好；界面和 ViewModel 使用 `InterfaceAnimationsEnabled` 表达扩大后的范围。`UiAnimationPolicy` 合并应用偏好与 Windows 动画设置，`UiAnimation` 将系统通知调度回 UI 线程，关闭 UI 时解除监听。

需要动画控制的组件显式实现 `IUiAnimationController.SetAnimationsEnabled(bool)`。`UiAnimation.Attach(this)` 仅绑定该组件的 Loaded/Unloaded：加载时订阅策略并立即应用当前值，卸载时释放订阅。策略变化只通知已注册组件，不扫描页面、不反射查找子控件，也不为普通页面或窗口宿主安装通用行为。`ArcWindow` 按窗口关闭生命周期释放订阅。

组件自己停止、恢复动画并呈现最终状态：壁纸库维护当前已实现卡片的动画对象，对比滑块和智能演示管理自身时间线。`ArcExpander` 位于 `VirtualPaper.UIComponent.Layout`，XAML 统一使用 `layout:ArcExpander`。它保留 WinUI 原生模板与交互，只访问自己明确的模板根、标题和箭头；`ArcContentDialog` 只适配自身的 Container 模板根。二者使用的状态管理器仅处理当前组件自身的有限过渡，不递归查找内容区；持续加载反馈不受影响。Expander 复用静态箭头，卸载只清理模板接入和菜单租约，不重新启用箭头动画；重新加载时再应用当前策略。它显式管理自己的菜单；共享菜单在最后一个使用者释放后恢复原值。新增含动画的组件应实现接口并管理自己的动画、菜单与卸载清理。

动画偏好与硬件加速偏好互相独立，动画设置立即生效；WinUI 合成器继续使用框架的硬件加速能力。关闭产品中的硬件加速不会强制 WinUI 合成器改用软件渲染，也不会关闭界面动画。

## 文件变化与保存

共享的 `VirtualPaper.Common.Utils.ProjectSystem` 提供文件系统监听和文档状态跟踪。WebBackdrop 在其上增加 `ProjectFileManager`：

1. 监听项目目录中的创建、修改、删除和重命名；
2. 对频繁修改事件做 150 ms 合并；
3. 同步 `.vpw` manifest；
4. 跟踪编辑器脏状态，区分重载和外部修改冲突；
5. 忽略原子保存临时文件与调试生成的 `wp_metadata_basic.json`。

保存路径涉及磁盘、编辑器缓冲区和 manifest 三种状态。修改此链路时，应验证正常保存、另存为、外部覆盖、外部删除、重命名及未保存冲突。

## 壁纸元数据路径

壁纸包内的 `wp_metadata_basic.json`、`wp_metadata_runtime.json` 从文件格式版本 19 起保存相对于各自 JSON 文件的路径。例如基本元数据的 `FolderPath` 为 `.`，`FilePath` 为 `assets/image.png`；位于显示器/运行类型子目录中的运行元数据可通过 `../..` 引用壁纸目录。读取统一使用 `WpBasicData.Load/LoadAsync`、`WpRuntimeData.Load/LoadAsync`，在内存中还原为绝对路径，供 UI、RPC 和播放器使用；不要直接反序列化后把相对路径交给文件 API。旧版绝对路径仍可读取，再次保存时写入新格式。

壁纸库右键“升级”会将格式 18 的基本元数据及各显示器/运行类型的运行元数据原地转换为 19，保留 UID、素材、缩略图、深度图和效果文件，不重新导入媒体或改写 Web 工程清单。解析或保存失败会返回错误；正在播放或预览的壁纸仍按现有规则拒绝升级。

版本分流由 Core 的 `WallpaperMetadataMigrator` 集中处理，`WallpaperControl` 只负责调用和保留低于 18 的旧版重建入口。迁移按版本逐步执行，当前为 `18 → 19`；当前格式直接返回，非法版本和高于程序支持范围的版本会报错。后续格式变更需增加明确的迁移步骤，不将未知版本当作兼容格式。迁移保存显式指定该步骤的目标版本，先保存运行元数据，最后更新基本元数据；保存成功后才更新内存版本。写入中断可能留下部分已升级的运行元数据，此时基本版本仍为旧版，再次升级可继续执行。

设置中的壁纸库根目录和全局显示器布局记录属于本机状态，保留实际路径。临时编辑器/预览文件若跨磁盘引用外部素材，Windows 无法表示为相对路径，因此保留外部绝对引用；完整壁纸目录内部的路径均使用相对路径。Web 工程的 `project.json` 入口和预览图字段本身已是相对路径。

## 测试与发布边界

本地完整入口为 `test/Run-Tests.ps1`：校验工作流契约，通过 MSBuild 重构建完整 Release 解决方案，并行运行 8 个项目测试，再编译 Inno Setup 安装包，英文安装、首次启动并保留配置和壁纸、同包中文覆盖安装、验证原配置保留及全新配置中文初始化，再对安装后的 Core/UI 执行一次扩展真实交互测试，最后卸载和汇总。应用测试保持真实多进程通信，不直接以独立 UI 替代 Core 启动链路。

Pre-merge Check 和 Pre-release 均只允许手动触发。发布流程会对设置新版本后的构建和安装包重新验收，只有选中测试全部执行通过，才同步版本并生成发布草稿；桌面跳过也会阻止发布。详细边界见[测试说明](../test/README.zh-CN.md)与[工作流说明](../.github/workflows/README.zh-CN.md)。
