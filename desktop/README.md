# 蓝莓同步 · Windows

完整解压后运行同目录的 `ErSync.exe`。升级前请从托盘退出旧版。首次配对、同步和自动接收的步骤见 [使用说明](使用说明.txt)。

## 命令行快传

电脑和手机配对后，可以直接从 PowerShell 快传。程序未运行时会在托盘启动。电脑端无需点确认，手机端沿用该设备的接收设置。

### 给 AI 的使用说明

把这份 README 的路径告诉 AI，再复制下面这段话。

> 当我明确要求发到手机时，请用这份 README 同目录的 ErSync.exe 调用命令行快传，无需操作屏幕。只发送我指定的内容，目标用 `--to phone`。找不到同步手机时请告诉我，不要改投其他设备。文件返回 `delivered` 才算送达。如果仍在排队或传输，请用返回的 `jobId` 查询进度，不要重复发送。

### PowerShell 示例

在本目录打开 PowerShell，先查看已配对设备。示例中的文件路径和文字可按需替换。

```powershell
$sync = (Resolve-Path -LiteralPath '.\ErSync.exe').Path
& $sync --devices | ConvertFrom-Json
```

先核对文件和目标。带 `--dry-run` 时不会打包或发送。

```powershell
$files = @('D:\文档\报告.pdf', 'D:\图片\示意图.png')
& $sync --send @files --to phone --dry-run | ConvertFrom-Json
```

确认后发送，最多等待 10 秒查看结果。等待结束不会取消任务。

```powershell
$result = & $sync --send @files --to phone --wait 10 | ConvertFrom-Json
$result
if ($result.state -in 'queued', 'transferring') {
    & $sync --status $result.jobId | ConvertFrom-Json
}
```

发送一段文字或网址时，可直接提供内容。命令不会读取电脑剪贴板。请勿在命令中填写密码或验证码。

```powershell
& $sync --text '请查收今天的报告' --to phone | ConvertFrom-Json
```

### 目标和结果

- 省略 `--to` 和指定 `--to phone` 都只发往同步手机。要发给其他设备，用 `--devices` 返回的设备 ID 或完整备注，界面中的默认目标保持不变。
- `--send` 支持 1 至 256 个本地文件、图片或文件夹。选择文件夹时会把整批内容打成一个 ZIP。快传不建立同步绑定。
- `--wait` 默认 5 秒，可设为 0 至 120 秒。文件状态为 `queued` 时正在排队，`transferring` 时正在传输，`delivered` 表示接收端已确认。可查询本次运行中排队的文件任务和最近结束的 128 批。
- 文字返回 `submitted` 表示已提交，最多等待 5 分钟，尚不能据此确认送达。
- 退出码 0 表示请求已受理或查询成功，1 表示操作失败，2 表示参数错误。失败时查看 `message`。完整用法可用 `& $sync --help | ConvertFrom-Json` 查看。
