# iDevice Studio

> Manage your iPhone and iPad on Windows. No iTunes needed.

**[idevicestudio.com](https://idevicestudio.com)** has the overview, screenshots and changelog.

iDevice Studio is a free Windows app for iPhones and iPads. Plug a device in and it tells you what you're holding:
model, chip, iOS version, storage, battery health and whether Activation Lock is on. It also reads crash reports and
explains them, updates and restores iOS (even from DFU), makes full backups on your own PC, and handles photos, apps
and files.

[![Latest release](https://img.shields.io/github/v/release/cjrlabs/iDeviceStudio-OSS?label=release&color=0066cc)](https://github.com/cjrlabs/iDeviceStudio-OSS/releases/latest)
[![Downloads](https://img.shields.io/github/downloads/cjrlabs/iDeviceStudio-OSS/total?color=0066cc)](https://github.com/cjrlabs/iDeviceStudio-OSS/releases)
[![Platform](https://img.shields.io/badge/platform-Windows%2010%20%7C%2011%20(x64)-0078d4)](https://github.com/cjrlabs/iDeviceStudio-OSS/releases/latest)
[![License: GPL-3.0](https://img.shields.io/badge/license-GPL--3.0-blue)](LICENSE)

![iDevice Studio showing the device page of an iPhone 17 Pro](docs/screenshot.webp)

## What it does

- **Device page:** model, chip, iOS version, storage, battery health with charge cycles and temperature, charging port
  and USB speed, Find My / Activation Lock status. Restart, shut down, recovery and DFU mode.
- **Diagnostics:** reads the crash reports on the device and sums up the last 30 days: unexpected restarts, kernel
  panics with hints on likely hardware causes, app crashes and memory warnings, each with a plain-language summary.
  Live device log with filter, pause and export.
- **Firmware:** shows which iOS versions Apple still signs for the model, downloads them with verified checksums
  (resumable) and installs them, as an update that keeps the data or a restore that erases it. Live DFU guide for
  every model, SHSH blobs for the versions signed right now.
- **Backup:** full backups on your PC, encrypted if you like, restore to the same or a new device. Browse any backup,
  export files, contacts as vCard or CSV.
- **Content:** export photos and videos with their original dates, install IPA files and delete apps, remove stuck app
  installs, copy files to and from apps that share their documents.
- **Tools:** check and repair Apple Mobile Device Support, erase one or many devices (with a Find My check), activate
  erased devices with Apple's server, stop iOS from offering updates and remove the block again.

Every action has a **Show details** log. **Expert mode** (Settings) shows every raw value, with search, copy and
export as TXT or JSON. Anything that depends on the iOS version says so instead of failing halfway.

The app is in English and German.

## Install

Download `Setup.exe` from the [latest release](https://github.com/cjrlabs/iDeviceStudio-OSS/releases/latest) and run
it. No admin rights needed for the app itself. On first start it checks for Apple Mobile Device Support and, if it's
missing, downloads it from Apple and verifies Apple's signature before installing it. iTunes isn't needed. A portable
ZIP is attached to every release as well.

> The app isn't code-signed, so Windows SmartScreen may warn the first time. Choose **More info → Run anyway**.
> Every release is checked on VirusTotal before it goes up.

Connect the iPhone or iPad with a USB cable and tap **Trust** on the device.

**Updates:** the installed app checks this repository's releases at start and asks before it downloads anything. An
update is only installed if its feed carries our signature, so a fork or a hijacked account can't push one.
**Betas** are published as pre-releases here; watch or star the repository to see them. The app never switches to a
beta on its own.

Requires Windows 10 or 11 (x64) and an iPhone or iPad with iOS 6 or newer.

## How it works

| Part | What it does |
|---|---|
| [libimobiledevice](https://libimobiledevice.org) | Talks to the device over USB (lockdown, AFC, diagnostics, installation proxy, backup, ...). The DLLs come from a pinned, checksum-verified build of the suite and are loaded dynamically, so you can replace them. |
| Apple Mobile Device Support | Apple's USB service (usbmuxd) on Windows. Downloaded from Apple's update catalog on first start, verified by size and Authenticode signer. |
| idevicerestore | Firmware updates and restores, run as a separate process with its output streamed into the log. |
| [ipsw.me](https://ipsw.me) and Apple's servers | List of iOS versions, firmware downloads (from Apple), signing status (TSS) and activation. |
| [AppleDB](https://github.com/littlebyteorg/appledb) | Bundled, offline device database for marketing names (pinned commit). |
| [Velopack](https://github.com/velopack/velopack) | Installer and updates from this repository's GitHub releases, with our own ECDSA signature on the feed. |

## Build from source

Requires Windows x64 and the .NET SDK 10 or newer.

```bash
dotnet build IDeviceStudio.slnx                       # build everything
dotnet run --project src/IDeviceStudio.App            # start the app
dotnet test --solution IDeviceStudio.slnx             # tests
dotnet publish src/IDeviceStudio.App -c Release -r win-x64 -o artifacts/publish   # Native AOT
```

- The build fetches the pinned native libraries into `native/win-x64` (`build/fetch-native.ps1`, pin in
  `build/native-libs.json`, SHA-256 verified). They come from a weekly MSYS2 build of upstream libimobiledevice.
- The Native AOT publish needs Visual Studio with **Desktop development with C++**.
- Your own builds don't update themselves; updates need the signature of the official releases.

## Caveats

- **Trust first:** most values need the device to be paired ("Trust this computer"). Without it the app shows what it
  can and says what's missing.
- **Newer iOS versions report less:** from iOS 17 on, many hardware values (MobileGestalt) are no longer available
  over USB. Where a value is missing, the app says so.
- **No developer services yet** (location simulation, screenshots). From iOS 17 on they need a tunnel that
  libimobiledevice doesn't provide.
- **Find My status** is read-only. A missing value is shown as unknown, never as off.
- **Windows only.** No macOS, Linux or ARM build is planned.

## What it won't do

No bypassing of Activation Lock or iCloud, no changing of IMEI or serial numbers. Apple's binaries (firmware, drivers,
disk images) are never redistributed; the app downloads them from Apple at runtime. Erase, restore and flash always
ask first and check Find My before they start.

## Privacy

**Your device data stays on your PC.** No account, no ads in the app, no telemetry.

**Internet connections** happen only for: update checks (GitHub), Apple Mobile Device Support (Apple), the list of
iOS versions (ipsw.me), firmware downloads, signing status and activation (Apple). IMEI and serial number are never
sent anywhere unless you explicitly start a function that needs them.

The full privacy policy is on [idevicestudio.com](https://idevicestudio.com/privacy/).

## Contributing

Issues are welcome: bugs, devices that behave oddly, ideas. iDevice Studio is developed in a private repository;
every release lands here as one commit with the complete source, tagged with its version. Pull requests are welcome
too. They are applied by hand and show up with the next release, credited to you.

| Where to start | Role |
|---|---|
| `src/IDeviceStudio.App` | Avalonia UI: views, view models (MVVM, compiled bindings only), styles, strings |
| `src/IDeviceStudio.Core` | Domain models, service interfaces, device database |
| `src/IDeviceStudio.Native` | P/Invoke bindings (`LibraryImport`) and safe handles for the libimobiledevice DLLs |
| `src/IDeviceStudio.Devices` | Device manager, lockdown, AFC, diagnostics and the other device services |
| `src/IDeviceStudio.Firmware` | ipsw.me, downloads, TSS, restore orchestration |
| `src/IDeviceStudio.Backup` | mobilebackup2, Manifest.db parser, decryption |
| `tests/` | xUnit tests |

Ground rules: the code stays Native AOT clean (no reflection-based libraries, `System.Text.Json` with source
generation only), (L)GPL tools only run as separate processes, and libimobiledevice is linked dynamically. Warnings
are errors.

### Translations

Every visible string lives in `src/IDeviceStudio.App/Resources/Strings.resx` (English) and `Strings.de.resx`
(German). A new string goes into both. A new language is a new `Strings.<code>.resx` plus an entry in the language
list in Settings.

### Device output

Logs and fixtures must not contain real IMEIs, serial numbers, UDIDs or Apple IDs. Replace them before you attach
output to an issue or a pull request.

## License

[GNU General Public License v3.0](LICENSE). Copyright © 2026 CJR Labs.

Third-party components keep their own licenses: see [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) and
[licenses/](licenses/). iDevice Studio is not affiliated with Apple Inc. iPhone and iPad are trademarks of Apple Inc.;
other names belong to their owners.

## Credits

Built by [CJR Labs](https://cjrlabs.com), on the shoulders of
[libimobiledevice](https://libimobiledevice.org),
[Avalonia](https://avaloniaui.net),
[Velopack](https://github.com/velopack/velopack),
[CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet),
[QRCoder](https://github.com/codebude/QRCoder),
[AppleDB](https://github.com/littlebyteorg/appledb) and the [Inter](https://rsms.me/inter/) typeface.
