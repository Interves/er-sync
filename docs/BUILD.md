# 构建与验证

从仓库根目录运行命令。脚本面向 Windows，源码不包含开发者的工具链或签名材料。

## Windows

安装支持 C# 12 及以上的 .NET SDK 和 .NET Framework 4.8 Developer Pack。首次构建需要从 NuGet 还原 ZXing.Net 和 Microsoft.Windows.SDK.Contracts。桌面端使用 WPF，托盘使用 WinForms。

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\build-windows.ps1
```

输出目录为 `dist/BlueberrySync/Windows/ErSync/`，压缩包为 `dist/BlueberrySync/Windows/ErSync-Windows.zip`。重新构建前请先从托盘退出正在运行的版本。

## Android

安装 .NET 10 SDK，准备 JDK 21、Android SDK Platform 36、Build Tools 36.0.0 和 Platform Tools。设置 `ANDROID_HOME` 和 `JAVA_HOME`，分别指向 SDK 和 JDK 根目录，也可给脚本传入 `-AndroidSdk` 和 `-JavaSdk`。

```powershell
dotnet workload install android
powershell -NoProfile -ExecutionPolicy Bypass -File .\build-android.ps1
```

- 默认输出 `dist/BlueberrySync/Android/蓝莓同步.apk`，架构 ARM64。只检查编译可加 `-CompileOnly`。
- 自建工具目录包含 `dotnet`、`jdk`、`sdk`、`nuget` 四个子目录时，可传 `-Tools` 或设置 `BLUEBERRY_ANDROID_TOOLS`。也可把工具根目录的绝对路径写入被忽略的 `.build/android-tools.txt`。
- 初次完整构建会在当前用户的 `%LOCALAPPDATA%\BlueberrySync\Signing` 下创建自己的签名文件，口令由 Windows DPAPI 保护。请自行妥善备份，不要上传。自签构建通常无法直接覆盖其他签名的安装包，建议用模拟器测试。
- 模拟器包使用 `-Runtime android-x64`，输出到 `.build/android-x64`。请勿同时构建两个 Android 架构。

## 版本和更新

- Windows 读取项目版本，Android 读取安装包版本。正式发布使用 v主版本.次版本.修订号 标签，每次只上传改动平台的安装包。每个平台的正式版本号应递增。
- 更新检查会按平台识别 ErSync-Windows.zip 和 ErSync-Android-arm64.apk，跳过草稿和预发布版本。升级 Windows 首次安装引导里的下载链接时，请将 ShowWelcome 中的版本指向已发布或同批发布的 Android 正式版。
- 完整 Android 打包会重新构建，保证压缩程序集与启动索引匹配。仅编译检查仍使用增量构建。

## 验证

```powershell
dotnet run --project tests/SyncChecks.csproj -c Release
```

网络测试需要可用的本机局域网 IPv4 地址。两端使用独立的临时目录，测试程序使用 TCP/UDP 38779、38780 和辅助端口。不要同时运行多份网络测试。跨版本验证可在命令后追加 `-- --legacy-engines` 和自行构建的兼容性测试程序路径。

建议手动核对以下场景。

1. 绑定两份文件名不同的文件，修改其中一份后同步。再在两端分别修改并验证冲突处理。
2. 用测试文字和截图打开剪贴板预览。勾选多段文字和两张图，取消一次后再发送，核对顺序和目标。
3. 把默认目标切到第二台电脑，确认命令行 `--dry-run` 仍指向同步手机。
4. 保留后台运行通知，接收一批快传，检查常驻通知和收件通知分组。关闭「后台运行」通知类别，设置「快传接收完成」为静音，返回后检查设置页状态。切到后台，确认仍能收到待处理请求，接收后点通知应打开对应批次并清除该条提醒。中途断网再重连，核对文件内容。
5. 电脑端预览期间修改系统剪贴板，切换到「收到」再点顶部按钮。应返回「发送」并保留勾选。再点一次发送，确认只发出原先选中的内容。取消全选后两个发送按钮都应停用。
6. 手机保持在发送页，切去其他应用复制，切回后检查新内容已添加，旧勾选未变。原样再切换一次不应重复添加。分别验证首页开关的开、关状态和 5 分钟过期。
7. 用示例 BMP 和 PNG 试传。电脑剪贴板中的 BMP 应转成 PNG，普通文件快传中的 BMP 应保留格式。手机从「收到」预览、复制两种图片并核对相册。
8. 在独立模拟器中通过快传接收同签名的测试 APK。确认接收时没有安装弹窗，从历史详情点「安装应用」。拒绝授权后文件应保留。允许后返回应只出现一次系统安装确认页，取消后再次打开应跳过授权步骤。

## 代码结构

- `shared`：两端共用的清单、SHA-256 基线、绑定标识、传输决策、历史管理和 TLS 客户端。路径只保存在本端。成功同步双方确认后记录共同版本；传输时再次校验源和目标。旧版本的冲突选择不会应用到新文件上。
- `host`：局域网 Windows 服务、UDP 重发现和原子替换。`desktop`：WPF 外壳。`android`：原生界面、扫码、SAF 存储及 `Browser` 内置文件选择器。
- `shared/ClipSelection.cs` 只发送勾选时预览的内容。两端的 `ClipPicker.cs` 分别负责 Windows 剪贴板历史与 Android 临时预览。Android 的返回前台检查见 `ClipReturn.cs`。文字合并为一条消息，图片复用快传。
- `shared/QuickTransfer.cs`：双向快传任务只保存在内存，逐批确认，不写入绑定或同步历史。接收时验证原始清单中的内容摘要，并跳过已有名称和被绑定但缺失的路径。
- `shared/QuickHistory.cs` 只在本地记录最近 500 条快传结果。`shared/Organizer.cs` 单独保存本地置顶、分组、排序，批量操作复用既有绑定版本检查。`shared/ClipboardRelay.cs` 通过已配对的 TLS 连接传递短时纯文本，不访问系统剪贴板。
- `shared/ImageCache.cs` 只清理缓存目录下已登记且内容未修改的过期图片。安卓通过受限的单文件读取授权提供预览与复制。Windows 支持右键定位。
- 2.4 的长连接操作 5 支持当前会话中的快传续传。接收端按 1 MiB 完整块记录进度，重连时重新计算临时文件前缀摘要，校验全文件后才保存。确认丢失时跳过已落盘的文件。旧端可回退至操作 4、3 或短连接。
- `shared/QuickTools.cs` 提供快传设置、ZIP 打包、图片转码策略、缓存保留、历史搜索和网址筛选。打开链接前须核对来源、域名与完整网址。设备图标和历史记录的本地设备标识以可选尾部字段保存。
- 2.3 的长连接操作 4 允许在文件块间收发剪贴板文字。旧端拒绝时先尝试操作 3，再尝试短连接。快传按设备独立排队，每个目标最多 32 批，临时源文件保留至对应批次结束。
- `shared/LiveChannel.cs` 让 2.1 及以上的设备复用已认证的 TLS 连接。剪贴板与快传按目标设备触发，独立于文件检查。旧端拒绝长连接时，在发送业务数据前回退到原协议。
- `shared/ConnectionTiming.cs` 管理检查间隔。主配对前台约 5 秒检查一次，后台空闲且支持推送时约 12 秒一次。互传长连接空闲时约 12 秒检查一次。连接失败时按设备延迟 4、8、16、30 秒重试，有待发任务时最多延迟 8 秒。主动发送不受此间隔限制。
- Android 相册、分享和剪贴板图片在写入应用缓存时同步计算大小和摘要。只有应用私有快照复用摘要，接收端仍逐个校验传输内容。`tests/LiveChecks.cs` 检查缓存变更、通知、传输、重连、撤销配对和兼容性。
- Windows 右键菜单默认关，按用户注册，进程间通过当前登录会话的命名管道转交路径，发送前需用户确认。Android 后台运行默认关，用户授权通知后由 connectedDevice 前台服务与界面共用同一会话、定时器与目录。
- Windows 命令行快传与资源管理器右键菜单独立，限当前用户、登录会话及相同程序路径，复用现有已配对连接。构建时将 [Windows 使用指南](../desktop/README.md) 放在 `ErSync.exe` 旁，并随 ZIP 分发。
- 安卓联调另用无窗口 Android 14 x86_64 测试模拟器。`tools/emulator.ps1` 需要 Android SDK 中已安装相应系统镜像与模拟器；测试专用 `tools/check.py` 和 `--emulator` 入口仅面向 `emulator-5592`。在测试输出的临时目录创建 `background` 文件可触发二次文字投递与测试文件更新，创建 `finish` 结束联调。测试代码不包含在发布程序里。
- 文件同步继续使用原有 Windows 与 Android 主配对，保留已有绑定和旧版本兼容协商。新互传功能需双方 2.0 或以上，普通同步不提供整目录镜像或断点续传。
- `shared/DirectDevices.cs` 管理独立的两两互传配对、设备备注、默认目标、TLS 连接和 UDP 重发现。正式互传使用 TCP/UDP 38770，模拟器使用 38780。Windows 在当前用户下使用 DPAPI 保护配对文件，安卓使用应用私有目录。新增设备只协商文字与快传，不交换同步清单。
- `tests/DirectChecks.cs` 在临时目录模拟三端直连，占用测试端口 38781–38783，检查目标隔离、并发投递、历史记录和重连。
