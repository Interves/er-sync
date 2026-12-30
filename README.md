# 蓝莓同步 · Blueberry Sync

在 Windows 和 Android 之间同步指定文件，互传剪贴板、图片和文件。两端在局域网内直接连接，无需注册账号或部署服务器。

[下载最新版](https://github.com/Interves/er-sync/releases/latest) · [使用说明](使用说明.txt) · [构建与测试](docs/BUILD.md) · [反馈问题](https://github.com/Interves/er-sync/issues)

![Windows 上的文件列表、分类和同步状态](docs/images/windows.png)

## 先选一种用法

| 想做什么 | 怎么做 |
| --- | --- |
| 在电脑和手机上接着编辑同一份笔记 | 添加文件，另一端选择下载或绑定已有文件。两端的文件名和目录可以不同。 |
| 把几段文字和截图一起发给手机 | 点「发送剪贴板」，预览并勾选内容。文字按勾选顺序换行合并，图片通过快传发送。 |
| 把手机照片粘贴到电脑上的聊天框 | 手机点「相册快传」，电脑为这台手机开启自动接收和自动复制图片。 |
| 临时发一个文件或文件夹 | 拖到电脑的快传工具栏、浮标或托盘图标。文件夹打包成 ZIP，快传不会建立同步绑定。 |
| 家用电脑和办公电脑分别收文件 | 分别配对，给每台设备设置备注、默认接收目录和自动接收偏好。离线时不会改投其他设备。 |

## 安装和配对

1. 到 [Releases](https://github.com/Interves/er-sync/releases/latest) 下载 Windows 压缩包和 Android 安装包。电脑需要 .NET Framework 4.8，手机需要 Android 8.0 及以上、ARM64 处理器。
2. 完整解压 Windows 压缩包，启动 `ErSync.exe`。手机安装 APK。升级时从托盘退出旧版，手机直接覆盖安装。
3. 接入同一个可信局域网。文件同步选「连接同步手机」，用手机扫码。只需要临时互传时选「添加互传设备」。
4. 先拿一份测试文件试用。文件同步默认手动执行。开启自动同步后，双端同时修改仍需手动处理冲突。TXT 文件可逐处对比。

## 剪贴板与快传

<p>
  <img src="docs/images/windows-clipboard.png" alt="电脑端多选剪贴板文字和图片" width="47%">
  <img src="docs/images/windows-quick.png" alt="电脑端快传面板与最近记录" width="47%">
</p>

<p>
  <img src="docs/images/android.png" alt="安卓端文件列表" width="33%">
  <img src="docs/images/android-quick.png" alt="安卓端文件快传和接收确认" width="33%">
</p>

界面截图使用示例文件和模拟设备。Windows 在打开预览时读取系统可用的剪贴板历史，可按 `Win + V` 开启。Android 只提供当前剪贴板，应用会临时记住你主动预览过的内容，方便继续添加。不会在后台定时读取剪贴板。

## 使用边界

- **同步**按单个文件进行，限一台 Windows 电脑与一部 Android 手机。解绑默认保留本机文件、列表和备份。
- **快传**支持多台设备。两端均为 2.4 或更新版本且保持运行时，中断的快传可在重连后继续。重启应用后需重新发送。
- **自动接收和自动复制**按设备设置，默认关闭。收到的图片默认缓存 7 天，可另存。快传历史仅保存在本机，最多 500 条。电脑端[命令行快传](desktop/README.md)可由同一登录会话中的本机工具调用。
- **Android 后台接收**需要开启后台运行并允许通知。可单独隐藏常驻通知，保留「快传接收完成」和「待处理请求」。省电策略可能影响连接。
- **局域网连接**需要两端能通过 IPv4 互访。同步使用 TCP/UDP 38769，互传使用 TCP/UDP 38770。只需允许可信局域网内的通信。

## 参与开发

参阅[构建与测试](docs/BUILD.md)和[内部接口](api.md)。反馈问题请附上两端版本、系统版本、复现步骤和预期结果。分享截图前请遮住配对码、设备地址、文件路径和剪贴板内容。

项目采用 [MIT 许可证](LICENSE)。二维码功能使用 [ZXing.Net](https://github.com/micjahn/ZXing.Net)，第三方许可见 [ZXing.Net.txt](ZXing.Net.txt)。
