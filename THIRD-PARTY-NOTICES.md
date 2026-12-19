# Third-party notices

iDevice Studio is free software by CJR Labs, licensed under the GNU General Public License v3.0 (`LICENSE.txt`
next to the application). Source code: https://github.com/cjrlabs/iDeviceStudio-OSS. It includes the third-party
components listed below. Each one remains under its own license; the full license texts are in the `licenses` folder next to the application.

## 1. Native libraries (libimobiledevice suite)

These ship as separate DLLs next to `IDeviceStudio.exe` and are loaded at runtime (dynamic linking). You may replace
them with your own builds of the same libraries.

Built from the upstream sources with MSYS2/MINGW64 by https://github.com/chrstph-gg/libimobiledevice-suite (build
scripts public), release `v20261115`. The exact upstream commits are also listed in `versions.txt` next to the
application.

| Component | Files | Version (commit) | License | Source |
|---|---|---|---|---|
| libplist | libplist-2.0.dll | 3cfe224 | LGPL-2.1-or-later | https://github.com/libimobiledevice/libplist/tree/3cfe224 |
| libimobiledevice-glue | libimobiledevice-glue-1.0.dll | 10ddafa | LGPL-2.1-or-later | https://github.com/libimobiledevice/libimobiledevice-glue/tree/10ddafa |
| libusbmuxd | libusbmuxd-2.0.dll | e478ab4 | LGPL-2.1-or-later | https://github.com/libimobiledevice/libusbmuxd/tree/e478ab4 |
| libtatsu | libtatsu.dll | 726b6fa | LGPL-2.1-or-later | https://github.com/libimobiledevice/libtatsu/tree/726b6fa |
| libimobiledevice | libimobiledevice-1.0.dll, idevicebackup2.exe | fa0f791 | LGPL-2.1-or-later | https://github.com/libimobiledevice/libimobiledevice/tree/fa0f791 |
| libideviceactivation | libideviceactivation-1.0.dll | 9ca1851 | LGPL-2.1-or-later | https://github.com/libimobiledevice/libideviceactivation/tree/9ca1851 |
| libirecovery | libirecovery-1.0.dll | 3301fe7 | LGPL-2.1-or-later | https://github.com/libimobiledevice/libirecovery/tree/3301fe7 |
| idevicerestore | idevicerestore.exe | 6cead6b | LGPL-3.0 (source headers: LGPL-2.1-or-later) | https://github.com/libimobiledevice/idevicerestore/tree/6cead6b |

`idevicebackup2.exe` and `idevicerestore.exe` are unmodified upstream programs that iDevice Studio starts as separate
processes.

License texts: `licenses/LGPL-2.1.txt`, `licenses/LGPL-3.0.txt` (refers to `licenses/GPL-3.0.txt`).

## 2. Libraries used by the native libraries (MSYS2 MINGW64 packages)

Taken unmodified from the MSYS2 MINGW64 repository at the build date of the release above (2026-11-15). Sources:
https://packages.msys2.org (package `mingw-w64-x86_64-<name>`) and the upstream projects below.

| Component | Files | Version | License | License text |
|---|---|---|---|---|
| OpenSSL | libcrypto-3-x64.dll, libssl-3-x64.dll | 3.6.5 | Apache-2.0 | Apache-2.0.txt |
| curl | libcurl-4.dll | 8.23.0 | curl (MIT-style) | curl.txt |
| nghttp2 | libnghttp2-14.dll | 1.71.0 | MIT | nghttp2.txt |
| nghttp3 | libnghttp3-9.dll | MSYS2 | MIT | nghttp3.txt |
| ngtcp2 | libngtcp2-16.dll, libngtcp2_crypto_ossl-0.dll | MSYS2 | MIT | ngtcp2.txt |
| libssh2 | libssh2-1.dll | 1.11.1 | BSD-3-Clause | libssh2.txt |
| libpsl | libpsl-5.dll | MSYS2 | MIT | libpsl.txt |
| libidn2 | libidn2-0.dll | MSYS2 | LGPL-3.0-or-later (dual: GPL-2.0-or-later) | LGPL-3.0.txt |
| libunistring | libunistring-5.dll | 1.4.2 | LGPL-3.0-or-later (dual: GPL-2.0-or-later) | LGPL-3.0.txt |
| GNU libiconv | libiconv-2.dll | 1.19.1 | LGPL-2.1-or-later | LGPL-2.1.txt |
| GNU gettext runtime | libintl-8.dll | MSYS2 | LGPL-2.1-or-later | LGPL-2.1.txt |
| libxml2 | libxml2-16.dll | MSYS2 | MIT | libxml2.txt |
| libzip | libzip.dll | MSYS2 | BSD-3-Clause | libzip.txt |
| zlib | libz-1.dll, zlib1.dll | 1.4 | Zlib | zlib.txt |
| bzip2 | libbz2-1.dll | MSYS2 | bzip2-1.0.6 (BSD-style) | bzip2.txt |
| XZ Utils (liblzma) | liblzma-5.dll | 5.8.4 | 0BSD | xz.txt, xz-0BSD.txt |
| Zstandard | libzstd.dll | MSYS2 | BSD-3-Clause | zstd.txt |
| Brotli | libbrotlicommon.dll, libbrotlidec.dll | MSYS2 | MIT | brotli.txt |

For libidn2 and libunistring we use the LGPL-3.0-or-later option.

## 3. Compiled into IDeviceStudio.exe (.NET / NuGet)

The application is compiled with .NET Native AOT, so the following libraries are part of the executable.

| Component | Version | License | License text |
|---|---|---|---|
| .NET runtime and libraries (incl. Microsoft.Extensions.*, System.Diagnostics.EventLog) | 10.0 | MIT | dotnet-runtime.txt, dotnet-runtime-THIRD-PARTY-NOTICES.txt |
| Avalonia (Avalonia, .Desktop, .Win32, .Skia, .HarfBuzz, .Themes.Fluent, .Fonts.Inter, …) | 12.1.6 | MIT | Avalonia.txt |
| CommunityToolkit.Mvvm | 8.4.2 | MIT | CommunityToolkit.txt |
| SkiaSharp | 3.119.4 | MIT | SkiaSharp.txt |
| HarfBuzzSharp | 8.3.1.3 | MIT | HarfBuzzSharp.txt |
| MicroCom.Runtime | 0.11.6 | MIT | MicroCom.txt |
| Tmds.DBus.Protocol | 0.94.1 | MIT | Tmds.DBus.txt |
| Serilog, Serilog.Extensions.Hosting/Logging, Serilog.Sinks.Console/File | 4.4.0 / 10.0.0 / 6.1.1 / 7.0.0 | Apache-2.0 | Apache-2.0.txt |
| Velopack (installer and updates) | 1.2.161 | MIT | Velopack.txt |
| Microsoft.Data.Sqlite (reads Manifest.db of backups; .NET Foundation, dotnet/efcore) | 10.0.16 | MIT | dotnet-runtime.txt |
| SQLitePCLRaw (core, provider, batteries; © Eric Sink) | 2.1.14 | Apache-2.0 | Apache-2.0.txt |
| QRCoder (QR code in the update-block guide; © Raffael Herrmann, Shane Krueger) | 1.9.0 | MIT | QRCoder.txt |

## 4. Native graphics libraries (from NuGet)

| Component | Files | License | License text |
|---|---|---|---|
| Skia (via SkiaSharp) | libSkiaSharp.dll | BSD-3-Clause and others | Skia-HarfBuzz-native-THIRD-PARTY-NOTICES.txt |
| HarfBuzz (via HarfBuzzSharp) | libHarfBuzzSharp.dll | MIT ("Old MIT") and others | Skia-HarfBuzz-native-THIRD-PARTY-NOTICES.txt |
| ANGLE (via Avalonia.Angle.Windows.Natives) | av_libglesv2.dll | BSD-3-Clause | ANGLE.txt |
| SQLite (via SQLitePCLRaw.lib.e_sqlite3) | e_sqlite3.dll | Public domain | none required |

## 5. Font and data

| Component | Used for | License | License text |
|---|---|---|---|
| Inter (via Avalonia.Fonts.Inter; Inter Display outlines in the logo wordmark) | user interface font, logo | SIL Open Font License 1.1 | Inter-OFL-1.1.txt |
| AppleDB, commit `b1ba1725524414160cfa85b97350ab0c781be29b` (https://github.com/littlebyteorg/appledb) | bundled device database (device names, chips, release years), generated by `build/update-device-db.ps1` | MIT | AppleDB.txt |

## Source code for (L)GPL components

The (L)GPL components in sections 1 and 2 are unmodified. Their complete source code is available at the links above
(exact commits for section 1, MSYS2 source packages for section 2). The build scripts that produce the binaries are
public at https://github.com/chrstph-gg/libimobiledevice-suite.

Apple, iPhone and iPad are trademarks of Apple Inc. iDevice Studio is not affiliated with Apple Inc.
