# rcloneWinLE

**Your OneDrive as a real Windows drive. Portable, fast to set up, encrypted if you like.**

[Download](https://github.com/UncleRiot/rcloneWinLE/releases) · [Support](https://github.com/UncleRiot/rcloneWinLE/issues) · [Ko-fi](https://ko-fi.com/uncleriot)

<img width="671" height="396" alt="grafik" src="https://github.com/user-attachments/assets/c0fd5924-d0b1-4909-b9f6-0417dae2b85f" />



## Features

- 💾 **Drive letters, not sync folders** – open cloud files without keeping everything on your disk
- 🗂️ **Several drives at once** – different accounts, folders and letters
- 🔐 **Encryption built in** – use Rclone Crypt and see your files decrypted only on your PC
- 🎒 **Portable** – no installer, settings stay in one folder you can move
- 🚀 **Set and forget** – starts with Windows, connects automatically, lives in the tray
- 👀 **You see what's going on** – live transfers, and a warning while uploads are still waiting
- 🛟 **Easy to restore** – password-protected backup of settings and accounts
- ♻️ **Bring your setup** – import an existing `rclone.conf`
- 🎨 **Themes** – light, dark and 16 themes, in English or German

## rcloneWinLE vs. Rclone UI

| | rcloneWinLE | Rclone UI 4.0.1 |
|---|:---:|:---:|
| Focus | OneDrive as Windows drives | all providers, many tools |
| Native Windows UI (WPF) | ✅ | ❌ (WebView2) |
| No usage data sent | ✅ | ❌ (anonymous, on by default, can be turned off) |
| Holds back Windows shutdown while uploading | ✅ | ❌ |
| Rclone Crypt | ✅ | ✅ |
| Tray icon | ✅ | ✅ |
| Portable | ✅ | ✅ |
| Windows, macOS, Linux | Windows only | ✅ |
| Providers besides OneDrive | ❌ | ✅ |
| File manager, sync, schedules | ❌ | ✅ |
| Resume or discard leftover uploads | ❌ | ✅ |
| Crash log | ❌ | ✅ |

## Get started

You need Windows (x64), the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) and [WinFsp](https://winfsp.dev/rel/). The app can download Rclone for you.

1. Start `rcloneWinLE.exe` and follow the wizard
2. Sign in to OneDrive
3. Pick a drive letter and click **Connect**

## Good to know

- Wait for uploads to finish before you shut down.
- The local cache is **not** encrypted, even for Crypt drives.
- The project is still in development. Keep a backup of important data.

## Build it yourself

```powershell
dotnet build rcloneWinLE.slnx -c Release
```

More details: [Architecture](docs/ARCHITECTURE.md) · [Validation](docs/VALIDATION.md)

## Credits & license

Built on [Rclone](https://rclone.org) and WinFsp, with workflows adapted from Rclone UI. Licensed under [GPL-3.0](LICENSE), see [NOTICE](NOTICE.txt) and `licenses/` for third-party parts.
