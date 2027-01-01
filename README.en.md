<p align="center">
  <img src="android/Resources/drawable/berry.png" width="68" alt="">
</p>

<h1 align="center">ErSync · 蓝莓同步</h1>

<p align="center">
  <strong>Copy on Windows, paste on Android. Send photos or keep a note in sync.</strong><br>
  Devices connect directly over your local network. No account or server setup required.
</p>

<p align="center">
  <a href="https://github.com/Interves/er-sync/releases/download/v2.8.0/ErSync-Windows.zip"><img src="docs/images/windows-download.svg" width="148" alt="Download Windows 2.8.0 ZIP"></a>
  <a href="https://github.com/Interves/er-sync/releases/download/v2.8.0/ErSync-Android-arm64.apk"><img src="docs/images/android-download.svg" width="148" alt="Download Android 2.8.0 APK"></a>
</p>

<p align="center">
  <a href="README.md"><strong>简体中文</strong></a> · English · <a href="https://github.com/Interves/er-sync/releases">All releases</a> · <a href="https://github.com/Interves/er-sync/issues">Report an issue</a>
</p>

![ErSync demo with English captions. Drag a packing list onto the toolbar, send two images from clipboard history, then copy a meeting time on Android.](docs/images/ersync-en.gif)

> **For a one-time transfer, drop the file on the Quick Transfer toolbar (快传).** To keep editing the file on both devices, drop it on the sync list below. This edited demo uses sample data and an Android emulator.

## Pair your first two devices

The app interface is in Simplified Chinese. The labels in parentheses match the buttons in the app.

1. **Install both apps.** Extract the entire [Windows 2.8.0 ZIP](https://github.com/Interves/er-sync/releases/download/v2.8.0/ErSync-Windows.zip) and launch `ErSync.exe`. You need .NET Framework 4.8. Install the [Android 2.8.0 APK](https://github.com/Interves/er-sync/releases/download/v2.8.0/ErSync-Android-arm64.apk) on an ARM64 device running Android 8.0 or later. You can also scan the download QR code on the Windows welcome screen with your phone camera.
2. **Pair over a trusted LAN.** On Windows, click Show pairing code (已安装，显示配对码) or choose Connect devices (连接设备) → Pair a phone for sync (连接同步手机). On Android, tap Scan to pair (扫码配对). You can also enter the single-use pairing code. It expires in five minutes.
3. **Send a line of text.** Copy a sentence on Windows. Click Send clipboard (发送剪贴板), review the destination and selection, then click the same button again. On Android, tap Copy text (复制文字) and paste it into another app.

You can also pair devices for transfers only. For example, keep your phone synced with your home PC and add an office PC via Add transfer device (添加互传设备). The office PC can exchange files and clipboard items with your phone without seeing your home PC's sync list.

## Everyday workflows

| What you want to do | How to do it |
| --- | --- |
| Send several snippets and screenshots | Enable Windows clipboard history with `Win + V`. Open Send clipboard (发送剪贴板) and select items. Text is joined with line breaks in selection order. Images travel as one batch. Press `Esc` to cancel. |
| Paste a phone photo into a desktop chat | On Windows, open More (更多) → Auto-receive settings (自动接收设置). For that phone, enable auto-accept (自动接收快传) and image copying (自动复制收到的图片). On Android, tap Send from gallery (相册快传). Press `Ctrl + V` in a desktop app that accepts images. For a batch, the last image is copied. |
| Send a folder to another computer | Choose the target and drop the folder on the Quick Transfer toolbar (快传). ErSync sends a ZIP and keeps both copies if a file of the same name already exists. |
| Work on the same note from both devices | Add the file to the sync list. On the other device, choose Download or link (下载 / 绑定). You can download a copy or link an existing file. Paths and filenames can differ. |
| Find a photo or link you just received | Open Send clipboard (发送剪贴板) → Received (收到). Preview pictures, copy text or review a URL before opening it. Find other files in Transfer history (快传历史). |

<details>
<summary>Still screenshots of both apps</summary>

![Windows file list with categories and sync status](docs/images/windows.png)

<p align="center">
  <img src="docs/images/windows-clipboard.png" width="58%" alt="Select several clipboard items on Windows">
  <img src="docs/images/windows-quick.png" width="37%" alt="Windows Quick Transfer and recent transfers">
</p>
<p align="center">
  <img src="docs/images/android.png" width="35%" alt="Android sync list">
  <img src="docs/images/android-quick.png" width="35%" alt="Accept an incoming batch on Android">
</p>

</details>

Open a record under Quick Transfer history (快传历史) to see the batch size, active transfer time and average speed. Time spent waiting for approval or reconnection is excluded. For synced files, open file details to see the last successful transfer in this session.

## Manage received files

Open More → Quick Transfer history → File management (文件管理). Filter by type or extension and tap Duplicates (重复) to verify content and list older copies. Review the selected files and size before confirming permanent deletion on this device. Clear history only (仅清空历史记录) leaves the files in place.

After verifying a transfer, ErSync reuses matching files from the same device in the same destination with the same extension and content. This saves storage space. The full payload still travels over the LAN.

## What happens automatically?

- **Clipboard sharing starts when you press Send.** Android adds the latest copied item to the preview when you return to the Send tab. You can enable the same behavior for the home screen. Automatic collection skips items marked sensitive. Previews stay in memory for five minutes. ErSync does not poll the clipboard in the background. Windows converts clipboard BMPs to PNG before sending.
- **Quick Transfer asks for confirmation by default.** Auto-accept and auto-copy are opt-in per device. Auto-copy replaces your clipboard contents. Received text expires after five minutes. Photos are cached for up to seven days by default, so save a permanent copy of anything you want to keep. Transfer history stays on the device and holds up to 500 entries.
- **File sync is manual by default.** One Windows PC and one Android phone can sync multiple individually linked files. Folder mirroring is unsupported. Even with automatic sync enabled, you decide what to do when both copies change. Compare TXT files or keep both versions. Unpairing keeps local files, the sync list and backups by default.

## Troubleshooting

<details>
<summary>Devices cannot connect, or a transfer stopped</summary>

Open More → Connection diagnostics (更多 → 连接诊断) to check the selected device and local addresses. Check that both devices can reach each other over IPv4. Guest Wi-Fi isolation can block connections. On trusted networks, allow TCP and UDP on port 38769 for the sync pair and 38770 for additional transfer devices. No public port forwarding is needed.

Quick Transfer can resume after a network interruption if both apps are version 2.4 or later and remain running. Resend the batch if either app restarts. File sync transfers whole files.

</details>

<details>
<summary>Receive files while the phone is locked and hide the persistent icon</summary>

On Android, open More (更多) → Run in background (后台运行) and allow notifications. To hide the persistent icon, tap 隐藏常驻图标 and disable only the background notification category (后台运行). Leave app notifications, completed transfers (快传接收完成) and pending requests (待处理请求) enabled. You can mute sounds and vibration separately. Icon display and battery restrictions vary by device.

</details>

<details>
<summary>Upgrade ErSync or open a received APK</summary>

Use More → Check for updates (更多 → 检查更新) to look up the latest stable build for this platform. The app queries GitHub releases only on request and opens downloads in your browser. LAN transfers work offline.

On Windows, exit the old version from the system tray before updating. On Android, install the new APK over the current version. Uninstalling clears local records and internal backups.

Android builds from 2.6.2 can open a received APK from transfer details or history. Tap Install app (安装应用), grant permission if prompted and review the system installation dialog. Receiving a file never starts installation by itself. On earlier builds, open the APK with a file manager. Only install files you trust.

</details>

## Development

[Build and test](docs/BUILD.md) · [Internal interfaces](api.md) · [Windows command line](desktop/README.md) · [Full user guide](使用说明.txt) (Chinese)

When [reporting an issue](https://github.com/Interves/er-sync/issues), include both app versions, operating systems, steps to reproduce and the expected result. Remove pairing codes, device addresses, private paths and clipboard contents from screenshots.

ErSync is licensed under the [MIT license](LICENSE). QR codes use [ZXing.Net](https://github.com/micjahn/ZXing.Net). See the [third-party notice](ZXing.Net.txt).
