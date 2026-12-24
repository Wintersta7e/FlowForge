# Third-party notices

FlowForge is under the MIT License. A download of it also holds the work of others, under licences of their own. This file names each part, its licence and who holds the rights.

The paths below are those inside a download. FlowForge's own licence is in `LICENSE.txt`, and the texts of the others are in `licenses/`:

- `licenses/packages/` has a folder for each package, with its licence and, where it has them, its notices about the work of others.
- `licenses/native/` has a folder for each part of the picture library, and `licenses/native/rust-packages.txt` for the Rust packages in it.

## If you pass FlowForge on

Leave `LICENSE.txt`, this file and the folder `licenses/` with it, and do not remove any names or notices. Two parts ask for more: Microsoft's files in the Windows download, see [.NET](#net), and the [picture library](#picture-library). The licence texts decide; the sentences here only sum them up.

## Fonts

The desktop app holds four font families under the SIL Open Font License, Version 1.1. Its text and the holders of each family are in `Assets/Fonts/OFL.txt`.

| Font | Upstream | Licence |
| --- | --- | --- |
| Instrument Serif (Regular + Italic) | <https://github.com/Instrument/instrument-serif> | SIL OFL 1.1 |
| Oswald (Variable) | <https://github.com/googlefonts/OswaldFont> | SIL OFL 1.1 |
| JetBrains Mono (Variable) | <https://github.com/JetBrains/JetBrainsMono> | SIL OFL 1.1 |
| Inter (Thin, Light, Regular, Medium, SemiBold, Bold), inside `Avalonia.Fonts.Inter.dll` | <https://github.com/rsms/inter> | SIL OFL 1.1 |

## .NET

A download brings the .NET runtime along, so that nothing has to be installed first.

| Package | Licence | Holder |
| --- | --- | --- |
| `Microsoft.NETCore.App.Runtime.*` (the runtime) | MIT, two files on Windows excepted | .NET Foundation and Contributors |
| `Microsoft.NETCore.App.Host` (starts the programs) | MIT | .NET Foundation and Contributors |

In the Windows download, Microsoft puts two files of the runtime under its .NET Library License: `coreclr.dll` and `Microsoft.DiaSymReader.Native.amd64.dll`. The text is in `licenses/packages/Microsoft.NETCore.App.Runtime.win-x64/dotnet_library_license.htm`. Whoever uses the Windows download accepts Microsoft's terms for these two files. The Linux download has no such file.

You may pass these two files on as a part of FlowForge, or of a version you have changed, but not on their own. Whoever gets them from you has to agree to terms that protect them at least as much as Microsoft's do, so keep that text with them. By those terms you also answer for claims against Microsoft that come from your passing them on.

## Packages

| Package | Licence | Holder |
| --- | --- | --- |
| `Avalonia`, `Avalonia.Desktop`, `Avalonia.Fonts.Inter`, `Avalonia.FreeDesktop`, `Avalonia.Native`, `Avalonia.Remote.Protocol`, `Avalonia.Skia`, `Avalonia.Themes.Fluent`, `Avalonia.Win32`, `Avalonia.X11` | MIT | AvaloniaUI OÜ |
| `Avalonia.Angle.Windows.Natives` (ANGLE, Windows only) | BSD 3-Clause | The ANGLE Project Authors |
| `CommunityToolkit.Mvvm` | MIT | .NET Foundation and Contributors |
| `HarfBuzzSharp` | MIT | Xamarin, Inc. and Microsoft Corporation |
| `HarfBuzzSharp.NativeAssets.*` (HarfBuzz) | MIT | Xamarin, Inc. and Microsoft Corporation; HarfBuzz: Google, Inc. and others |
| `MetadataExtractor` | Apache 2.0 | Drew Noakes and contributors |
| `MicroCom.Runtime` | MIT | Nikita Tsukanov |
| `Microsoft.Extensions.*` | MIT | .NET Foundation and Contributors |
| `NetVips` | MIT | Kleis Auke Wolthuizen |
| `NetVips.Native.*` (the picture library, see below) | LGPL 3.0 | John Cupitt and others |
| `Nodify.Avalonia` | MIT | Rahul TR; the original Nodify: Miroiu Emanuel |
| `Serilog`, `Serilog.Extensions.Logging`, `Serilog.Sinks.Console`, `Serilog.Sinks.File` | Apache 2.0 | Serilog Contributors |
| `SkiaSharp` | MIT | Xamarin, Inc. and Microsoft Corporation |
| `SkiaSharp.NativeAssets.*` (Skia) | MIT; Skia: BSD 3-Clause | Xamarin, Inc. and Microsoft Corporation; Skia: Google Inc. |
| `System.CommandLine` | MIT | .NET Foundation and Contributors |
| `Tmds.DBus.Protocol` | MIT | Alp Toker, Tom Deseyn and others |
| `XmpCore` | BSD 3-Clause | Adobe Systems Incorporated |

## Picture library

FlowForge uses the libvips library to read and write pictures. The library and its use are covered by the GNU Lesser General Public License, version 3. It is a file of its own beside the app, `libvips-42.dll` on Windows and `libvips.so.42` on Linux, and comes unchanged from the NuGet package `NetVips.Native`. You may replace that file with a version you have changed, and you may take FlowForge apart to find errors in such a version.

The file holds these parts:

| Part | Licence | Holder |
| --- | --- | --- |
| libvips | LGPL 3.0 | The National Gallery, John Cupitt and others |
| glib | LGPL 3.0 | Red Hat, Inc. and others |
| libexif | LGPL 3.0 | Lutz Mueller and others |
| libheif | LGPL 3.0 | Dirk Farin and others |
| librsvg | LGPL 3.0 | The librsvg contributors |
| pango | LGPL 3.0 | Red Hat, Inc. and others |
| fribidi | LGPL 3.0 | Behdad Esfahbod, Sharif FarsiWeb, Inc., Dov Grobgeld and others |
| proxy-libintl | LGPL 3.0 | Tor Lillqvist |
| cairo | MPL 1.1 | Red Hat, Inc., University of Southern California and others |
| aom | BSD 2-Clause, Alliance for Open Media Patent License 1.0 | Alliance for Open Media |
| cgif | MIT | Daniel Löbl |
| expat | MIT | Thai Open Source Software Center Ltd, Clark Cooper and the Expat maintainers |
| fontconfig | Fontconfig licence (like MIT) | Keith Packard, Red Hat, Inc. and others |
| freetype | FreeType License | David Turner, Robert Wilhelm and Werner Lemberg |
| harfbuzz | MIT | Google, Inc. and others |
| highway | BSD 3-Clause | The Highway Project Authors |
| lcms | MIT | Marti Maria Saguer |
| libarchive | BSD 2-Clause | Tim Kientzle and others |
| libffi | MIT | Anthony Green, Red Hat, Inc. and others |
| libimagequant | BSD 2-Clause | Kornel Lesiński, Greg Roelofs and Jef Poskanzer |
| libnsgif | MIT | Richard Wilson, Sean Fox and Michael Drake |
| libpng | PNG Reference Library License 2 | The PNG Reference Library Authors |
| libtiff | libtiff licence (like MIT) | Sam Leffler and Silicon Graphics, Inc. |
| libultrahdr | MIT | The Android Open Source Project |
| libwebp | BSD 3-Clause | Google Inc. |
| libxml2 | MIT | Daniel Veillard and the Libxml2 Contributors |
| mozjpeg | IJG License, BSD 3-Clause, zlib License | Thomas G. Lane, Guido Vollbeding, D. R. Commander and others |
| pixman | MIT | Keith Packard, Red Hat, Inc. and others |
| zlib-ng | zlib License | Jean-loup Gailly and Mark Adler |
| rust-standard-library | MIT or Apache 2.0 | The Rust Project Contributors |
| rust-unicode-data | Unicode License 3.0 | Unicode, Inc. |
| llvm-runtimes | Apache 2.0 with LLVM exceptions | The LLVM Project's contributors |
| mingw-w64-runtime | Zope Public License 2.1 and others | The mingw-w64 project and others |

The last two are only in the Windows file. Some of the parts under the LGPL bring the text of an older version of it, which lets everybody use version 3 instead. `licenses/LGPL-3.0.txt` has that version, and `licenses/GPL-3.0.txt` the GPL it builds on. `licenses/MPL-1.1.txt` is for cairo.

librsvg is built with many Rust packages. `licenses/native/rust-packages.txt` lists each with its licence and holds the texts. The packages under the Mozilla Public License 2.0 are named there too, with its text.

**Sources.** The licences of the parts under the LGPL and the MPL ask that you can get the sources. To build the library you need those of its other parts too. So a release offers them beside the app, in the file whose name ends in `picture-library-sources.zip`: the sources of the parts in the list above and of all the Rust packages, and the scripts that build the library. Those of libnsgif are inside the archive of libvips. Only the last four in the list are left out, because they come with the compilers. `licenses/native-components.json` lists each version, its address and its SHA-256. If you pass FlowForge on, pass that file on too, or say where to get it and see to it that it stays there.

This software is based in part on the work of the Independent JPEG Group, and in part on the work of the FreeType Team (<https://freetype.org>). This product includes Gain Map technology under license by Adobe.
