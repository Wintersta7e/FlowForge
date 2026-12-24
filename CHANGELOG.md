# Changelog

All notable changes to this project will be documented in this file.

Versions 1.0.0–2.0.0 were tagged and released at the time; those tags and releases no longer exist, so these sections are a record only.

## [Unreleased]

## [3.0.0] - 2026-12-24

FlowForge is a desktop app that runs the same steps on every file in a folder: it renames, filters and sorts files, and resizes, converts and compresses pictures.

- **Jobs with a page of questions** — pick one of four jobs, say which folders to use, change a few settings and start it. You can also put the steps together yourself.
- **Several versions of each photo in one run** — for example full size, web size and a thumbnail, each in a folder of its own.
- **Names and folders by the date taken** — a photo can get the date it was taken in its name and go into a folder for that month.
- **Location and camera data removed** — the step Remove Metadata takes them out of JPEG, PNG and WebP files.
- **A dry run** — it lists what a run would save and writes nothing. When a pipeline moves files, it says which originals would be deleted, which would stay and which only the real run can decide.

For Windows, download `FlowForge-win-x64.zip`, unpack it and start `FlowForge.UI.exe`. For Linux, download `FlowForge-linux-x64.tar.gz`, unpack it and start `FlowForge.UI`. Both are for 64-bit Intel and AMD processors, and you do not need to install .NET. The `flowforge` command for scripts is in the same folder. The programs are not signed, so Windows may warn you on the first start.

### Before you update

- **Older pipeline files still open** — many steps work differently now, and the app lists the changes that matter for the file you open. Read the list and do a dry run before the first real run.
- **The command line waits for you** — `flowforge` does not run a file with such changes until you have opened and saved it in the app. On a computer without a desktop, read the changes it prints and then set `version` in the file to `2.0`.
- **Keep a copy of your pipeline files if you still use an older version** — saving writes the new file version, which older versions were not made for.
- **Look for "Breaking" in the lists below** — these entries can change what a pipeline does or what it saves.

### Changed

- **Breaking:** **Pipelines run along their connections, and their shape is checked before a run** — files travel only along connections, so a pipeline may branch and merge, and each output receives only what is wired to it; before, every transform ran on every file, an unconnected one included, and every output received every file. A connection into a source or out of an output, and a node on no path from a source to an output, are refused with a message naming that connection or node; every unknown node type and every connection to a missing node is listed, one per line, where only the first was reported.
- **Breaking:** **Rename and image nodes never change the input folder** — rename nodes copy nothing and change only the delivered name, and image nodes write their results into a private run folder only you can write (`%TEMP%\FlowForge\runs` on Windows, `FlowForge/runs` in your data folder on Linux and macOS), which needs room for every image the run rewrites and is deleted when the run ends; only Folder Output writes to your folders. Before, they renamed, resized, recompressed or converted the files in the input folder before delivery, so `copy` left changed files behind; now `copy` leaves the input files unchanged, and `move` deletes an input file only after every delivery of it succeeded. When the output folder is the input folder or inside it and `overwrite` is on, a delivered file may replace an input, but every input is still read as it was when the run started: a file takes the name of another input only once that input's own results are saved, and `move` never deletes a file a delivery of the run lands on. Folder Output's `mode` description, the README, the user guide and the samples README say so.
- **Breaking:** **Pipeline files are versioned** — FlowForge now saves pipeline files as version 2.0. A file saved by an earlier version still opens, but when its saved settings now behave differently the CLI prints each change and refuses to run it, a dry run included, exiting 2 until the file is re-saved in FlowForge. A file from a newer or unknown version is refused instead of being read as if it were current.
- **Breaking:** **One collision rule per run** — when two files in one run would be delivered under the same output name, the later one is saved with a `_1`, `_2`… suffix. Before, the later file failed with `overwrite` off and replaced the earlier one with it on. An existing file in the output folder is still replaced only with `overwrite` on, and a file whose backup would land on a name the same run delivers fails instead of overwriting it. A dry run lists each file under the name the run delivers it as, suffix included.
- **Breaking:** **`move` never creates its output folder** — when the folder is missing, every file fails with a message naming it, a dry run included, and the originals stay; subfolders inside an existing output folder are still created. Before, a `move` to a drive that was not connected created the folder on the disk below the mount point, delivered there and deleted the originals. `copy` still creates a missing output folder.
- **Breaking:** **Files already there are left alone** — when the output folder already holds a file of the same name, its content is compared with what the run would save. With the same content nothing is written, no backup is made and the file is reported as skipped and already there, whatever `overwrite` says; with different content it fails or is replaced as before. Files that clashed find their `_1`, `_2`… names again, also when one of the originals is gone and `overwrite` is on. Before, a second run failed on every file it had delivered, or replaced each one with itself and made a backup of it. `move` keeps an original when any of its results was already there. The CLI summary and its JSON count these files (`alreadyThere`), and the exit code counts them as successes.
- **Breaking:** **Filter reads sizes and dates, and refuses what it cannot read** — `greaterthan` and `lessthan` compare `size` and dates as numbers and dates, and `size` accepts `KB`, `MB` and `GB`; a 200 KB file used to pass `size greaterthan 10MB`. An unknown field or operator, or a size or date that cannot be read, is refused before the run. Conditions saved as text are read.
- **Breaking:** **`greaterthan` on a date means at that moment or later** — a Filter used to leave out a file dated exactly at the given moment.
- **Breaking:** **A slash in a new name makes a folder** — `/` and `\` in the pattern of Rename (Pattern), and in the replacement of Rename (Regex) with the scope `fullpath`, start a folder on every system. Rename (Pattern) used to leave the folders out. Rename (Regex) with the scope `filename` refuses a slash before the run; it used to fail for each file.
- **Breaking:** **A mistake in a pattern stops the run** — a part Rename (Pattern) does not know, such as `{dat}`, letters that are no part of a date, such as `YYYY`, minutes where the month was meant, a time in `{date}` or a brace without its partner is refused before the run, with what to write instead. Such parts used to end up in the names. `{date:d}` is now the day alone.
- **Breaking:** **New names are the same on every system** — a character Windows does not allow, such as `:`, becomes `_` when it comes from a photo's data, and stops the run when it is typed as part of the new name. Dots and spaces at the end of a name are dropped. An empty name, one Windows reserves, such as `CON`, and a pattern's name that is only an extension fail, and the original stays.
- **Breaking:** **Preserve Folder Structure works without a base folder** — with Source Base Path empty, files keep their folders below the input folder; before, the setting did nothing then.
- **Breaking:** **A run no longer reads its own results** — with Include Subfolders on, the files in an output folder inside the input folder are left out, and the run says how many. With `overwrite` on, new results may replace them. A run whose new names make folders in the input folder itself is refused.
- **Breaking:** **New pictures keep the date of their original** — a file written by an image step has the date its original was last changed, not the time of the run. Filter, Sort and the `File:` dates of Metadata Extract use the original's dates after an image step too.
- **Breaking:** **Image Resize `max` never enlarges** — a picture that already fits keeps its size.
- **Breaking:** **BMP is no longer written or opened** — a Convert step set to `bmp` stops the run with the list of formats, and a `.bmp` or `.dib` file fails by its name, in a dry run too. TGA, PBM and QOI files, which opened without being promised, are refused as well, and Image Resize no longer writes them. The image steps open JPG, PNG, WebP, TIFF and GIF.
- **Breaking:** **Pictures that cannot be read completely fail** — a damaged or cut-off picture, also one that lacks only its last bytes or is damaged outside a crop, was saved with a grey or black part; now the file fails and its original stays. Animated pictures and TIFFs with several pages fail instead of losing all but the first picture. So do a few kinds of TIFF, such as tiles packed as JPEG, and pictures over 268 million pixels or 65,535 pixels on a side. A valid BigTIFF opens.
- **Breaking:** **Image settings that cannot be used stop the run** — an unknown Resize mode ran as `max`, or as `stretch` with Maintain Aspect Ratio off; a DPI below 0 or written as text was ignored, and one above 65535 came out as another number in JPG files; a Compress format off its list failed for every file. Each is now refused before the run with what can be set instead.
- **Breaking:** **TIFF loses camera and date** — a TIFF copy no longer says which camera took the photo, and when, and copies made from a TIFF lose both too. The GPS position was already lost in TIFF.
- **Breaking:** **Pictures that need no change keep their file** — when a picture already has the format, the size and, if one is set, the DPI, Image Resize and Image Convert leave its content and date as they are; it used to be saved again, at a small loss for JPG and WebP. Converting a JPG to JPG only changes the ending. Image Compress always writes a new file.
- **Images are read and written by libvips** — the packages NetVips 3.2.0 and NetVips.Native 8.18.7 take the place of SixLabors.ImageSharp, and the published folder grows by about 17 MB. New files differ a little: TIFFs are packed with LZW and black-and-white ones become 8-bit grey; PNG drawings with few colours can come out larger; the colours of a resized JPG follow the quality of its brightness; CMYK JPGs are converted by their colour profile when they become PNG or WebP. Pictures with 16 bits per colour keep them in PNG and TIFF.
- **Less is carried over into a new picture file** — small previews stored inside a photo are left out, an HDR photo becomes a normal one, and a motion photo loses its film and the marks that announce it.
- **Transparent parts become white in JPG** — before, whatever colour was hidden there showed. The bars Image Resize adds with `pad` are transparent where the picture has transparency.
- **Compress to WebP always follows the quality** — pictures from PNG files ignored it and were often larger.
- **Breaking:** **File Filter ignores letter case in file names on every system** — on Linux, Folder Input now takes `PHOTO.JPG` for `*.jpg`, as it already did on Windows and macOS; before, such files were left out and nothing said so. `a.jpg` and `A.jpg` in one folder stay two files. A folder named in the pattern is still found the way the disk spells it.
- **New app icon** — molten metal flows from one bead into three pictures of different sizes. The window, the taskbar and the toolbar show the same picture, and small sizes have drawings of their own, so they stay clear.
- **The app starts with a job, not with a canvas** — a card on the start screen opens a page that asks for two folders and a few settings, shows what will be written and what happens to your originals, and has its own DRY RUN and IGNITE. **Edit the steps** opens the pipeline behind it, **Back to the page** returns, and a saved job opens on its page again. The four cards stand in one row; the one for compressing JPEGs is gone, and `samples/bulk-image-compress.ffpipe` does its work.
- **Photo Import files photos by month** — a photo taken on 1 May 2026 is copied to `2026/05/2026-05-01_10-20-30_name.jpg`. The page also asks for the names and for what to do with photos that have no date taken.
- **Web Export removes location and camera data** — the new step Remove Metadata does it, and author and copyright go too. To keep them, delete the step and connect the two beside it. Pipelines saved earlier keep their own steps.
- **A job's page explains more** — lists have a line of help below them, and **What will be written** names the folders a new name makes and photos saved without their location and camera data.
- **Web Export takes PNG photos, and jobs take `.jpeg`** — the job dropped every PNG it was given, and files that ended in `.jpeg` were left out.
- **HEIC photos are refused by name** — image steps say `HEIC photos cannot be opened; export them as JPEG first`, in a dry run too.
- **Results say where each file came from and went** — each row on the Output, Errors and Skipped tabs shows the file, its destination and the reason when it failed or was skipped; when a run has ended, the results of one photo stand together. Hovering a row shows the full paths and what each step did. A tab with more than 5,000 rows says how many it shows.
- **A dry run says what it would replace** — its summary counts the files a real run would write and replace, and each row says `replaces a file`, or `may replace a file` where only the run can tell; the command line prints the same, with a `Files to replace` line, and its JSON has `previewClaim` for each file. When the pipeline changes afterwards, the summary says the preview is out of date.
- **The Filter's conditions are a form** — each condition is a row with lists and a box, instead of JSON text. A size or date that cannot be read is explained under its row and stops the run. A list from a file that the form cannot show appears as text, with one condition per line, and is checked while you type.
- **All missing settings are named at once** — a run that cannot start because of its settings names every station concerned, by the name the app shows, and the field to fill in; before, it stopped at the first one and used names the app does not show.
- **Broken pipeline files are refused on open** — a file of the wrong shape, with two nodes of one id or with a key given twice is refused with a sentence saying where and why.
- **CLI executable name** — the CLI builds and publishes as `flowforge` (`flowforge.exe` on Windows), as the docs say; it was `FlowForge.CLI`. `dotnet run --project src/FlowForge.CLI` is unchanged.
- **Desktop app log files** — the desktop app writes its `logs` folder beside the executable instead of into the current working directory, and starts a new numbered file when a log reaches 10 MB instead of logging nothing more that day. The user guide names the dated files it writes.
- **README and user guide** — the README is written new in plain language, with three pictures of the app, two diagrams, a first run to follow and badges that read their values from the repository; supported platforms narrowed to Windows and Linux (macOS untested); dry-run wording matches what the code guarantees; the test count and the ".ffpipe stable across 2.x" sentence are gone. The guide names the .NET 10 SDK and shows how to build the `flowforge` command (`dotnet run --project src/FlowForge.CLI` or `dotnet publish src/FlowForge.CLI`), and its node tables gain an Example column. The no-network wording is narrowed to network calls of FlowForge's own; a folder on a network share is reached through the operating system like any other path.
- **Dependencies** — the desktop app's four Avalonia packages move to 11.3.24 in one change and the test project adds Avalonia.Headless.XUnit 11.3.24, so all five Avalonia packages share one version; MetadataExtractor 2.10.0, Microsoft.Extensions.* 10.0.16, Serilog 4.4.0, System.CommandLine 3.0.0 and Microsoft.NET.Test.Sdk 18.13.0. MetadataExtractor now writes every exposure time below one second as a fraction, so `{meta:EXIF:Exposure Time}` puts `1_100 sec` into a file name where it put `0.01 sec`. Meziantou.Analyzer moves to 3.x and the issues it flagged are fixed, among them a filter-node test that never awaited its assertion and so always passed. The Tmds.DBus.Protocol advisory suppression is dropped because Avalonia now resolves a patched version. The unused Bogus test dependency and the unused Avalonia.Diagnostics package are removed.
- **CI** — format, build-and-test, a Windows build-and-test leg and a dependency audit run as parallel jobs, with NuGet caching and per-job timeouts; CI also runs weekly and on demand, and a scheduled or manual run no longer cancels a push run on the same branch. Both test jobs fail when no test ran, when no UI test ran, or when the frames the headless UI tests rendered do not match the list of declared frames (a declared frame was not rendered, or an undeclared one was). The audit flags are passed on the command line, so NuGetAudit properties in the build files cannot switch the audit off; the audit fails when it scanned no project or when an advisory suppression matches no reported advisory. The CI and release workflows use the current major versions of the checkout, .NET setup and cache actions; the old pins targeted a runtime the CI runners now deprecate, with a notice on every run.
- **Stations lift on hover** — the station under the pointer rises by one pixel and settles back when the pointer leaves, so it is clear which station a click or drag will take.
- **The console shows DEMO mode** — while DEMO animates the canvas without a run, the console reads DEMO and "// demo — no files touched" instead of COLD and the idle caption, and shows no process id, since no run is in progress.
- **One progress bar** — the strip above the log no longer repeats the console's file count under a second, always-moving bar. It names what the run is doing: the scan count while files are found, `Stage n of m · title done/total` while a transform step works through its files (its place among the run's steps, its name, and how many of its files it has taken), then finished files over files found with the latest file's name.
- **The Output tab lists the files that succeeded** — files a filter drops and files that fail are listed only on their own tabs, and the Warnings tab is now called Skipped, as the run summary and each row call those files. Dropped and failed files used to fill the Output tab ahead of every file the run produced, and after 5,000 of them no produced file appeared there at all.
- **The editor marks what the pipeline check reports** — a station the check before a run would report (one on no path from a source to an output, or of an unknown type) shows a `!` beside its status light, and a connection it reports (the same connection twice in a loaded file) is drawn dashed; hovering either shows the check's message. The marks follow every edit, undo and redo, so a problem shows before a run is refused.
- **The toolbar names the open file** — the toolbar shows the open file's folder and name, trimmed to fit with the full path on hover, and for a pipeline not yet saved the name of its job, which Save proposes, or `untitled.ffpipe`; it showed `/pipelines/` and the window title. The version beside the logo is the build's major version instead of a fixed number.
- **Unsaved changes are protected** — the window title and the toolbar's file name end in ` *` while the pipeline differs from its last save, and undoing back to the save clears the mark. New, Open, Open recent, a template card and closing the window first ask whether to save, discard or cancel; if the save is cancelled or fails, nothing is replaced. All five used to drop unsaved work without asking.
- **Keys to preview, run and stop** — F5 starts a dry run, Ctrl+Shift+Enter starts the live run (never a single key, since a run changes files) and Esc stops a run in progress; with no run in progress Esc does what it did before. All three are listed in the shortcuts dialog, IGNITE's tooltip names its chord, and the dialog grows to fit its rows instead of cutting off its Close button.
- **Canvas gestures match the shortcuts dialog** — zoom runs from 25% to 400% (it was 10% to 200%). The shortcuts dialog lists middle- or right-drag to pan and the plain scroll wheel to zoom, instead of Space+drag and Ctrl+scroll, which did nothing, and adds Alt+click on a port to disconnect; the user guide lists the same shortcuts.
- **Smaller changes in the app** — a pipeline is fitted into view when its steps are first shown, and stations saved on one spot are laid out in a row · New, Open and the job cards wait while a run is going, and clear the results of the pipeline before · a refused run opens the Errors tab and leads to the question or station it is about · the run buttons stay in sight in a small window · the mouse wheel no longer changes a closed list box in the inspector.
- **Long station names show in full on hover** — stations keep their width, so a long title or subtitle still ends in an ellipsis; hovering the title or the subtitle now shows the whole text.

### Added

- **Remove Metadata** — a new step that takes location, camera data, comments and previews out of JPEG, PNG and WebP files. It does not save the picture again, so no quality is lost. A file that is damaged, animated or of another kind fails, and its original stays. The user guide lists what can still name a place.
- **Names with the date a photo was taken** — Rename (Pattern) has the new parts `{taken}`, `{modified}` (the date the file was last changed) and `{parent}` (the name of its folder). For photos without a date taken, the step uses the date of the file or reports them as failed, as you choose. The summary counts these photos, and so does the JSON (`withoutDateTaken`).
- **A dry run can read the dates** — on its own it opens no photo, so names with `{taken}` show the date of the file, and the summary says `dates taken not read`. **Read the dates** in the run log, or `--read-dates` on the command line, repeats it with the photos opened and shows the names a run gives. The JSON says `datesNotRead`.
- **A Filter can ask for any or none of its conditions** — before, every condition had to be true.
- **A list of what changed for old files** — a file from an older version opens with a list of the steps that now work differently, above the page or the canvas, until **Got it**. It counts as unsaved until it is saved; opening it writes nothing.
- **A warning when working copies may not fit** — before the first step a run compares the free space on the drive of its private folder with the files it may copy there. It warns in the log, on the command line and in the results panel, and goes on. A file that finds no room fails with a line that names the folder, and its original stays.
- **List boxes show a value they do not offer** — a value that is not on the list is shown with `(not available)` and kept until another is picked; the box used to look empty.
- **`.jfif` files count as JPG** — Image Compress keeps their name unless an Output Format is picked.
- **Downloads for Windows and Linux** — releases are now built for both systems, each with the app and the `flowforge` command in one folder. Before, only Windows was built, without the command. A release is offered only after all tests passed and both downloads were unpacked, checked and tried.
- **Every licence text is inside** — a download holds the licence of each package, of .NET and of all parts of the picture library. The [third-party notices](https://github.com/Wintersta7e/FlowForge/blob/v3.0.0/THIRD-PARTY-NOTICES.md) name each part, its licence and its holder.
- **The sources of the picture library** — a release offers them beside the app, together with those of every part and Rust package in it.
- **Several versions** — a new job that copies a folder of photos into three folders: full size, web size and thumbnails. Both sizes can be changed. HEIC photos go to the full-size folder only and are listed as failed for the other two.
- **A dry run says which originals a `move` deletes** — each original's log says that it would be deleted, that it would be kept and why, that the run replaces it with another file, or that this depends on files a dry run does not open. The CLI summary and its JSON count them (`originalsToDelete`, `originalsUndecided`).
- **A sample pipeline with branches** — `samples/photo-versions.ffpipe` turns one folder of photos into full-size copies, a web size and thumbnails.
- **Screenshots of the running app** — the pictures in `screenshots/` are rendered from the app itself, and `scripts/update-screenshots.sh` renders them again. The 2.0.0 entry "Screenshots refreshed" below was about design renders, not pictures of the app.

### Removed

- **Concept-render screenshots** — `screenshots/empty-state.png` and `screenshots/stations-running.png` were design renders, not app screenshots, and nothing referenced them.
- **Unused settings** — the unused `maxConcurrency`, `defaultInputFolder` and `defaultOutputFolder` settings; an existing settings file still loads, and the next save drops them.

### Fixed

- **Damaged XMP data costs only its own tags** — Metadata Extract still reads the other tags of the photo.
- **Numbers from a photo look the same in every language** — `{meta:KEY}` writes them with a decimal point.
- **A result can meet a folder of its name** — it is then saved with a number, such as `trip_1`; it used to fail.
- **Files that stay are never replaced, and replaced files keep their access rights** — with the input folder as output folder and `overwrite` on, a photo that a filter dropped, that did not open or that another program had changed was overwritten when another file got its name; now the other fails and says why, in a dry run too where it can tell. Files that trade names are all saved or put back. A replaced private file could become readable for others; now it and its backup stay private.
- **A file where a folder has to be is refused up front** — when Preserve Folder Structure needs a subfolder and a plain file has its name, the dry run reports the same failure as the real run; it used to promise a delivery.
- **A dry run marks more of the names it cannot be sure of** — a name or number that depends on an earlier picture the real run may refuse was shown as certain.
- **Two outputs that reach one folder by different paths no longer overwrite each other** — when one path ran through a link, both outputs could deliver the same name, and the second replaced the first, with `overwrite` off too; with `move` both originals were then deleted.
- **A file that appears at the last moment is not replaced** — on Linux and macOS a delivery to a new name could replace a file another program had put there an instant before, with `overwrite` off too. On a file system without hard links, a very short moment remains.
- **`move` tells `A.txt` from `a.txt`** — where a disk holds both as two files, delivering one of them deleted the other too, even when a filter had dropped it. Now each stays until its own results are saved; when the disk does not tell whether they are two files, both stay.
- **`move` waits for both ways to a file** — a file that two Folder Inputs reach by two paths, one of them a link, was deleted before both had delivered it.
- **Image Resize `dpi` means dots per inch for every source** — a picture that stored its resolution in another unit came out with a wrong value.
- **CLI errors are one line** — a broken pipeline file or an unexpected error exits with 2, not 1, and a refused file prints its reason without a stack trace; `--verbose` shows the details.
- **Labels no longer run into each other** — the line under the FLOWFORGE name in the toolbar and the code under a station's name in the inspector overlapped the text above them.
- **The user guide says what an image conversion loses** — a TIFF copy loses the photo's position, camera and date; a JPG, PNG or WebP copy of a photo in one of these three formats keeps them.
- **Image Resize `min` covers the box** — some pictures came out a pixel smaller than the given width or height; only one that was smaller to begin with does now.
- **No colour bleeds in from transparent parts** — the colour hidden under transparent pixels ran into the edges of a resized picture.
- **A private run folder deleted only in part is removed later** — when a delete stopped halfway, the rest stayed forever; now the next real run removes it.
- **A file with an unknown step leaves the open pipeline alone** — opening one emptied the canvas while the old file stayed open, so a save would have overwritten that file with nothing.
- **A long folder name stays off the toolbar's icons** — it covered them and hid the file name and its `*`; now the folder is shortened first.
- **`move` keeps a file that is still being written** — when an input's size or modification time differs from when the run found it, or on Linux another program still has it open for writing, the original stays and the file's log says so; Windows refuses to read such a file, so it fails and stays. On a file system that cannot tell who has a file open, such as a network share, only the size and time are compared. Before, `move` could deliver the first part of a file another program was still writing and then delete the original.
- **An earlier backup is never replaced** — when `photo.jpg.bak` exists, the next backup is saved as `photo.jpg_1.bak`, then `photo.jpg_2.bak`. Before, a second run with backups on replaced the first backup, and with it the only copy of the file the first run had overwritten.
- **Every result is on disk before `move` deletes an original** — a copy could still be only in memory when the original went, so a power cut could lose both. In a pipeline with a `move` this holds for the outputs set to `copy` too; a pipeline that only copies does not wait for the disk.
- **The README says which step removes metadata** — it said so of FlowForge as a whole, but image steps keep a photo's metadata, GPS position included. Only the new step Remove Metadata takes it out.
- **Photo Import template runs as shipped** — its metadata step was saved without the EXIF date key, so every run stopped with "MetadataExtract: 'keys' is required." The job no longer has that step.
- **Folder input skips links** — symbolic links and junctions are no longer yielded and linked folders are never scanned; an unreadable subfolder is skipped instead of triggering a top-level rescan; files whose names differ only by letter case are both found on case-sensitive file systems.
- **Correction to 1.6.0** — "FolderInputNode filters out symlinked files outside source root" held only for links whose path text pointed outside the root; links inside a recursive scan were followed. Fixed in this release.
- **Image conversion keeps other files** — converting `photo.png` to JPEG no longer overwrites and deletes an existing `photo.jpg`. A change of extension case only (`photo.JPG` → `.jpg`) keeps the converted file.
- **Image compression no longer mislabels files** — a format override now also gives the file the extension of the format it is encoded in (`photo.png` compressed to JPEG is delivered as `photo.jpg`) instead of writing JPEG bytes under the `.png` name.
- **Case-only renames** — a rename that changes only letter case no longer delivers a different file's contents on case-sensitive file systems, and a pattern that reproduces the same name no longer renames `a.txt` to `a_1.txt`.
- **Atomic folder output** — each file is copied to a temporary name and renamed into place, so a cancelled or failed copy no longer truncates an existing destination; backups are an atomic swap; a destination that is a link is refused; `move` deletes the source only after the copy is in place, and never when source and destination are the same file.
- **Output folders with links** — folder output refuses to deliver through a linked folder below the destination, and preserve-structure no longer treats a sibling folder whose name merely starts with the base folder's name as inside it.
- **CLI exit codes** — the CLI now exits 0 on success, 1 when some files failed and 2 on failure or invalid arguments, as documented. Every run used to exit 0 and argument errors exited 1.
- **CLI progress order** — the scan count now always prints before "Processing N files…"; the two lines could appear out of order.
- **User guide JSON example** — lists the keys the CLI actually writes (`isDryRun`, `duration`, `jobs`); it showed `durationMs` and `files`.
- **One Serilog version** — the CLI references Serilog 4.4.0 directly, the version the desktop app uses, so both can share one folder.
- **User guide node reference** — field tables are generated from each node's schema; several listed fields the nodes never had (Filter, Sort, Folder Input).
- **Templates and samples docs** — the template table is generated from the template library (the Photo Import pattern was wrong); menu and button names match the toolbar (Open, Recent, DRY RUN, IGNITE); samples are no longer called ready-to-run while their nodes open stacked.
- **Third-party notices** — the font licence is described where it ships (`Assets/Fonts/OFL.txt` in the published folder), not in a release zip that did not exist.
- **Output failures show their reason** — when an output node fails, its message now becomes the file's error, so the CLI prints an error line for the file and the UI's error tab lists it; both were empty.
- **Every file reaches progress and the log** — files a filter drops and files a transform fails now print their `[SKIP]` or `[FAIL]` line in the CLI, appear in the UI's log (failures on the errors tab, dropped files on the skipped tab) and count toward the progress bar; they used to report nothing, so the bar stopped short when a filter dropped files.
- **Runs start off the UI thread** — the folder scan and the nodes of a run ran on the editor's UI thread until the first file operation that had to wait, so the window could stop responding while a large folder was scanned or previewed.
- **Settings with a null recent list** — a settings file whose `recentPipelines` is `null` now loads as an empty list instead of failing and being overwritten with defaults.
- **Sort keeps ties in order** — Sort keeps the input order of files whose sort keys are equal, in both directions.
- **Toolbar icon buttons have accessible names** — New Pipeline, Open Pipeline, Save, Recent Pipelines, Undo, Redo, Fit to Screen and Keyboard Shortcuts are named for screen readers; their automation names were the icon's type name (`Avalonia.Controls.PathIcon`) or `?`, and the tooltip is only help text.
- **IGNITE paints the forge palette** — IGNITE and the shortcuts dialog's Close button showed the base theme's blue instead of the molten gradient; they now show the gradient, a brighter one on hover and a darker one while pressed. Checked boxes and other controls the base theme draws in its accent colour are orange instead of blue.
- **Body text uses the bundled Inter font** — the body font named Inter but not the copy the app ships, so body text fell back to whichever system font was installed; it now always uses the bundled Inter.
- **Tightly set text keeps its full letters** — the FLOW · FORGE wordmark, the empty canvas headline, station titles and the inspector's station title are set with a line height equal to their font size, which cut off the tops and tails of their letters; they now draw in full, with no change to layout.
- **Every glyph comes from a bundled font** — the DRY RUN half-disc and IGNITE's play mark had no glyph in their font and fell back to whatever system font had one; the half-disc is now drawn as an icon and the play and stop marks use the bundled monospace font. Log rows and the shortcuts dialog's keys named fonts only some systems install; they now use the bundled monospace font too.
- **Station subtitles stay readable while running** — a running station's heat glow lit the body behind its subtitle to almost the subtitle's own colour; while a station runs, its subtitle is now light text on a dark plate.
- **Readings come from the run** — the toolbar's SRC count and the canvas HUD's latency and error count show the current or last run, and the console shows the app's real process id while a run is in progress; all four were fixed text. The console's file count reads finished files over the files found, so it never passes the total. Station gauges and the HUD's memory reading show a dash, since nothing measures them.
- **Correction to 2.0.0** — the "animated gauge strip" and the "system HUD with lat/mem/err stats" showed fixed numbers that no run changed (gauges 86, 72 and 43; 6.2ms, 142MB and 0 errors). Fixed in this release: the HUD shows the run's latency and errors, and the gauges and the memory reading show a dash.
- **Long runs keep the log light** — the Output, Errors and Skipped lists build only the rows in view; each list used to build a full row of controls for every file it held, up to 5,000 per list, on the UI thread.
- **A refused or failed run can be read in full** — the summary beside the log tabs is trimmed to the space left, hovering it shows the whole message, and each line of the message is also a row on the Errors tab; a long refusal used to run past the window's edge with no way to read the rest. A refused pipeline no longer reports a scan first, so the CLI no longer prints "Scanning..." on the line of its error.
- **Docs name nodes as the editor does** — the user guide's node headings give the node library's group (Input, Process, Save To) instead of Source and Transform, and the samples README lists each sample's nodes by the names the editor shows, joined by arrows, instead of by their type keys.
- **Undo and Redo follow the history** — the toolbar's Undo and Redo buttons are enabled only when there is a step to undo or redo, and their tooltips name that step, for example "Undo Add Rename (Pattern) (Ctrl+Z)"; both buttons were always enabled. A disabled toolbar button keeps the toolbar's background and dims its icon.
- **Template cards describe their templates** — the empty canvas's cards are built from the template library, so each shows its template's real station count and says what it does; three counts were wrong and every description named steps its template does not take. When the canvas is too short for them, the cards scroll into view instead of running off its edge.
- **Inspector fields show true hints and fit the panel** — an empty number field's hint is the field's own placeholder or default, or nothing, instead of "0" (Counter Start now hints "1"); check boxes no longer repeat the label shown above them; and the field cards fit inside the inspector, where they used to run past its right edge, so a long multi-line value wraps within the visible card.
- **Station previews follow edits** — the config value a station shows under its title changes when the field is edited in the inspector and when that edit is undone or redone; it used to keep the value the station was created with until the pipeline was opened again.
- **Run controls stay on screen in a narrow window** — below 1200 px the toolbar's STN, PIPE and SRC counts give way, and below 1050 px the app's name beside the logo, so IGNITE and the shortcuts button stay visible down to the window's minimum width; a narrow window or a long file name used to push them off screen. In a narrow canvas the empty state's headline and hint wrap instead of being cut off, and neither the system readout nor the gesture caption at the canvas's top left shows through the template cards any more.
- **File shortcuts work** — Ctrl+N, Ctrl+O, Ctrl+S and Ctrl+Shift+S, listed in the shortcuts dialog, now start a new pipeline, open, save and save as; they did nothing. A Save As button sits beside Save in the toolbar.
- **Typing in the inspector keeps the field focused** — each typed character rebuilt the inspector and dropped the keyboard focus, so a field kept only the first character and a following Delete removed the station being edited; a save dropped the focus the same way. Typing and saving now leave the field focused; undo, redo and selecting another station still refresh the inspector.
- **Pipes that would close a loop are refused** — dropping a pipe on a station that already feeds the pipe's start, directly or through other stations, now adds nothing, like the other refused connections; the loop used to be drawn, leaving a pipeline that cannot run.
- **Number fields can be emptied** — emptying a number field in the inspector removes its value, as one undo step; the field used to keep its old number in the pipeline. Text that is not a number never reaches the pipeline and outlines the field in the error colour until a number replaces it. Redoing a cleared field clears it again; it used to store an empty value in its place.
- **One undo reverts a typed edit** — after typing into an inspector field, one Undo restores the value from before the typing, or removes it if the field had none; it used to restore only the text before the last keystroke. Typing after a save starts a new undo step, so Undo returns to the saved pipeline, and editing the same field on two stations in turn no longer drops the first station's edit from the history.
- **Undoing a delete selects the station again** — after deleting the selected station, Undo puts it back selected and the inspector shows its fields; the inspector used to stay empty.
- **A file dialog that fails to open no longer closes the app** — when the system's open, save or folder dialog cannot be shown, Open, Save, Save As and the inspector's browse buttons log the failure and change nothing; Open, Save and Save As used to end the app.
- **Alt+click disconnects a port** — Alt+click on a port removes every pipe on it as one undo step; the user guide listed disconnect among the undoable actions, but a pipe could only go with a deleted station.
- **Dry runs preview what the run does** — in a dry run Filter and Sort read real file sizes and dates (never file content), and image nodes refuse files over 500 MB and formats they cannot write, as the real run does; Filter and Sort used to see every file as size 0 with no dates, so the preview could drop files the real run keeps and order them differently. The CLI's dry-run summary ends with a `Checked at run or unresolved: n` line counting the files whose preview may still differ, and `--format json` gives each job's `previewMarker`.
- **Correction to 1.4.1** — "MetadataExtractNode, FilterNode, and SortNode performed disk reads during dry-run; now return defaults without file access" now holds only for Metadata Extract: in a dry run Filter and Sort read file sizes and dates, never content, so the preview keeps and orders files as the real run does.
- **Number fields read thousands separators** — a number typed with your own thousands separator, such as `1,920` with US English number formats, is stored as 1920; a number field used to store only the digits before the separator, so `1,920` typed as Image Resize's width stored 1. Text that is still not a whole number shows a line under the field naming the number the pipeline keeps, for example "Whole numbers only. The pipeline keeps 12."
- **The shortcuts dialog lists every redo key** — Ctrl+Shift+Z redoes like Ctrl+Y, but the shortcuts dialog and the user guide listed only Ctrl+Y; both now list it.

## [2.0.0] - 2026-04-23

### Added

- **Molten Works redesign** — cast-iron stations with chrome pipes, forge-amber / cyan / magenta / lime / purple palette, and embedded Instrument Serif / Oswald / JetBrains Mono typography. 11 hand-drawn forge-themed SVG icons (pit, mold, die, chisel, brand, sieve, rack, mill, crucible, press, loupe). Rebuilt top bar (FLOW·FORGE logo, pipeline path, STN/PIPE stats, IGNITE / QUENCH / DRY RUN buttons), operations library, inspector, and bottom console to match the concept.
- **Traveling mercury beads** — `MwMercuryDroplet` custom control renders four staggered beads riding each pipe's cubic bezier while a pipeline is running. Uses the same midpoint formula as the pipe so the bead tracks the rendered curve by construction.
- **Custom pipe shape** — `MwPipeConnection` replaces Nodify's `Connection` so the pipe and droplets share the exact same geometry. Five layered strokes for the chrome look (shadow / outer / core / inner channel / liquid).
- **Running-state visuals** — category-colored aura behind each station, pulsing heat glow inside the iron body, pulsing LIVE dot, animated gauge strip (opacity + color change), and mercury inner-dot + glow on active ports.
- **Canvas backdrop** — radial forge glow, cyan HUD wash, magenta corner brackets, 40×40 / 200×200 grid overlay, animated cyan scanline, 14 staggered ember particles rising from the bottom, system HUD with lat/mem/err stats.
- **DEMO button** — toggles the running-state visuals on every station and pipe without executing a real pipeline. Disabled while an actual run is in flight.
- **Shared pipe / bead geometry helper** — new `MwGeometry.IsFinite` validators are wired into the `StyledProperty` registrations on both `MwPipeConnection` and `MwMercuryDroplet`, so the two ends of the shared cubic reject the same class of non-finite input at the property boundary.

### Changed

- **Dark-only theme** — light theme support removed. Placeholder `Light` `ResourceDictionary` and runtime toggle dropped; `App.axaml` locks `RequestedThemeVariant="Dark"`. Toolbar theme-toggle button, `ToggleTheme` command, `IsDarkTheme` / `ThemeIcon` properties, and the `ActualThemeVariantChanged` subscription removed. **Breaking change for anyone who was using the light theme.**
- **Screenshots refreshed** — three new shots matching the redesigned UI (empty state hero, populated editor, running stations). Old pre-redesign screenshots deleted.

### Fixed

- **`PathGuard.EnsureWithinDirectory` trailing-separator bug** — a user-typed trailing backslash on the output folder, or a drive-root / UNC-share selected as the allowed root (`C:\`, `\\server\share\`), doubled the separator in the prefix check and rejected every valid child as "resolves outside". `Path.TrimEndingDirectorySeparator` normalization plus a new `PathGuard.NormalizedRootPrefix` helper that preserves a root-anchored trailing separator rather than doubling it. Same fix routed through `FolderInputNode` enumeration.
- **Empty-value validation** — `FolderInput`, `FolderOutput`, `RenamePattern`, `RenameRegex`, and `ImageConvert` now throw a friendly `NodeConfigurationException` naming the station when a required field is empty or whitespace, instead of letting raw `ArgumentException` / IO failures fan out per file.
- **Bool / int config silent corruption** — `JsonElement.GetRawText()` returned lowercase `"true"` / `"false"` but `BoolStringConverter.ConvertBack` emits `"True"` / `"False"`. Case mismatch on the first CheckBox round-trip re-fired `OnValueChanged`, pushed another UndoRedo entry, rebuilt Fields, produced another mismatched VM, and looped until the UI thread starved. `ConfigFieldViewModel` now normalizes bool values in its constructor, and an unparseable bool or int string no longer lands in a typed slot where `GetBoolean` / `GetInt32` would throw on next load.
- **Inspector blanking after CheckBox toggle** — `OnUndoRedoStateChanged` called `RefreshPropertiesPanel` synchronously inside a binding setter's event dispatch, detaching the very CheckBox whose event was still on the stack. Refresh now deferred via `Dispatcher.UIThread.Post`.
- **PropertiesView empty-state layout** — DockPanel default-Left docking made the empty-state prompt a narrow strip while the Fields `ScrollViewer` took `LastChildFill`. Wrapped both in a `Grid` so `IsVisible` alone controls which shows.
- **Execution progress bar scale** — `ProgressBar.Maximum` was `1` while the VM's `Progress` property scales to `0..100`, so the bar clamped to full at roughly 1 % on every real run. Maximum is now `100`.
- **Mercury droplet layout side effects** — positioning via `Canvas.SetLeft` / `SetTop` happened inside `MeasureOverride`, which writes layout-affecting attached properties during the measure pass. Moved to `ArrangeOverride` with `AffectsArrange` only; render output is position-independent.
- **Mercury droplet progress overshoot** — beads briefly flew off the pipe at animation keyframe boundaries. `ComputeBezierPoint` clamps `Progress` to `[0, 1]`, and the `StyledProperty` validators on Source, Target, Progress, and the pipe's offsets reject NaN / ±Infinity so the cubic geometry cannot be silently poisoned.
- **Running-state thread safety** — `ExecutePipelineAsync`'s `finally` flipped `ExecutionLog.IsRunning` on whatever thread `RunAsync` resumed on (typically a thread-pool thread), then mutated the node / connection `ObservableCollection` from off-thread. `UpdateRunningVisual` now guards with `Dispatcher.UIThread.CheckAccess` and re-posts when off-thread; the `finally` awaits `Dispatcher.UIThread.InvokeAsync(...)` so the next execute call sees the flipped flag at its guard.
- **Running-state on graph mutations** — stations and pipes added after the canvas was already in the "forge lit" state (template load, undo of a delete, bulk `Clear + Add`) stayed visually idle. `OnEditorRunningCollectionChanged` now seeds `IsRunning` on `NewItems` and re-syncs the whole canvas on `Reset`.
- **30+ regression tests** — trailing-separator enumeration across drive-root / UNC / user-typed paths, empty-value configs, bool / int unparseable-input rejection, bool round-trip idempotency, running-state + demo propagation, every registered TypeKey has a bespoke MwOpsMap entry whose category bucket matches its `NodeRegistry.GetCategoryForTypeKey`.

## [1.6.0] - 2026-04-02

### Fixed

- **Node connections broken since v1.4.0** — dragging a connection wire from any connector was offset and unusable; caused by `RotateTransform(45°)` applied directly to the Nodify Connector control, which rotated Nodify's internal coordinate calculations; moved rotation into a custom ControlTemplate Border so the diamond shape is preserved without affecting drag math
- **Atomic writes for image nodes** — ImageConvertNode and ImageResizeNode now use temp-file-then-rename pattern, preventing data loss on I/O errors or cancellation (previously wrote directly to target/original path)
- **Path traversal hardening** — PathGuard now validates backup paths in FolderOutputNode; RenameRegexNode fullpath scope uses PathGuard instead of hand-rolled check; FolderInputNode filters out symlinked files outside source root; CLI validates --input/--output directories exist
- **FilterNode thread safety** — removed mutable `_dryRun` instance field; parameter is now passed directly to helper methods
- **Semaphore disposal race** — PipelineRunner now fully drains in-flight tasks before disposing the semaphore
- **Buffered transform double-counting** — SortNode jobs were counted as both Skipped and Failed when flush failed; runner now skips early disposition for IBufferedTransformNode
- **ImageResizeNode missing ErrorMessage** — file-too-large failure now sets `job.ErrorMessage` (was null in UI)
- **FilterNode inconsistent date defaults** — missing-file paths now return `DateTime.MinValue` consistently (was `string.Empty` for live runs)
- **SortNode stale buffer** — buffer is cleared in Configure to prevent cancelled-run jobs bleeding into next run
- **NodeLibrary theme refresh** — brushes now update on theme toggle; search filter reapplied after refresh
- **Runner log diagnostics** — failure log messages now include `job.ErrorMessage`

### Changed

- **Full codebase audit** — 2-round review across 6 dimensions (security, leaks, performance, architecture, bugs, coverage) with 45+ issues resolved
- **Performance** — MetadataExtractNode reads EXIF once per file (was once per key); FilterNode uses single FileInfo per file; SortByKey uses index-based sorting; HashSet for SupportedFormats and InvalidFileNameChars lookups; static ValidFormats in ImageConvertNode
- **RecentPipelines validation** — AppSettings.Validate() now filters entries with null bytes, excessive length, relative paths, or whitespace
- **342 tests** — 20 new tests for FilterNode operators, date fields, RenamePattern conflict resolution, SortNode date sorting, RenameRegex fullpath I/O, null deserialization, RecentPipelines validation; cross-platform temp paths replacing hardcoded `/tmp/`; removed 2 redundant tests; strengthened assertions on FolderOutput content and SortNode ordering
- CommunityToolkit.Mvvm 8.4.1 → 8.4.2

## [1.5.0] - 2026-03-26

### Added

- **Meziantou.Analyzer** — added as a second analyzer alongside StyleCop for string correctness, regex safety, collection abstraction, and method complexity checks

### Changed

- **Stricter editorconfig** — re-enabled SA1503 (braces required), SA1402 (one type per file), SA1649 (filename matches type), SA1518 (trailing newline); upgraded `var` and accessibility modifier rules from suggestion to warning; added IDE0005 (unused usings) and CA1001 (IDisposable) enforcement
- **CA2007 enforcement in Core** — ConfigureAwait(false) now enforced by analyzer for all Core async methods
- **Per-project editorconfigs** — Core enforces CA2007, UI suppresses MA0004/CA2007 (needs sync context), CLI suppresses MA0047 (top-level statements), Tests relax MA0002/MA0005
- **One type per file** — split 12 types into separate files across Core (NodeCategory, ExecutionPhase, PhaseChanged, FilesDiscovered, FileProcessed, FileJobStatus, ConfigFieldType, NodeDefinition, Connection, CanvasPosition, PipelineTemplate) and UI (RecentPipelineItem)
- **Collection abstractions** — interface and model return types changed from `List<T>`/`Dictionary<K,V>` to `IReadOnlyList<T>`/`IList<T>`/`IDictionary<K,V>` throughout Core and consuming projects
- **String correctness** — added `StringComparer.Ordinal` to all dictionary/hashset constructors, `string.Equals` with `StringComparison` for all string comparisons, `CultureInfo.InvariantCulture` for all `TryParse` calls
- **Regex safety** — added `RegexOptions.ExplicitCapture` to FilterNode and RenamePatternNode regexes; added timeout to RenamePatternNode
- **Method complexity** — extracted helpers from PipelineRunner (6 methods) and CLI Program (7 methods) to stay under 80-line threshold
- **CLI structure** — refactored monolithic 228-line handler into focused methods: ConfigureLogging, LoadAndConfigurePipelineAsync, ApplyNodeOverride, CreateProgressReporter, PrintFileResult, PrintSummary, ToExitCode
- MetadataExtractor 2.9.0 → 2.9.2, FluentAssertions 8.8.0 → 8.9.0, coverlet.collector 8.0.0 → 8.0.1, CommunityToolkit.Mvvm 8.4.0 → 8.4.1

## [1.4.1] - 2026-03-14

### Fixed

- **Critical crash on bool config fields** — ToggleSwitch crashes with `PART_MovingKnobs` KeyNotFoundException when Molten Forge theme is active; replaced with CheckBox
- **Memory leaks** — PipelineNodeViewModel and PipelineConnectorViewModel event subscriptions to `ActualThemeVariantChanged` and `PropertyChanged` were never unsubscribed, preventing GC; added `Detach()` cleanup on node removal
- **Path traversal** — crafted filenames could escape output directories via RenamePatternNode, RenameAddAffixNode, RenameRegexNode (filename mode), and FolderOutputNode; added `PathGuard.EnsureWithinDirectory()` checks
- **ReDoS vulnerability** — RenameRegexNode compiled user-supplied regex with no timeout; added 2-second timeout matching FilterNode
- **Dry-run file I/O** — MetadataExtractNode, FilterNode, and SortNode performed disk reads during dry-run; now return defaults without file access
- **ImageCompressNode data loss** — overwrote original file in-place; now saves to temp file and swaps atomically
- **Output node error isolation** — first output node failure no longer prevents subsequent outputs from running
- **Silently dropped jobs** — transforms returning empty with Processing status are now counted as skipped
- **CTS race condition** — `Cancel()` and `Dispose()` on `_cts` could race; fixed with `Interlocked.Exchange`
- **Predictable temp files** — PipelineSerializer and AppSettingsManager used `.tmp` suffix; now use random GUID suffix
- **Serializer TOCTOU** — removed redundant `File.Exists` check before `ReadAllTextAsync`
- **Sync File.Exists on UI thread** — removed blocking call from `OpenRecentAsync`

### Added

- **Path traversal protection** — `PathGuard.EnsureWithinDirectory()` helper used by all rename nodes and FolderOutputNode
- **Decompression bomb guard** — 500 MB file size check and `MaxFrames = 1` decoder option on all image nodes
- **ImageResize dimension bounds** — width/height validated to 1-32768 in `Configure()`
- **Crash log handler** — unhandled exceptions write to `crash.log` in app directory
- **13 new tests** — cancellation, dry-run, path traversal, ReDoS timeout, bounds validation, serializer edge cases (322 total)

### Changed

- **ConfigureAwait(false)** — added to all Core async methods to avoid unnecessary UI thread marshaling
- **SortNode performance** — pre-compute sort keys to eliminate O(n log n) filesystem calls
- **FileJob property caching** — `Extension`, `FileName`, `DirectoryName` cached with lazy invalidation
- **Streaming serialization** — PipelineSerializer and AppSettingsManager stream to FileStream instead of string buffer
- **Execution log batching** — buffer FileProcessed events with 50ms DispatcherTimer flush to reduce UI layout thrashing
- **FilterNode normalization** — operator/field strings lowercased at configure time instead of per-file
- **ImageConvertNode encoder caching** — encoder created once in `Configure()` instead of per file
- **DRY refactoring** — extracted `ThemeHelper`, `NodeIconMap`, shared `ConfigHelper` test helper
- **Named event handlers** — anonymous lambdas replaced with named methods in EditorViewModel and MainWindowViewModel
- **NodeLibrary filtering** — reuses group VMs with `ApplyFilter()` instead of recreating per keystroke
- Microsoft.Extensions.* 10.0.3 → 10.0.5, System.CommandLine 2.0.3 → 2.0.5

## [1.4.0] - 2026-03-07

### Added

- **Molten Forge theme** — complete visual overhaul with warm amber accent, category-colored nodes (blue/green/amber), gradient tinted backgrounds, and diamond-shaped connectors
- **Light/dark theme toggle** — toolbar button to switch between dark and light variants at runtime; nodes, connectors, and all panels update dynamically
- **Custom node template** — rounded corners, emoji icons, config preview text, and category-colored headers replacing Nodify built-in node control
- **Node library icons** — colored icon boxes with category headers in the sidebar
- **Properties badge** — category-colored badge on the properties panel header

### Changed

- Theme resource keys renamed from `Midnight*` to `Forge*` across all views
- Node brushes rebuild dynamically on theme change via `ActualThemeVariantChanged`
- Hardcoded dark-mode colors replaced with theme resource lookups throughout XAML
- Updated screenshots for Molten Forge theme (editor-overview, node-pipeline, node-library, properties-panel)

## [1.3.0] - 2026-03-06

### Added

- **Undo/redo system** — full command-pattern undo/redo for all editor actions: add node, delete node(s), move node, connect, disconnect, and config changes
- **UndoRedoManager** — linked-list-backed stack with 25-entry cap, `StateChanged` event, and `PushOrCoalesce` for keystroke coalescing
- **6 undoable commands** — `AddNodeCommand`, `RemoveNodesCommand`, `MoveNodeCommand`, `ConnectCommand`, `DisconnectCommand`, `ChangeConfigCommand`, plus `CompositeCommand` for batch operations
- **Keyboard shortcuts** — Ctrl+Z (undo) and Ctrl+Y (redo) wired in the editor
- **Real-time progress reporting** — `PipelineProgressEvent` discriminated union (`PhaseChanged`, `FilesDiscovered`, `FileProcessed`) with live UI and CLI updates
- **Progress phases** — Enumerating → Processing → Complete with file discovery count throttled every 100 files
- **CLI progress output** — live scanning count and per-file status with lock-based thread safety
- **Execution log cap** — output, error, and warning tabs capped at 5,000 entries to prevent memory growth on large pipelines
- **309 tests** — 66 new tests covering undo/redo manager, all 6 commands, progress reporting, execution log view model, and editor undo/redo integration

### Fixed

- **SemaphoreSlim disposal** — proper await of in-flight tasks before disposing semaphore under cancellation
- **Command loss on exception** — undo/redo executes the operation before modifying the stack, preserving commands on failure
- **IsConnected recalculation** — `RemoveNodesCommand` splits removal and recalculation into two passes for correct multi-connection handling
- **Selection state restoration** — `RemoveNodesCommand.Undo()` restores node selection state from before deletion
- **Properties panel sync** — undo/redo refreshes the properties panel via `StateChanged` subscription instead of per-command callbacks
- **Pipeline Complete event** — only reported on successful completion, not on cancellation or failure

## [1.2.0] - 2026-03-05

### Changed

- **Dependency injection** — full DI container (`Microsoft.Extensions.DependencyInjection`) across Core, UI, and CLI projects
- **Structured logging** — replaced static `Serilog.Log.Logger` with dependency-injected `ILogger<T>` via `Microsoft.Extensions.Logging`; Serilog remains as the provider behind the abstraction
- **Core DI registration** — new `AddFlowForgeCore()` extension method as single source of truth for service registration (NodeRegistry, PipelineRunner, AppSettingsManager)
- **Node logger injection** — all 11 nodes receive typed `ILogger<T>` via `ILoggerFactory` in `NodeRegistry.CreateDefault()`
- **Test logging** — migrated all tests from Serilog boilerplate to `NullLogger<T>.Instance`
- **App startup safety** — guarded `App.Services` property throws descriptive error on DI failure instead of NRE
- **Shutdown resilience** — disposal wrapped in try-catch with `Log.CloseAndFlush()` fallback
- **Constructor guards** — `ArgumentNullException.ThrowIfNull` on all node, runner, and view model constructors
- **Diagnostic logging** — `LogDebug` in Configure methods and `LogWarning` on error paths for all nodes
- **DI cleanup** — `IDialogService` and `IServiceProvider` injected via constructor instead of service locator
- **Captive dependency fix** — `EditorViewModel` registered as singleton to match its actual lifetime in singleton `MainWindowViewModel`
- **Error handling** — replaced bare `catch {}` in `AppSettingsManager.SaveAsync`, narrowed CLI catch scope for DI vs pipeline errors
- **243 tests** — 7 new DI registration tests verifying service resolution and lifetimes

## [1.1.0] - 2026-02-28

### Added

- **File browser dialogs** — native OS open/save dialogs for pipeline files
- **Recent pipelines menu** — MRU list persisted across sessions with clear option
- **Backup before overwrite** — FolderOutput can create `.bak` (or custom suffix) backups of destination files before overwriting
- **Zoom-to-fit** — toolbar button to fit the entire graph into the viewport
- **Keyboard shortcuts help** — dialog showing all available keyboard shortcuts
- **JSON CLI output** — `--format json` flag on CLI runner for machine-readable output
- **Config field tooltips** — hover descriptions on all node configuration fields
- **Sample pipelines** — 4 ready-to-run `.ffpipe` files in `samples/` directory
- **236 tests** — expanded coverage for new features and edge cases

### Fixed

- **Backup suffix validation** — reject lone `"."` suffix that causes data loss on NTFS (trailing dots stripped)
- **Stale recent path removal** — case-insensitive matching and persist removal to settings file
- **Serilog stdout contamination** — route log output to stderr in `--format json` mode
- **Init race condition** — gate settings writes until initial load completes
- **MenuItem event handler leaks** — unsubscribe Click handlers before rebuilding recent menu
- **Business logic in code-behind** — moved `Path.GetFileName` from ToolbarView into ViewModel
- **Explicit CancellationToken** — pass `CancellationToken.None` intentionally on UI-initiated loads
- **Silent test pass** — sample pipeline tests now log skips and guard against false-green in CI
- **Event handler leaks** — prevent accumulation in CanvasView and ToolbarView on DataContext changes
- **Path traversal** — block `backupSuffix` values containing path separators or traversal sequences
- **AppSettings validation** — input validation and safe defaults for all settings
- **MetadataExtract** — accept string keys, remove async void, preserve graph name on load
- **Dead code removal** — cleaned up unused code across the codebase

### Changed

- Microsoft.NET.Test.Sdk 18.0.1 → 18.3.0

## [1.0.0] - 2026-02-20

### Added

- **Visual Node Editor** — drag-and-drop canvas with pan, zoom, wire connections, and rubber-band selection (Nodify.Avalonia)
- **11 built-in nodes**:
  - Input: Folder Input (recursive, glob patterns)
  - Process: Rename Pattern, Rename Regex, Rename Add Affix, Filter, Sort, Image Resize, Image Convert, Image Compress, Metadata Extract
  - Output: Folder Output (copy/move with timestamp preservation)
- **Pipeline engine** — topological sort execution, async concurrency, dry-run mode, cancellation support
- **Pipeline serialization** — `.ffpipe` JSON format with atomic writes
- **Node library sidebar** — categorized (Input/Process/Save To) with search
- **Properties panel** — auto-generated config forms from node schemas (text, number, boolean, file/folder picker, dropdown)
- **VS-style output panel** — tabbed Output/Errors/Warnings with badge counts, resizable via GridSplitter
- **Pipeline templates** — one-click starters: Photo Import, Batch Rename, Web Export, Compress
- **Midnight theme** — custom dark theme with GitHub Dark-inspired color palette
- **CLI runner** — `flowforge run <pipeline.ffpipe>` with `--input`, `--output`, `--dry-run`, `--verbose` flags
- **App settings** — cross-platform JSON persistence with sensible defaults
- **Structured logging** — Serilog with file and console sinks
- **202 tests** — full coverage across all nodes, runner, serializer, registry, templates, settings
- **Static analysis** — StyleCop + TreatWarningsAsErrors + EditorConfig enforced
- **CI/CD** — GitHub Actions for build/test/format, release automation, Dependabot
