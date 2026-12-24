# Third-party notices

FlowForge is distributed under the MIT License (see [`LICENSE`](./LICENSE)). It redistributes the following third-party components under their own licenses:

## Fonts

The FlowForge desktop app ships four open-source font families under the SIL Open Font License, Version 1.1. The full licence text and each family's copyright notice are in [`src/FlowForge.UI/Assets/Fonts/OFL.txt`](./src/FlowForge.UI/Assets/Fonts/OFL.txt), which is copied inside the published folder at `Assets/Fonts/OFL.txt`.

| Font | Upstream | Licence |
| --- | --- | --- |
| Instrument Serif (Regular + Italic) | <https://github.com/Instrument/instrument-serif> | SIL OFL 1.1 |
| Oswald (Variable) | <https://github.com/googlefonts/OswaldFont> | SIL OFL 1.1 |
| JetBrains Mono (Variable) | <https://github.com/JetBrains/JetBrainsMono> | SIL OFL 1.1 |
| Inter (Thin, Light, Regular, Medium, SemiBold, Bold), shipped inside `Avalonia.Fonts.Inter.dll` from the `Avalonia.Fonts.Inter` NuGet package | <https://github.com/rsms/inter> | SIL OFL 1.1 |

## NuGet packages

Runtime and build-time dependencies are declared in the `*.csproj` files under [`src/`](./src) and [`tests/`](./tests). Each package retains its own licence — see each package's listing on <https://nuget.org> for details. Notable runtime dependencies:

- Avalonia (MIT)
- CommunityToolkit.Mvvm (MIT)
- NetVips (MIT)
- NetVips.Native (LGPL-3.0-or-later)
- MetadataExtractor (Apache 2.0)
- Serilog (Apache 2.0)
- Nodify.Avalonia (MIT)
- Microsoft.Extensions.* (MIT)
- System.CommandLine (MIT)

## Picture library

FlowForge uses the libvips library to read and write pictures. The library and its use are covered by the GNU Lesser General Public License, version 3. It is a file of its own beside the app, `libvips-42.dll` on Windows and `libvips.so.42` on Linux, and comes unchanged from the NuGet package `NetVips.Native`. You may replace that file with a version you have changed, and you may take FlowForge apart to find errors in such a version.

The file also holds other libraries. For these its licences ask that you can get the sources:

| Part | Licence |
| --- | --- |
| libvips | LGPL 3.0 |
| glib | LGPL 3.0 |
| libexif | LGPL 3.0 |
| libheif | LGPL 3.0 |
| librsvg | LGPL 3.0 |
| pango | LGPL 3.0 |
| fribidi | LGPL 3.0 |
| proxy-libintl | LGPL 3.0 |
| cairo | MPL 1.1 |

- **Sources** — a FlowForge release offers them for download beside the app, in `FlowForge-picture-library-sources.zip`, together with the scripts that build the file. [`licenses/native-components.json`](./licenses/native-components.json) lists each version, its address and its SHA-256.
- **Licence texts** — [`licenses/LGPL-3.0.txt`](./licenses/LGPL-3.0.txt), [`licenses/GPL-3.0.txt`](./licenses/GPL-3.0.txt), which the LGPL builds on, and [`licenses/MPL-1.1.txt`](./licenses/MPL-1.1.txt). NetVips, through which FlowForge calls the library, is under the MIT licence in [`licenses/NetVips-MIT.txt`](./licenses/NetVips-MIT.txt).
- **All parts** — the published folder holds the package's own list of every part and its licence, `licenses/NetVips.Native-THIRD-PARTY-NOTICES.md`, and their versions, `licenses/NetVips.Native-versions.json`.
- librsvg is built with Rust packages that its `Cargo.lock` names. Four of them, cssparser, cssparser-macros, selectors and dtoa-short, are under the MPL 2.0; their sources are on <https://crates.io>.

This software is based in part on the work of the Independent JPEG Group, and in part on the work of the FreeType Team (<https://freetype.org>).
