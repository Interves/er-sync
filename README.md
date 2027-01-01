<p align="center">
  <img src="android/Resources/drawable/berry.png" width="68" alt="">
</p>

<h1 align="center">蓝莓同步 · ErSync</h1>

<p align="center">
  <strong>电脑复制，手机粘贴。照片随手发，笔记两端接着写。</strong><br>
  Windows 和 Android 在局域网内直连，无需注册账号或自建服务器。
</p>

<p align="center">
  <a href="https://github.com/Interves/er-sync/releases/download/v2.8.0/ErSync-Windows.zip"><img src="docs/images/windows-download.svg" width="148" alt="下载 Windows 2.8.0 压缩包"></a>
  <a href="https://github.com/Interves/er-sync/releases/download/v2.8.0/ErSync-Android-arm64.apk"><img src="docs/images/android-download.svg" width="148" alt="下载 Android 2.8.0 安装包"></a>
</p>

<p align="center">
  简体中文 · <a href="README.en.md"><strong>English</strong></a> · <a href="https://github.com/Interves/er-sync/releases">所有版本</a> · <a href="使用说明.txt">使用说明</a> · <a href="https://github.com/Interves/er-sync/issues">反馈问题</a>
</p>

![蓝莓同步演示。把露营清单拖到快传栏，从剪贴板多选两张图，再把集合时间发到手机上复制。](docs/images/ersync-zh.gif)

> **只发一次，拖到「快传」那一行。** 想双向同步文件，就拖到下方的同步列表。演示使用示例数据和安卓模拟器。

## 第一次连接

1. **安装两端。** 电脑下载 [Windows 2.8.0](https://github.com/Interves/er-sync/releases/download/v2.8.0/ErSync-Windows.zip)，完整解压后运行 `ErSync.exe`，需要 .NET Framework 4.8。手机下载 [Android 2.8.0](https://github.com/Interves/er-sync/releases/download/v2.8.0/ErSync-Android-arm64.apk)，需要 Android 8.0 及以上的 ARM64 设备。也可以用手机相机扫描电脑首次启动时显示的下载二维码。
2. **扫码配对。** 让两端接入同一个可信局域网。安装后，电脑点「已安装，显示配对码」或「连接设备 → 连接同步手机」，手机点「扫码配对」。二维码 5 分钟内有效，只能使用一次。没有相机时可以输入配对码。
3. **试发一段文字。** 电脑复制一句话，点「发送剪贴板」预览，核对设备和勾选项后再点原按钮。手机点「复制文字」，就可以粘贴到其他应用了。

只需要收发文件和剪贴板？两端选「添加互传设备」即可。比如手机已和家用电脑同步，还可以单独配对办公电脑，办公电脑看不到家里的同步列表。

## 选最顺手的用法

| 想做什么 | 怎么操作 |
| --- | --- |
| 把几句话和两张截图一起发出去 | 在电脑按 `Win + V` 开启剪贴板历史。打开「发送剪贴板」多选，文字按勾选顺序换行合并，图片作为一批快传。按 `Esc` 取消。 |
| 在电脑聊天框里粘贴手机照片 | 在电脑的「更多 → 自动接收设置」里为这部手机开启「自动接收快传」和「自动复制收到的图片」。手机点「相册快传」选图，电脑收到后按 `Ctrl + V`。多图默认复制最后一张。 |
| 给另一台电脑临时发文件夹 | 选好设备后把文件夹拖到快传栏，或悬停在快传浮标上临时选设备。文件夹会打成 ZIP，接收时遇到同名文件会另存。 |
| 两端接着写同一份笔记 | 将文件加入同步列表。另一端点「下载 / 绑定」，下载副本或绑定已有文件。两边可以用不同的文件名和目录。 |
| 找回刚收到的图片或链接 | 点「发送剪贴板 → 收到」预览图片、复制文字。打开链接前可以核对域名和完整网址。普通文件在「快传历史」里查找和定位。 |

<details>
<summary>查看静态截图 · 电脑和手机</summary>

![Windows 文件列表、分类与同步状态](docs/images/windows.png)

<p align="center">
  <img src="docs/images/windows-clipboard.png" width="58%" alt="Windows 剪贴板多选">
  <img src="docs/images/windows-quick.png" width="37%" alt="Windows 快传面板和最近记录">
</p>
<p align="center">
  <img src="docs/images/android.png" width="35%" alt="安卓文件列表">
  <img src="docs/images/android-quick.png" width="35%" alt="安卓快传接收确认">
</p>

</details>

## 管理收到的文件

打开「更多 → 快传历史 → 文件管理」，按文件类型筛选，也可直接搜索后缀。点「重复」会核对文件内容，每组只列出较旧的副本。勾选后能看到可释放的空间，确认后会永久删除本机所选文件和对应接收记录。只想清空记录时，点「仅清空历史记录」即可保留文件。

接收端会在传输校验完成后复用同一设备发到相同接收位置、扩展名和内容都一致的已收文件。重名但内容不同仍会另存。复用节省存储空间，传输流量不变。

## 哪些内容会自动传输？

- **剪贴板由你点发送。** 安卓切回发送页时会追加最新复制的一项，也可选择「回到首页也自动添加」。自动添加会跳过系统标记为敏感的内容。预览保存在内存里 5 分钟，应用不会在后台轮询剪贴板。Windows 从剪贴板发送的 BMP 会转为 PNG。
- **快传默认要接收方确认。** 自动接收、自动复制按设备开启，默认关闭。自动复制会替换当前剪贴板。收到的文字保留 5 分钟，图片默认缓存 7 天，重要图片请及时另存。快传历史仅存本机，最多 500 条。点开记录可以看整批文件的大小、耗时和平均速度。
- **文件同步默认手动。** 一对 Windows 和 Android 设备可以同步多个单独选定的文件，不支持整目录镜像。文件详情会显示本次运行中最近一次成功同步的耗时。开启自动同步后，两边都改过的文件仍要手动处理冲突，可以对比 TXT 内容或保留两个版本。解除配对默认保留本机文件、列表和备份。

## 常见问题

<details>
<summary>设备连不上，或传输中途断开怎么办？</summary>

先在「更多 → 连接诊断」查看当前设备和本机地址。两端需要能通过局域网 IPv4 互访。检查访客网络隔离和防火墙，仅在可信网络允许 TCP/UDP 38769（文件同步）和 38770（多设备互传）。无需配置公网端口转发。

两端均为 2.4 或以上且应用保持运行时，中断的快传可以在重连后继续。重启应用后需重新发送。普通同步按整个文件传输。

</details>

<details>
<summary>手机锁屏后怎么收文件？可以只在收到文件时提示吗？</summary>

打开「更多 → 后台运行」，允许应用发送通知。想平时不留图标，点「隐藏常驻图标」，在系统里只关闭「后台运行」通知类别。保留总通知、「快传接收完成」和「待处理请求」。可单独关闭收件提醒的声音和振动。状态栏图标显示和后台省电策略因手机系统而异。

</details>

<details>
<summary>如何升级？从快传历史打开 APK 时提示没有权限怎么办？</summary>

在「更多 → 检查更新」查看本平台的正式版。只有主动检查时才会查询 GitHub 发布记录，下载时会打开浏览器。局域网传输无需访问 GitHub。

电脑升级前从托盘退出旧版。手机直接覆盖安装，卸载会清除应用内记录和备份。

安卓 2.6.2 起，可以在快传详情或历史记录里点「安装应用」，首次使用按提示授权，返回后由系统显示安装确认页。仅接收文件不会发起安装。更早版本请用手机文件管理器打开新版 APK。只安装来源可信的文件。

</details>

## 参与开发

[构建和测试](docs/BUILD.md) · [内部接口](api.md) · [Windows 命令行快传](desktop/README.md) · [提交问题](https://github.com/Interves/er-sync/issues)

反馈问题时请附两端版本、操作系统、复现步骤和预期结果。分享截图前请遮住配对码、设备地址、私人路径和剪贴板内容。

项目采用 [MIT 许可证](LICENSE)。二维码功能使用 [ZXing.Net](https://github.com/micjahn/ZXing.Net)，第三方许可见 [ZXing.Net.txt](ZXing.Net.txt)。
