# 界面与同步引擎

两端共用命名空间 `Berry`。这里记录仓库内部的调用约定，命令行用法见 [Windows 指南](desktop/README.md)。

## 会话

- 每个应用实例创建一个 `Engine(dataDir, store, isPc)`。`dataDir` 使用应用私有目录。桌面端传 `WindowsStore`，安卓端传 `SafStore`。
- Windows 通过 `Server.Start()` 启动监听，用 `Addresses()` 选择局域网地址，调用 `Invite(ip)` 显示临时配对码。退出配对界面时调用 `CancelInvite()`。
- Android 通过 `Transport.Pair(invitation, phoneName)` 配对，在私有目录保存返回的连接信息。前台和后台共用会话，`PollAsync(link)` 负责主配对交换。检查间隔见 [ConnectionTiming.cs](shared/ConnectionTiming.cs)。
- `Engine.Changed` 和 `Progress` 可能在工作线程触发。切回界面线程刷新，合并频繁进度事件，避免在刷新回调里再次发起轮询。退出时释放会话和引擎。

## 文件列表

界面读取 `Engine.Rows` 快照。行结构和状态见 [Api.cs](shared/Api.cs)。按 `Row.Id` 定位文件，`DisplayPath` 用于显示，`LocalPath` 供本机存储层使用。`ScanAsync()` 复用仍有效的文件元数据，`RefreshAsync()` 强制重新计算摘要。

| 状态 | 界面操作 |
| --- | --- |
| `Waiting` | 本机未绑定时，可用 `DownloadAsync(id, folder)` 下载或 `BindAsync(id, path)` 绑定已有文件。另一端未绑定时，提示对方操作。 |
| `PcNew`、`PhoneNew` | 显示更新方向，调用 `SyncAsync(row)` 提交。`Queued` 表示已排队，尚未确认完成。 |
| `Conflict` | 让用户选择 `UsePc`、`UsePhone` 或 `Both`。保留两份会先在手机端创建副本。 |
| `Missing` | 一端仍有文件时可恢复另一端。也可重新绑定本机路径。 |
| `Paused` | 恢复配对后由用户选择要重新共享的条目。 |

界面提交时传入用户看到的 `Row`，让 `SyncAsync(row, choice)` 核对版本。文件有变化时刷新并重新确认。`SyncAllAsync()` 只提交可直接同步的项目。用 `Backups(id)` 列出本机备份，`RestoreAsync(id, backup)` 恢复后按本机修改处理。

解除主配对时，`Reset()` 默认暂停本机条目并关闭自动同步。仅当用户明确勾选清空列表时传入 `clearList: true`。`UnbindAsync(id)` 解除单个绑定，保留原文件。

- `Row.LastSync` 只保留本次运行中该条目最近一次成功同步的大小和耗时，重启或解除配对后清空。

## 剪贴板和快传

- `DirectDevices` 管理额外的互传配对。发送时传入明确的目标 ID，空字符串表示主配对。切换互传目标不改变文件绑定。
- `ClipSelection.Send` 接收已勾选的文字与图片快照，并核对配对身份。Android 在返回发送页时检查当前项，也可选择返回首页时检查。收件箱使用本机快传历史与文字收件记录，不读取系统剪贴板。多段文字按勾选顺序用换行符拼接，合计最多 64 KiB。
- 图片通过 `Quick.SendAsync` 作为一批文件发送。图片入队和文字提交各自返回结果，可能部分成功。接收端确认文件后才能标为送达。
- `QuickJob.ElapsedMs` 和 `QuickRecord.Stats` 统计本机实际快传时段，续传时累计时长，整批文件大小只计一次。历史文件使用可选尾部扩展，旧记录保留原字段。同步协议和快传分块大小保持不变。

## 本机诊断与更新

- `ConnectionCheck` 使用当前配对、最近通信和本机 IPv4 前缀。超时只能说明暂时不可达，不能单独认定网络隔离。
- `Updates.Check` 仅在用户操作后读取公开 GitHub Releases。按平台选择已上传的正式安装包，使用固定仓库和文件名构造下载链接。检查仅返回版本，下载交给浏览器。
