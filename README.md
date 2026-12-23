<div align="center">

# FlowForge

**A node-based file processing pipeline for everyday file chores.**

Wire source, transform, and output nodes into reusable workflows for renaming,
resizing, converting, and filtering files. Run from a desktop GUI or the command line.

[![.NET](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white)](https://dotnet.microsoft.com)
[![C#](https://img.shields.io/badge/C%23-14-239120?logo=csharp&logoColor=white)](https://learn.microsoft.com/dotnet/csharp/)
[![Avalonia](https://img.shields.io/badge/Avalonia-11-8B44AC?logo=dotnet&logoColor=white)](https://avaloniaui.net)
[![License](https://img.shields.io/badge/license-MIT-blue)](LICENSE)
[![Status](https://img.shields.io/badge/status-personal%20%C2%B7%20actively%20developed-brightgreen)](#status)
[![CI](https://github.com/Wintersta7e/FlowForge/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/Wintersta7e/FlowForge/actions/workflows/ci.yml)

<br>

<img src="screenshots/editor-overview.png" alt="The photo sample open in the editor, with the settings of one Image Resize step on the right" width="900">
<br><sub>The sample <code>photo-versions.ffpipe</code> in the editor.</sub>

<img src="screenshots/run-results.png" alt="The same pipeline after a run, with one result line per written file" width="900">
<br><sub>The same sample after a run over four photos: three files written for each.</sub>

</div>

---

## Why

I built FlowForge for myself — a repeatable way to run the same boring file
chores (number a folder of files, resize a batch for the web, convert a pile
of images) without hand-writing a throwaway script every time.
It's **local-first**, **offline-capable**, and sends **no telemetry** — no
account and no network calls of its own; a folder on a network share is reached
through the operating system like any other path.

It's a personal tool, not a product — but it's open source under MIT, and if it
looks useful to you, you're welcome to clone it and give it a try. There's no
adoption goal and no support guarantees, but issues and PRs are read.

The same pipelines run from a desktop GUI or the command line
(`flowforge run my-pipeline.ffpipe`) — two front-ends over one shared core engine.

## Status

Actively developed personal tool. The engine, node library, desktop UI, and CLI
are all implemented and covered by an extensive test suite under
strict analyzers (StyleCop + Meziantou, warnings-as-errors). FlowForge opens
pipeline files saved by earlier versions, and the CLI refuses to run a file
whose saved settings now behave differently until it is re-saved. Treat it as a
working tool you can build and run, not a finished, packaged consumer app.

**Implemented:**
- Visual node editor — drag-and-drop canvas, pan/zoom (25–400%), wiring, Alt+click
  disconnect, rubber-band selection, full undo/redo
- 11 built-in node types (see [Features](#features))
- `flowforge` CLI — `run` with per-run input/output overrides, dry-run,
  `--format json`, and a defined exit-code contract
- Pipeline templates — Photo Import, Batch Rename, Web Export, Compress
- Real-time progress — live scan count, per-file status, throughput reporting
- "Molten Works" dark theme — cast-iron stations, chrome pipes, mercury beads
  that flow along the pipes while a pipeline runs
- Cross-platform via Avalonia: <!-- platforms -->Windows and Linux, built and tested in CI; macOS untested<!-- /platforms -->

**Not done yet:** packaged / signed installers.

## Features

Rename and image nodes never change the input folder — rename nodes copy nothing and change only the delivered name, and image nodes write their results into a private run folder. Only Folder Output writes to your folders. With `copy` the input files stay as they were, unless the output folder is the input folder or inside it and `overwrite` is on: then a delivered file may replace an input, and every input is still read as it was when the run started. `move` deletes each input file only after every delivery of it succeeded.

### Engine + CLI
- Pipeline runner with dry-run mode (**writes, moves and deletes nothing; lists folders and reads file sizes and dates; opens no file content**), full `CancellationToken`
  support, and structured progress events
- **11 built-in node types:**
  - *sources & outputs:* `FolderInput`, `FolderOutput`
  - *rename:* `RenamePattern`, `RenameRegex`, `RenameAddAffix`
  - *organise:* `Filter`, `Sort`
  - *image:* `ImageResize`, `ImageConvert`, `ImageCompress`
  - *metadata:* `MetadataExtract`
- Token-based renaming (`{name}`, `{date}`, `{counter}`, `{meta}`), regex
  find/replace with capture groups, and EXIF / file-metadata reads
- Atomic `.ffpipe` writes (write-to-`.tmp`-then-rename); path guards stop a
  rename or a delivery from escaping its folder
- Workflows are plain `.ffpipe` JSON — git-trackable, diffable, shareable
- `flowforge` CLI mirrors the GUI: per-run input/output overrides, dry-run,
  `--format json` for machine-readable output, exit codes (`0` success,
  `1` partial, `2` failure / bad args)

### Desktop editor
- Node-graph canvas (Nodify.Avalonia): pan, zoom (25–400%), drag, rubber-band selection
- Categorised node library with search and drag-to-canvas
- Properties panel — config forms auto-generated from node schemas (text,
  number, boolean, file/folder picker, dropdown) with hover tooltips
- Undo/redo (Ctrl+Z / Ctrl+Y) for every editor action; config-field edits
  coalesce into single entries
- Live execution log with success / fail / skip counts and per-file detail
- Template starters, recent-pipelines menu, zoom-to-fit, keyboard-shortcut help dialog

### Explicitly declined (not on the roadmap)
- Media transcoding (FFmpeg) • PDF processing • Authentication or accounts • Telemetry or analytics • Network calls or cloud sync • Commercially licensed canvas libraries

## Stack

| Layer | Choice | Notes |
|---|---|---|
| Core | .NET 10, C# 14 | Pure logic, no UI references; strict analyzers from commit one |
| UI | `Avalonia` 11 (MVVM), `CommunityToolkit.Mvvm` | Cross-platform desktop |
| Node graph | `Nodify.Avalonia` | Canvas, pan/zoom, typed-port wiring |
| Images | `SixLabors.ImageSharp` | Resize, convert, compress |
| Metadata | `MetadataExtractor` | EXIF / file-metadata reads |
| Logging | `Microsoft.Extensions.Logging` + `Serilog` | `ILogger<T>` everywhere; console + rolling file |
| DI | `Microsoft.Extensions.DependencyInjection` | `AddFlowForgeCore()` composition root |
| CLI | `System.CommandLine` | `run` command |
| Tests | xUnit + FluentAssertions | Linux and Windows CI legs |

## Quick Start

```bash
# Clone and build
git clone https://github.com/Wintersta7e/FlowForge.git && cd FlowForge
dotnet build

# Run the checks
dotnet test
dotnet format FlowForge.sln --verify-no-changes

# Desktop app
dotnet run --project src/FlowForge.UI

# CLI
dotnet run --project src/FlowForge.CLI -- --help
dotnet run --project src/FlowForge.CLI -- run pipeline.ffpipe --dry-run
```

.NET 10 SDK required to build from source.

## Layout

```
FlowForge/
├── src/
│   ├── FlowForge.Core/    # engine, nodes, serializer, settings (no UI deps)
│   ├── FlowForge.UI/      # Avalonia desktop app (MVVM)
│   └── FlowForge.CLI/     # flowforge CLI (System.CommandLine)
├── tests/
│   └── FlowForge.Tests/   # xUnit + FluentAssertions
├── samples/               # example .ffpipe pipelines
├── FlowForge.sln
├── Directory.Build.props  # .NET 10, analyzers, warnings-as-errors
└── .editorconfig          # code style + StyleCop / Meziantou rules
```

## Design Principles

1. **Local-first.** No network calls of its own, no telemetry, no account — everything runs on your machine, and a folder on a network share is reached through the operating system like any other path.
2. **Layered and testable.** `FlowForge.Core` is pure logic with no UI references; the UI and CLI are thin composition roots over the same engine.
3. **CLI is first-class.** Anything a pipeline does in the GUI runs headless from the CLI, with JSON output and a clear exit-code contract for scripting.
4. **Safe by default.** Dry-run writes, moves and deletes nothing; lists folders and reads file sizes and dates; opens no file content. Path guards stop a rename or a delivery from escaping its folder, and overwrite-with-backup is opt-in.
5. **Inspectable and reusable.** Pipelines are plain `.ffpipe` JSON — save them, diff them, re-run them.
6. **Strict from commit one.** TreatWarningsAsErrors, StyleCop + Meziantou analyzers, and a `dotnet format` gate enforced in CI.

## License

[MIT](LICENSE). The desktop app ships four OFL-1.1 font families (Instrument Serif, Oswald, JetBrains Mono, and Inter from <https://github.com/rsms/inter> inside the `Avalonia.Fonts.Inter` package) — see [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

---

FlowForge is a personal tool — built for everyday file chores, with no telemetry or analytics and no network calls of its own (a folder on a network share is reached through the operating system like any other path).
