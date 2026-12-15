# 曝光点击 · .NET 10 Windows 版

解决方案为 `ExposureClick-v2.sln`，启动项目为 `MainClient`。主程序使用 WPF，浏览器进程 CefClient 继续使用 WinForms。两者均使用 `net10.0-windows` 和 `win-x64`。解决方案可以独立构建，无需原工程的 `Build` 或 `packages` 目录。

六个测试项目、测试脚本、[任务管理组件说明](TaskManagement.md)和[Android、iOS、PC 任务分析](PlatformPerformanceReview.md)都在 `Tests` 目录下。下文的路径和命令均以 `ExposureClick-v2.sln` 所在的根目录为准。

[浏览器专项分析与实测结果](BrowserRuntimeReview.md)记录了三端设备参数、并发控制、页面资源占用和缓存回收实验。

## 自定义标题栏与思源黑体预览版

MainClient 使用 [MaterialDesignThemes 5.4.0](https://www.nuget.org/packages/MaterialDesignThemes/5.4.0) 的 Material Design 3 浅色主题和 [Prism.DryIoc 9.0.537](https://www.nuget.org/packages/Prism.DryIoc/9.0.537)。Prism 9 采用社区或商业许可，使用前请核对 [官方许可条件](https://cdn.prismlibrary.com/downloads/prism_license.pdf)。

`App.xaml.cs` 中的 `PrismApplication` 创建主窗口，DryIoc 管理服务、视图模型及 HTTP 客户端工厂。两个视图模型采用 `BindableBase`，界面操作通过 `DelegateCommand` 和 `AsyncDelegateCommand` 绑定。浏览器进程不依赖这两个界面库。

主窗口内的标题栏、导航、表单、数字和日志使用 [Adobe 思源黑体简体中文版 2.005R](https://github.com/adobe-fonts/source-han-sans/releases/tag/2.005R)。常规体和粗体嵌入主程序集，目标电脑无需安装字体。发布时保留 `Fonts\LICENSE.txt` 中的 SIL Open Font License 1.1。浏览器页面仍按网页自己的字体设置渲染。

以下命令生成独立的预览目录。启动 `Build\AuroraPreview\曝光点击.exe` 时程序从同目录读取设置，首次启动自动生成默认配置。原有的 `publish` 目录保持不变。

```powershell
dotnet publish .\MainClient\MainClient.csproj -c Release -o .\Build\AuroraPreview
```

## 主窗口与项目结构

在 Visual Studio 中打开 `MainClient/Views/MainWindow.xaml` 编辑主窗口。三个设置页和可选的共享缓存统计页是独立的 XAML 用户控件，左侧页签样式和应用标志在 `MainClient/Themes/Navigation.xaml`，表单颜色和控件模板集中在 `MainClient/Themes/Controls.xaml`。主窗口使用 WPF 的设备无关单位，应用清单声明了 PerMonitorV2。WinForms 设计器的 DPI 选项仅适用于 CefClient。

| 目录 | 负责的内容 |
| --- | --- |
| MainClient/Views | 主窗口、三个设置页、显示统计与追加日志 |
| MainClient/Controls | 自适应分栏 SettingsPanel、带步进按钮的 NumberBox、窗口标题栏 WindowTitleBar |
| MainClient/ViewModels | 命令、设置绑定、状态通知、启停和清理互斥 |
| MainClient/Services | 设置持久化、任务接口、代理、短信、日志队列。TaskRuntime 按生产、调度、消息、进程和重启拆分 |
| MainClient/Interop | CefWindowBridge 接收 WM_COPYDATA，WindowWorkArea 读取显示器工作区 |
| MainClient/TaskManagement | 有界队列、任务取消和重启交接 |

`WindowTitleBar.xaml` 和 `Themes/TitleBar.xaml` 定义标题栏按钮和配色。`WindowChrome` 让系统处理标题栏拖动、双击和窗口缩放。最大化时按所在显示器工作区调整边距。图钉按钮可切换窗口置顶，默认关闭，仅当前窗口有效。

左侧导航沿用标题栏的蓝色渐变。当前页用冰蓝底色、深蓝粗体和左侧短线标识，圆角边框保持 1 个物理像素。[键盘切换页签](MainWindowFocus.png)时，外侧细线标出焦点位置。窗口宽度小于 854 个设备无关单位时，左侧页签收起为图标，鼠标悬停显示页签名称。设置区可用宽度小于 640 时改为单栏，高度不足时设置区可以独立滚动。顶部显示当前页名、运行状态和进程操作，左下角可以打开应用目录。任务统计和运行日志仅在“任务设置”页显示，其他页使用顶部操作栏下方的全部区域。日志默认自动滚动，取消勾选后仍会追加新消息。

[文本框](MainWindowInputFocus.png)和[数字框](MainWindowNumberFocus.png)的边框按显示器 DPI 换算为 1 个物理像素，获得焦点时只改变边框颜色。数字框支持上下方向键、回车确认和 Esc 恢复。文本框在失去焦点后保存，数值会限制在允许范围内。配置文件以临时文件替换方式写入并保留未知字段。

[任务设置](MainWindow.png) · [设备与代理](MainWindowNetwork.png) · [系统与通知](MainWindowSystem.png) · [图标侧栏](MainWindowRail.png) · [窄窗口](MainWindowCompact.png) · [最小窗口](MainWindowSmall.png)。图片由本地 WPF 测试使用 example.com 示例数据按当前显示器缩放比例渲染。测试覆盖三个设置页的八种窗口尺寸，并检查字体加载、标题栏命中区域、置顶、最大化、还原、最小化和关闭。运行以下命令可更新图片。

```powershell
dotnet run --project Tests/MainClient.Wpf.Tests -c Release -- "$((Resolve-Path Tests).Path)"
```

任务、设备和代理的接口地址分别放在各自分组中。更新接口移至高级设置，保留原有的 UpdateApiUrl 值。每次取任务只写一条汇总或错误提示，数量按接口返回的原始条数计算。普通消息和标有“[详细]”的消息按入队顺序显示。任务执行期间的状态和异常仍会记录。

## 进程与应用设置

在“系统与通知 → 进程与应用”点击“设置”。五个分组包含全部 33 个应用配置项，以及 appSetting.json 中的共享缓存开关、UV 执行间隔、倍数投递间隔和旧版更新接口。更新接口只保存，不发起请求。可以按组恢复默认值。保存后，“页面与投递”和“进程与恢复”在下次点击“开始”时重新读取，无需退出程序。消息与界面、统计与诊断、日志与维护在重启主程序后生效。保存时保留其他配置项，取消或关闭对话框不写文件。

验证停止后重新开始时，保持主程序打开，使用一个工作者和本地任务，第一条任务设置 2 个 UV，每页停留 3 秒，UV 执行间隔设为 700 毫秒。第一轮使用默认投递方式。停止后关闭任务等待并选择前一个 UV 结束后再投递，保存并再次开始。第三轮开启任务等待并切回按间隔投递。核对每轮“本轮设置”日志，以及第二个 UV 和下一条任务的实际打开时间。第一、三轮应按间隔投递并等待任务结束，第二轮应等待第一个 UV 结束，最后一个 UV 投递后直接进入下一条任务。

- “页面与投递”中的“任务执行结束后再取下一条”（`WaitForTaskCompletion`）默认开启，缺少此配置时也按开启处理。关闭时沿用投递完成后取下一条的行为。开启时，每个工作者单独等待当前任务的所有已投递页面结束，成功、失败或进程退出都能结束等待。收到接收确认或浏览器就绪消息不会提前取下一条。其他工作者和后台取任务接口不受此开关限制。
- “页面与投递 → UV 执行方式”提供两个单选项。默认按 UV 执行间隔投递（100–99999 毫秒，默认 1000 毫秒），最后一次投递后也保留一次间隔。选择等待前一个 UV 执行结束时，间隔框禁用并保留原值，成功或失败后继续，不再附加间隔。是否等待最后一个 UV 结束再取下一条任务由任务级开关决定。页面上限、停止和代理失效处理仍然有效。沿用原有的 `WaitForUvCompletion` 和 `UVInterval` 配置。
- Android 和 iOS 按设备名称、型号、UA 和设备类型标记排除平板和折叠屏，包括 Pad、Tablet、Flip、Fold、Pocket 等，不区分大小写。屏幕宽度 sw 大于高度 sh 时也重新选取。接口优先从同批中换设备，整批均被过滤才按同一系统及品牌再次请求，每个 UV 最多请求 3 批。本地模式最多检查 32 条 UA，iPad 专用列表改用 iPhone 列表。未取得合格设备时记录原因并跳过该 UV。换设备不改变任务的代理 IP 和 UV 序号。Windows 不应用此筛选。
- 全局取任务阈值（CefMaxActivePages）默认 500 页，包括已取得进程内名额、正在等待初始化的页面。达到阈值时，暂停向任务接口拉取和从队列领取新任务，低于阈值后自动恢复。已领取的任务继续投递 UV，允许暂时超出阈值。工作者数量由并发数量决定。默认每进程最多 20 页，所有工作进程共用 4 个页面初始化名额。每进程可设 1 到 20 页，旧配置中的 0 或超过 20 的值按 20 处理。UV=1 表示每条任务投递一页，前一条任务尚未关闭的页面也占用名额。初始化上限为 0 时仍保留初始化超时。
- 页面总时限默认 600 秒，需覆盖业务要求的停留时间。等待 Cookie 弹窗关闭默认最多 30 秒。页面超时先关闭单页，15 秒后仍无终态才回收进程。积压超时只告警。
- 主界面的“开启本地缓存”控制每个工作者自己的浏览器缓存。浏览器缓存目录每个进程首次使用前清理，只有上次清理站点数据且成功结束后才能复用。同目录正在使用、上次异常结束或目录清理失败时，该页改用内存缓存。
- 主程序重启分两个阶段等待，默认每阶段 120 秒。超时则恢复原队列，一分钟后重试。交接中可以手动停止。重启文件只保存未领取任务，已尝试发送的任务不会因进程退出自动重发。
- 日志按天和文件大小滚动，默认每个文件 64 MiB，保留 14 个文件。保留数量设为 0 将不再自动清理。
- 显示模式退出测试也覆盖隐藏模式任务异常、缓存、积压告警、未发送任务恢复和页面期限。浏览器专项测试覆盖持续可见的弹窗超时。

## 共享缓存

在“系统与通知 → 进程与应用 → 设置 → 页面与投递”勾选“开启共享缓存”。此项默认关闭。首页的本地缓存为每个工作者分开保存浏览器数据，共享缓存由独立服务跨工作者复用公开静态资源。两者互斥，开启一项会自动关闭另一项，也可以全部关闭。两个入口的配置保存在 appSetting.json，原来的 EnableCache 继续表示本地缓存。端口填 0 由系统自动分配，也可以填 1–65535 固定端口。主程序启动时按配置启动服务，待机时保存立即应用，运行中修改开关或端口在下一轮开始时应用。停止任务保留服务和统计，主程序退出时服务一起关闭。服务仅监听 127.0.0.1，端口被占用或连接失败时浏览器照常加载。

开启后左侧显示“共享缓存”。勾选需要共享的图片、JS、CSS、字体和视频，默认全选，修改后自动保存到 appSetting.json 的 SharedCacheTypes，后续请求立即生效。图片按网址扩展名区分 GIF、JPG、JPEG、PNG、BMP、WebP，“其他”包括 SVG、图标和无扩展名的图片。关闭图片时保留各格式选择。取消勾选只跳过共享缓存，资源仍可加载。

- “允许相同 Cookie 复用缓存”默认关闭，独立于资源类型全选。开关自动保存到 appSetting.json 的 AllowSameCookieCache，后续请求立即生效。关闭时跳过带 Cookie 的请求。开启后，只有完整资源 URL、实际 Cookie 请求头（含 HttpOnly，按原有顺序）及其他缓存键条件都相同时才复用。使用本次服务的密钥计算 HMAC 摘要。带 Cookie 的响应只存于独立的 64 MiB 内存缓存，最多 4096 条，服务退出后清空。无 Cookie 的资源可在内存和磁盘间复用。Vary: Cookie 仅在按 Cookie 隔离时允许。
- JS 需由 CEF 识别为 Script 类型的外链资源。内联脚本和作为 Fetch / XHR 下载的内容不进入 JS 缓存。查询串、版本号或时间戳不同会使用不同缓存键。
- “无明确有效期的静态 JS 缓存”默认勾选，时长默认 5 分钟，范围 1 至 10080 分钟。选项和分钟数分别保存到 UseDefaultJsCacheDuration 和 DefaultJsCacheMinutes，后续请求立即生效。仅在开启共享缓存并勾选 JS 时生效。要求 URL 路径以 .js、.mjs 或 .cjs 结尾且响应 MIME 类型为 JavaScript。仅当缺少 s-maxage、max-age 和 Expires 时使用默认时长，扣除已有年龄，不延长浏览器本地缓存。明确过期、禁止缓存和 Cookie 隔离规则仍然有效。关闭选项或改变时长不会影响服务器已指定有效期的脚本。
- 页面列出实际端口、文件数、磁盘用量和本次服务启动后的统计，每秒有变化时更新。命中率按命中次数除以共享缓存查询次数计算。未查询的类型显示横线。命中数据量按已解压正文计，无法直接换算为节省的网络流量。
- 只保存有剩余有效期的完整 HTTP 200 静态资源响应。依次读取 s-maxage、max-age 和 Expires，扣除已有缓存年龄。例如 s-maxage=3153600, max-age=0 允许共享缓存复用，命中时仍向浏览器返回 max-age=0。若 s-maxage=0，即使 max-age 为正也不复用。无需额外声明 public。按顶层来源、发起来源、含完整查询参数的资源 URL、资源类型、Origin、Accept 和 Accept-Language 区分。在 CEF 加载 Cookie 后检查请求。带 Authorization 的请求、带 Set-Cookie 的响应始终跳过。缓存键已升级至 v2，旧文件不再命中，按原有规则淘汰。跳过私有响应、禁止缓存、敏感 Vary、Range 分段请求等。同一资源首次并发请求可能分别下载。
- 没有标准有效期的图片须无查询参数、允许跨域公开读取，并有强 ETag 和有效的 Last-Modified。使用 X-CCDN-CacheTTL 或按上次修改至响应时间的 10% 估算有效期，扣除已有年龄后，本机最多缓存 10 分钟。私有及禁止缓存指令优先。
- 公开资源先存入内存即可跨工作者复用。后台每 100 毫秒处理一批，每批最多 32 项，累计写入量达到 4 MiB 时结束该批，单个大文件完整写入。待写队列上限 256 MiB 和 4096 项，同一键的重复写入合并。队列满时新键只保存在内存中。落盘后或从磁盘读取后进入独立的 512 MiB 热缓存，最多 4096 项，容量不足时先淘汰最久未使用的项。内存和磁盘使用同一个到期时间。
- 共享缓存页显示缓存数据的内存用量和待写项数。悬停查看公开资源的内存及磁盘命中、Cookie 专用内存、跳过和写入失败的次数。服务正常退出时立即写完剩余队列，主程序最多等待 5 秒。服务被强制结束时，尚未落盘的部分可能丢失。
- 数据位于 CacheService/Data/配置端口，自动模式固定用 0 目录。每个目录上限 1 GiB、5 万条，单项正文上限 8 MiB，最长 7 天。切换到其他配置端口会使用另一个目录。
- Tests/Test.ps1 中的 --cache-buffer 测试内存读写、并发、队列上限、过期、后台落盘、失败恢复和退出前写入。--shared-cache 集成测试仅用本机页面，覆盖默认关闭、跨工作者复用、自动端口重启、JS 默认和自定义有效期、关闭 JS 默认缓存、只选 PNG 和 CSS、相同与不同 Cookie、混合匿名请求、URL 参数变化、固定端口、端口占用、关闭服务和私有资源旁路。

## 运行

在装有 .NET 10 Windows 桌面运行时 x64 的电脑上，将整个 `publish` 目录放在当前用户可写的位置，运行 `publish\曝光点击.exe`。请保留以下相对路径。

| 路径 | 用途 |
| --- | --- |
| `曝光点击.exe` | 主程序。正常启动只显示界面，不会自动领取任务 |
| `曝光点击.dll.config` | 33 个应用设置，包括日志、诊断、队列、并发上限、超时和回收策略 |
| `Fonts\LICENSE.txt` | 随嵌入的思源黑体一同分发的字体许可 |
| `Data\ua_1.txt` 至 `Data\ua_9.txt` | 原程序使用的九份静态数据 |
| `CefClient\CefClient.exe` | 由主程序启动的浏览器进程。独立运行会显示原调试窗 |
| `CacheService\CacheService.exe` 和同目录依赖 | 可选的本机共享静态资源缓存服务，由主程序自动管理 |
| `CefClient\locales\`、`libcef.dll` 等 | 浏览器语言包和原生组件，应与程序一起发布 |

首次启动会在主程序旁创建 `appSetting.json`。要沿用原版界面参数，可在首次启动前将本机原来的 `Build\appSetting.json` 复制到 `publish\appSetting.json`，或在新界面中重新填写。升级目录未打包原机的运行配置、日志、浏览器资料和任务交接文件。旧的 `.exe.config` 含 .NET Framework 专用配置，若有自定义参数，请仅将需要的 `appSettings` 值同步到新文件。

## 构建与发布

在 Windows x64 上使用支持 .NET 10 的 SDK，在解决方案根目录执行以下 PowerShell 命令。首次还原需要访问 NuGet 下载浏览器组件。

```powershell
dotnet build .\ExposureClick-v2.sln -c Release
dotnet publish .\MainClient\MainClient.csproj -c Release -o .\publish
```

构建目录为 `Build\Debug` 和 `Build\Release`。发布 MainClient 会自动把 CefClient 和原生依赖放入发布目录的 `CefClient` 子目录。两个应用分别保留自己的运行时配置和依赖清单。

## 功能核对

| 组件 | 已迁移的内容 | 核对方式 |
| --- | --- | --- |
| MainClient 窗体 | 取任务汇总、统计、设置、日志、启动和停止、应用目录、开机启动与清理 | 真实窗口首次启动、旧配置、Prism 容器和命令、开关与数字框双向绑定、八种窗口尺寸下的三个页签和日志滚动、中文消息和关闭测试。开机启动未写入测试机 |
| 任务管理 | 有界队列、并发消费者、取消、异常处理、重启交接、进程复用与回收 | 队列、异常、取消、启动限流和孤儿进程测试。没有执行生产定时重启 |
| 通信与统计 | `WM_COPYDATA`、UTF-8、任务确认、状态重试、UV/PV 计数、超时与消息限流 | 跨进程收发、并发消息、拒收、超时、重复回传与资源释放测试 |
| CefClient | 独立窗口和托管模式、可见和隐藏窗口、多页面、来源跳转、原页面交互、缓存和独立请求上下文 | 本机 HTTP 页面、窗口缩放、并发隔离、页面超时、代理失效与过期测试 |
| 进程生命周期 | 父进程身份校验、作业对象、子进程回收和正常退出 | 启动真实 CefClient，验证正常关闭、模拟父进程退出、保留其他在用实例 |
| 显示模式中断恢复 | 结束 CefClient 后按需重建进程，关闭单个窗口后复用进程 | 用临时副本和本机回环页面验证队列有任务、已出队等待页面名额、空队列和主程序退出。仅结束测试目录中的子进程，指定 `-SkipBrowser` 可跳过 |
| 日志和诊断 | Serilog 日志、吞吐统计、资源采样、界面延迟监测 | 本地文件、并发计数、采样和界面阻塞测试 |
| 外部服务 | 保留原任务、设备、代理和短信接口调用代码 | 未连接真实业务接口或发送短信。独立调试窗里的测试按钮仍使用原代码指定的服务 |

原项目中“IP地区校验”“禁止加载图片”仅有窗体控件，未找到对应的业务分支，WPF 版以禁用状态显示。“检测IP有效性”“更新API”和设备库单选值可保存，但原主流程未依据这些配置选择执行分支。升级保留原有行为，未推定新的业务规则。

## 迁移调整

- 从 .NET Framework 4.6.2 工程改为 SDK 风格项目，依赖由 PackageReference 还原。当前使用 [CefSharp.WinForms.NETCore 135.0.220](https://www.nuget.org/packages/CefSharp.WinForms.NETCore/135.0.220)，配套 [CEF 135.0.22](https://www.nuget.org/packages/chromiumembeddedframework.runtime/135.0.22)。测试脚本会检查输出目录中实际 DLL 的版本。
- 构建和发布时，浏览器子进程使用 CefClient 的 .NET 10 运行时配置，无需另外安装 .NET Core 3.1。
- 升级浏览器时请一起部署整个 `CefClient` 目录，避免混用不同版本的 DLL、资源包和子进程文件。建议仅在隔离环境中加载可信内容。
- 保留业务资源和中文编码，两个应用都声明 PerMonitorV2。配置、数据、快捷方式和重启路径以应用所在目录为准。缺失或越界的数值会限制在相应控件允许的范围内。
- “开机启动”只更新本应用的快捷方式。“清理进程”只处理本实例和同一部署目录下的残留进程。旧 HTTP 兼容层保留同步接口，加载客户端证书时继续验证服务端证书。
- 旧测试的慢页面会在 20 秒后返回成功，早于业务代码的 30 秒超时。测试改为保持请求不响应，并验证超时后不会增加 PV，业务超时保持 30 秒。

## 运行测试

六个测试项目都是独立的可执行程序。请在有交互式桌面的 Windows 会话中运行。测试会短暂打开窗口，在本机建立临时 HTTP 服务，使用独立的测试配置和浏览器目录。

```powershell
.\Tests\Test.ps1               # 构建 Release，执行六组测试
.\Tests\Test.ps1 -Publish      # 重新发布，用发布目录内的程序测试
.\Tests\Test.ps1 -SkipBrowser  # 仅执行五组 MainClient 测试
```

浏览器测试会故意提交一条缺少数据的任务，预期日志为 `bad FAILED`。其余三个并发任务必须成功完成。任一测试进程返回非零退出码，脚本会报错并停止。
