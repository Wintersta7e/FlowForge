# FlowForge

[![CI](https://github.com/Wintersta7e/FlowForge/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/Wintersta7e/FlowForge/actions/workflows/ci.yml)
[![Licence](https://img.shields.io/github/license/Wintersta7e/FlowForge)](LICENSE)
[![Last commit](https://img.shields.io/github/last-commit/Wintersta7e/FlowForge/main)](https://github.com/Wintersta7e/FlowForge/commits/main)
[![Target framework](https://img.shields.io/badge/dynamic/xml?url=https%3A%2F%2Fraw.githubusercontent.com%2FWintersta7e%2FFlowForge%2Fmain%2FDirectory.Build.props&query=%2F%2FTargetFramework&label=target%20framework)](Directory.Build.props)
[![Avalonia version](https://img.shields.io/badge/dynamic/xml?url=https%3A%2F%2Fraw.githubusercontent.com%2FWintersta7e%2FFlowForge%2Fmain%2Fsrc%2FFlowForge.UI%2FFlowForge.UI.csproj&query=%2F%2FPackageReference%5B%40Include%3D%27Avalonia%27%5D%2F%40Version&label=Avalonia)](src/FlowForge.UI/FlowForge.UI.csproj)

FlowForge runs the same steps on every file in a folder. It can rename, filter and sort files, and resize, convert and compress images. In the desktop app you choose a ready-made job or put the steps together yourself. You can run them there or from the command line.

![The page of the job Several versions. It asks for two folders and two sizes, and names the three folders it will write.](screenshots/job-page.png)

## How it works

A set of connected steps is called a pipeline. It starts with a Folder Input, which finds the files, and ends with a Folder Output, which saves the results. Files follow the connections. When a step is connected to several others, each of them gets every file.

Behind the job in the picture above is a pipeline that makes three versions of each photo. This is the same pipeline in the editor:

![The FlowForge editor with a pipeline of seven connected steps. The settings of the selected Image Resize step are on the right.](screenshots/editor-overview.png)

```mermaid
flowchart LR
    A["Folder Input<br>your photos"]
    A --> B["Folder Output<br>unchanged copies"]
    A --> C["Image Resize<br>2048 px"] --> D["Image Compress<br>quality 80"] --> E["Folder Output<br>web size"]
    A --> F["Image Resize<br>400 px"] --> G["Folder Output<br>thumbnails"]
```

The app saves a pipeline as an `.ffpipe` file, which the command line can run too.

## Steps

There are 12 kinds of step. The editor lists them on the left. A step in a pipeline is drawn as a box, which the app calls a station.

| Step | What it does |
| --- | --- |
| Folder Input | Finds the files in a folder, all of them or only names such as `*.jpg;*.png`. |
| Rename (Pattern) | Builds a new name from a pattern. `{name}_{counter:000}{ext}` turns `lake.jpg` into `lake_001.jpg`. The name can hold the date a photo was taken, and a `/` makes folders. |
| Rename (Regex) | Finds and replaces text in the name with a regular expression. |
| Rename (Add Affix) | Adds text before or after the name. |
| Filter | Passes on only the files that match conditions on name, extension, size or date. You choose them in a form. |
| Sort | Puts the files in order, for example before they are numbered. |
| Image Resize | Changes the width and height of an image. |
| Image Convert | Saves an image as JPG, PNG, WebP or TIFF. |
| Image Compress | Saves a JPG or WebP image at a lower quality to make the file smaller. |
| Metadata Extract | Reads details such as the camera model, so that Rename (Pattern) can use them. |
| Remove Metadata | Takes location, camera data, comments and previews out of JPEG, PNG and WebP. The picture itself is not changed. |
| Folder Output | Copies or moves the results to a folder. |

The [user guide](docs/USER_GUIDE.md#nodes) lists the settings of every step.

## Download

The [latest release](https://github.com/Wintersta7e/FlowForge/releases/latest) has a file for each system:

| System | File | Program to start |
| --- | --- | --- |
| Windows | `FlowForge-win-x64.zip` | `FlowForge.UI.exe` |
| Linux | `FlowForge-linux-x64.tar.gz` | `FlowForge.UI` |

Unpack the whole file, open the folder in it and start the program. You do not need to install .NET or anything else. The Linux version needs glibc, X11, Fontconfig and ICU, which most desktop systems have. It does not start on systems that use musl instead of glibc. Both files are for 64-bit Intel and AMD processors.

The programs are not signed, so Windows may warn you on the first start.

The third file of a release holds the sources of the picture library. You do not need it to use the app.

Now try [your first run](#your-first-run).

## Getting started

This part is about building FlowForge yourself. You need [Git](https://git-scm.com/downloads) and the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0). Get the code and start the app:

```bash
git clone https://github.com/Wintersta7e/FlowForge.git
cd FlowForge
dotnet run --project src/FlowForge.UI
```

The first start takes longer because the app is built first.

### Your first run

1. Start the app and click **Several versions**.
2. Under **From**, choose a folder with a few JPG or PNG photos. Under **To**, choose a folder for the results.
3. Click **DRY RUN**. The list at the bottom shows each file a real run would save and the folder it would go to. Nothing is written yet.
4. Click **IGNITE** to run the job.
5. Look in the folder you chose for the results. It now holds the folders `full`, `web` and `thumbs`.

The start screen has three more jobs. **Web Export** makes photos smaller and saves them as WebP; its step Remove Metadata takes out the location and camera data stored in them. **Photo Import** copies photos into a folder for each month and puts the date they were taken in front of their names. **Batch Rename** numbers files.

Click **Edit the steps** to see the pipeline behind a job and to change it. This is the editor after a run over four photos:

![The app after a run over four photos. The list at the bottom counts 12 saved files, three for each photo.](screenshots/run-results.png)

To make your own pipeline, press Ctrl+N and drag steps from the list on the left. To connect two steps, drag from the right edge of one to the left edge of the next.

## Command line

The download holds the command beside the app: `flowforge`, or `flowforge.exe` on Windows. In a copy of the source code, `dotnet run --project src/FlowForge.CLI --` takes its place.

This example uses a sample pipeline from the source code. It numbers the files in `input` and saves the copies in `renamed`. Both folders must exist, so create them first and put a few files in `input`.

```bash
dotnet run --project src/FlowForge.CLI -- run samples/batch-sequential-rename.ffpipe --input input --output renamed --dry-run
```

With `--dry-run` nothing is written. Leave it out to run the pipeline for real.

`--input` and `--output` replace the folders saved in the pipeline. If a pipeline has several Folder Outputs, `--output` changes only the first.

To build the `flowforge` command yourself, publish it to a folder of your choice:

```bash
dotnet publish src/FlowForge.CLI -c Release -o <folder>
```

### Exit codes

| Code | Meaning |
| --- | --- |
| 0 | No file failed |
| 1 | Some files failed, others were saved or already there |
| 2 | Every file failed, or the run was stopped or could not start |

The [user guide](docs/USER_GUIDE.md#cli-runner) covers the other options, including JSON output.

## What happens to your files

Rename and image steps never change the files in your input folder. Only Folder Output writes to your folders, and these settings decide how:

| Setting | Effect |
| --- | --- |
| Mode: `copy` (default) | The original files stay where they are. |
| Mode: `move` | Each original is deleted once this run has saved all its results. The output folder must already exist. |
| Overwrite Existing (off by default) | Off: a different file with the same name in the output folder is kept, and the new file is reported as failed. On: the file is replaced. |
| Backup Before Overwrite (off by default) | On: a file that is replaced is kept, with `.bak` added to its name. |

`copy` can still change an original in one case: if the output folder is the input folder or inside it, and Overwrite Existing is on, a result can replace an input file. A run does not read files from an output folder that lies inside the input folder.

You can run a pipeline again. Files already there with the same content are left alone, and `move` then keeps their originals.

A dry run writes, moves and deletes nothing. It opens photos only when you ask it to read the dates they were taken. With `move` it says which originals a real run will delete, which it will keep, and which it cannot tell yet. A real run cannot be undone, and stopping one does not remove the files it has already saved.

Limits:

- Copies keep the photo's metadata, including where it was taken, unless they pass through the step Remove Metadata. That step cleans JPEG, PNG and WebP files and refuses all others. The [user guide](docs/USER_GUIDE.md#remove-metadata-process) says what can still name a place after Remove Metadata. A TIFF copy loses some of the metadata too, but that is no safe way to hide a place.
- A pipeline that numbers files cannot add to an earlier run: a new file changes the numbers of the files after it.
- The image steps open JPG, PNG, WebP, TIFF and GIF files. They cannot open HEIC photos or BMP pictures, but you can still copy and rename those. Several versions copies HEIC photos to `full` and reports the two smaller versions as failed.
- The image steps refuse a picture that is damaged, animated or has several pages. It is reported as failed, and its original stays.
- There are no steps that change videos or PDF files.
- FlowForge makes no network calls of its own.

## Status

There is a [download](#download) but no installer, and support is not guaranteed. <!-- platforms -->It is built and tested on Windows and Linux; macOS is untested.<!-- /platforms -->

## For developers

The desktop app and the command-line tool use the same core project.

```mermaid
flowchart TD
    UI["FlowForge.UI<br>desktop app"] --> Core["FlowForge.Core<br>steps, runner, file format"]
    CLI["FlowForge.CLI<br>command line"] --> Core
```

| Folder | Contents | Main packages |
| --- | --- | --- |
| `src/FlowForge.Core` | Steps, pipeline runner, `.ffpipe` files | `NetVips`, `NetVips.Native`, `MetadataExtractor`, `Microsoft.Extensions.*` |
| `src/FlowForge.UI` | Desktop app | `Avalonia`, `Nodify.Avalonia`, `CommunityToolkit.Mvvm`, `Microsoft.Extensions.*`, `Serilog` |
| `src/FlowForge.CLI` | Command-line tool | `System.CommandLine`, `Microsoft.Extensions.*`, `Serilog` |
| `tests/FlowForge.Tests` | Tests for all three | `xunit`, `FluentAssertions`, `Avalonia.Headless.XUnit` |

```bash
dotnet build
dotnet test
dotnet format FlowForge.sln --verify-no-changes
```

`bash scripts/gate.sh` does all of this and also checks the packages for known vulnerabilities.

On Linux, the tests need `jq` and `unzip`.

Avalonia's build tools report anonymous data about each build to the makers of Avalonia. To turn that off, set the environment variable `AVALONIA_TELEMETRY_OPTOUT=1`. The finished programs are not affected.

CI builds and tests every pull request on Linux and Windows and checks the packages. These checks are required for a merge. The formatting check also runs but is not required.

## More

Read the [user guide](docs/USER_GUIDE.md), the notes on the [sample pipelines](samples/README.md) or the [changelog](CHANGELOG.md). Report problems in the [issues](https://github.com/Wintersta7e/FlowForge/issues).

FlowForge is released under the [MIT licence](LICENSE). The desktop app includes four OFL-1.1 font families: Instrument Serif, Oswald, JetBrains Mono and Inter. [Third-party notices](THIRD-PARTY-NOTICES.md) lists the licences of the fonts and packages.

The image steps use the libvips library, which is under the LGPL 3.0. It is a file of its own beside the app, so you can replace it with your own version. [This list](licenses/native-components.json) says where to get its sources, and those of the parts inside it.
