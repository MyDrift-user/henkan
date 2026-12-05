# Third-party notices

Henkan is licensed under the GNU General Public License, version 3 or any later
version (see [LICENSE](LICENSE)). It uses the components below. None of the
bundled programs are kept in this repository: `tools/fetch-deps.ps1` downloads
them at build time from the addresses in [tools/deps.json](tools/deps.json),
checks their SHA-256, and the package build places them, together with their
own license texts, in the `tools` folder of the installed application.

The exact builds Henkan uses, and their complete source code, are published in
the [henkan-bundled-tools](https://github.com/MyDrift-user/henkan-bundled-tools/releases/tag/tools-2026-12).

## Programs bundled with the package

Henkan starts these as separate programs and passes them files on the command
line. They are not linked into Henkan.

| Program | Version | License | Source code |
|---|---|---|---|
| FFmpeg | 9.1 (n9.1-10-g918444b930), BtbN win64-gpl build | GPL-3.0-or-later (built with `--enable-gpl --enable-version3`, without non-free components) | FFmpeg at commit `918444b930`, and the build recipe [BtbN/FFmpeg-Builds](https://github.com/BtbN/FFmpeg-Builds) at commit `451e14d6`, which pins every library the build links in; both in henkan-bundled-tools |
| Ghostscript | 10.08.0 | AGPL-3.0-or-later | `ghostscript-10.08.0.tar.gz` in henkan-bundled-tools, from https://github.com/ArtifexSoftware/ghostpdl-downloads/releases/tag/gs10080 |
| 7-Zip | 26.06 | GNU LGPL-2.1-or-later, parts under the BSD 3-clause license, and the unRAR code under the unRAR license restriction (the code may not be used to create a RAR compatible archiver) | `7z2606-src.7z` in henkan-bundled-tools, from https://github.com/ip7z/7zip/releases/tag/26.06 |

Anyone distributing a built Henkan package passes these programs on in binary
form and must make their corresponding source available as their licenses
require. Henkan's own releases point to henkan-bundled-tools for that.

## Libraries

| Library | License | Project |
|---|---|---|
| Magick.NET, with the ImageMagick library and its bundled delegates | Apache-2.0 (Magick.NET), ImageMagick License (ImageMagick) | https://github.com/dlemstra/Magick.NET |
| Windows App SDK and WinUI 3 | MIT | https://github.com/microsoft/WindowsAppSDK |
| CommunityToolkit.Mvvm | MIT | https://github.com/CommunityToolkit/dotnet |
| Microsoft.Extensions.DependencyInjection and Logging | MIT | https://github.com/dotnet/runtime |
| Microsoft.Windows.CsWin32 (build time only) | MIT | https://github.com/microsoft/CsWin32 |
| xUnit (tests only) | Apache-2.0 | https://github.com/xunit/xunit |

## Programs used when installed

Henkan does not include or redistribute these. It uses them only when they are
already installed on the computer, under the user's own license.

| Program | How it is used |
|---|---|
| Microsoft Office (Word, Excel, PowerPoint) | through its COM automation interface |
| LibreOffice | as a separate program, `soffice.exe --headless` |

All product names are trademarks of their respective owners and are used here
only to say which programs Henkan works with.
