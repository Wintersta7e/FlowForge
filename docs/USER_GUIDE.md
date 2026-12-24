# FlowForge User Guide

## Getting Started

### Installation

Download the file for your system from the [latest release](https://github.com/Wintersta7e/FlowForge/releases/latest) and unpack it:

- **Windows** — `FlowForge-win-x64.zip`; start `FlowForge.UI.exe` in the folder
- **Linux** — `FlowForge-linux-x64.tar.gz`; start `FlowForge.UI` in the folder

You do not need to install .NET. The programs are not signed, so Windows may warn you on the first start.

Or build from source (requires the .NET 10 SDK):

```bash
git clone https://github.com/Wintersta7e/FlowForge.git
cd FlowForge
dotnet run --project src/FlowForge.UI
```

### Your First Job

1. Launch FlowForge
2. Click a job on the start screen: **Several versions**, **Web Export**, **Photo Import** or **Batch Rename**
3. Answer the questions on its page. **From** is the folder to read and **To** the folder for the results; type a path or click **Browse**. The other boxes are filled in already
4. Read **What will be written**: it names each output folder and what goes into it, and the line beside the buttons says what happens to your originals
5. Click **DRY RUN** to list the files without writing any
6. Click **IGNITE** to run the job

When an answer is missing or cannot be used, the run does not start, and a sentence under the box says what to enter.

### The Steps Behind a Job

Every job is a pipeline. **Edit the steps** opens it on the canvas, and **Back to the page** returns to the questions. Page and canvas show the same settings, so a change on one side is there on the other. If you gave the targets of one question different values on the canvas, the page says `set separately in the steps`.

A job you save keeps its page and opens on it again. A pipeline without a page opens on the canvas.

To build a pipeline from scratch, drag nodes from the **Node Library** sidebar onto the empty canvas.

## The Editor

### Canvas

- **Pan** — right-click drag or middle-click drag
- **Zoom** — scroll wheel, from 25% to 400%
- **Select** — click a node, or rubber-band select multiple nodes
- **Move** — drag selected nodes
- **Connect** — drag from an output pin to an input pin to create a wire
- **Disconnect** — Alt+click a pin to remove every wire on it in one undo step
- **Delete** — select a node and press Delete
- **Undo** — Ctrl+Z to undo the last action (up to 25 steps)
- **Redo** — Ctrl+Y to redo the last undone action
- **Zoom to Fit** — click the toolbar button to fit the entire graph into view

### Keyboard Shortcuts

Press F1, or click the toolbar's **?** button, to show this list in the app:

<!-- shortcuts -->
- **Ctrl+N** — New pipeline
- **Ctrl+O** — Open pipeline
- **Ctrl+S** — Save
- **Ctrl+Shift+S** — Save as
- **Delete** — Remove selected nodes
- **Ctrl+0** — Zoom to fit all nodes
- **Middle/Right-drag** — Pan canvas
- **Scroll** — Zoom in/out
- **Alt+Click port** — Disconnect
- **Ctrl+Z** — Undo
- **Ctrl+Y** — Redo
- **Ctrl+Shift+Z** — Redo
- **F5** — Dry run (no files changed)
- **Ctrl+Shift+Enter** — Run pipeline
- **Esc** — Stop the running pipeline
- **F1** — Show this help
<!-- /shortcuts -->

### Node Library

The left sidebar lists all available nodes grouped by category:

- **Input** — nodes that enumerate files (Folder Input)
- **Process** — nodes that transform, filter, or sort files
- **Save To** — nodes that write output (Folder Output)

Type in the search box to filter nodes by name.

### Properties Panel

Click any node to see its configuration in the Properties panel. Fields are auto-generated from the node's schema and include:

- Text inputs, number inputs, booleans (checkboxes)
- File and folder pickers (native OS dialogs)
- Dropdowns for enumerated options
- One row for each condition of a Filter
- Hover any field label to see its tooltip description

A dropdown whose saved value is not on its list shows that value with `(not available)` behind it, and keeps it until you pick another. The mouse wheel does not change a closed dropdown.

A number field takes a whole number, with or without your own thousands separator: with US English number formats, `1,920` is stored as 1920. Text that is not a whole number is not stored: the field is outlined in the error colour, and the line under it names the number the pipeline keeps, for example `Whole numbers only. The pipeline keeps 12.` Emptying a number field removes its value. A job's page says it shorter: `Whole numbers only. It stays 1600.`

### Undo/Redo

FlowForge tracks all editor actions and supports full undo/redo:

- **Supported actions** — add node, delete node(s), move node, connect, disconnect, and config field changes
- **History depth** — 25 steps (oldest actions are dropped when the limit is reached)
- **Config coalescing** — rapid edits to the same config field (e.g., typing a path) are merged into a single undo entry; in a Filter, typing in one box of a row is one entry
- **Keyboard shortcuts** — Ctrl+Z (undo), Ctrl+Y or Ctrl+Shift+Z (redo)

Undo/redo state is cleared when you load a new pipeline or create a new one.

### Execution Log

The bottom panel shows pipeline execution results:

- **Output tab** — files that succeeded
- **Errors tab** — files that failed, and the reasons a run could not start
- **Skipped tab** — files that a filter dropped, and files already there
- **Progress bar** — live progress during execution
- **Rows** — one for each result, with the file it came from, the folder and name it goes to, and the reason when it failed or was skipped. When the run has ended, the results of one file stand together. Hover a row for the full paths and what each node did
- **Summary line** — total files, success/fail/skip counts, and duration; after a dry run, what a real run would do
- **Real-time progress** — file scanning count updates live during enumeration, followed by per-file processing status

## Nodes

A node is one step of a pipeline. The canvas draws it as a box called a station.

Rename and image nodes never change the input folder — rename nodes copy nothing and change only the delivered name, and image nodes write their results into a private run folder. Only Folder Output writes to your folders. With `copy` the input files stay as they were, unless the output folder is the input folder or inside it and `overwrite` is on: then a delivered file may replace an input, and every input is still read as it was when the run started. A file that a filter drops, that is already there or that fails in any step is never replaced: the file that would take its place fails instead, and stays too. `move` deletes each input file only after every delivery of it succeeded. A file that two Folder Inputs find is still one input file, also when one of them reads the folder through a link: it is deleted only after both have delivered it everywhere, and kept when any of those deliveries fails.

A file whose new name or path would leave the folder it belongs in fails with an error instead of being written elsewhere.

New names follow the same rules on every system, so a folder can be copied to Windows later. Dots and spaces at the end of a name are dropped. A name that is then empty, or that Windows reserves, such as `CON`, fails, and the original stays. The characters `< > : " | ? *` cannot be part of a Rename Pattern (outside its tokens), a Replacement, a Prefix or a Suffix: the run stops before it starts and names the character.

The private run folder is created in `%TEMP%\FlowForge\runs` on Windows, and in `FlowForge/runs` under your per-user data folder elsewhere (usually `~/.local/share/FlowForge/runs` on Linux). Each Process node handles every file before the first file is delivered, so the folder needs room for every image the run rewrites. The folder is deleted when the run ends; one a run could not delete, or not completely, is removed by the next live run. The log names the folder; on the command line, `--verbose` shows that line.

Before the first step, a run compares the free space on that drive with the size of the files it may copy there. When there is too little, it warns you and goes on. The app shows the warning above the rows of the results panel, during the run and after it, and the command line prints it once. Images count at their original size, so PNG and TIFF results may need more than the warning says. When the drive is full, the file fails with a line that names the folder, and its original is not deleted.

### Folder Input (Input)

Enumerates files from a directory. It leaves out files named `….<32 letters and digits>.kept`: those are originals a stopped run left under a second name (see Folder Output), and the log names them. With Include Subfolders on, it also leaves out the files in an output folder of the pipeline that lies inside the source folder, so a second run does not read the results of the first. The run says how many there were, for example `3 files in the output folder were left out.` A run that would save into the source folder itself, with new names that make folders there, is refused then.

File Filter compares file names without regard to letter case, so `*.jpg` takes `PHOTO.JPG` too. A pattern may start with a folder, such as `trip/*.jpg`; whether the letter case of that folder matters depends on the disk.

<!-- node-fields:FolderInput -->
| Field | Label | Required | Default | Options | Example | Description |
|---|---|---|---|---|---|---|
| `path` | Source Folder | yes | — | — | — | Root folder to scan for files |
| `recursive` | Include Subfolders | no | `false` | — | — | Search subdirectories recursively |
| `filter` | File Filter | no | `*` | — | `*.jpg;*.png` | Semicolon-separated glob patterns (e.g. \*.jpg;\*.png); letter case does not matter |
<!-- /node-fields -->

### Rename (Pattern) (Process)

Renames files using token-based patterns. A `/` or `\` in the pattern starts a folder: `{taken:yyyy/MM}/{name}{ext}` puts photos into a folder for each year, with one for each month in it.

| Token | Expands to |
|-------|-----------|
| `{name}` | File name without its extension |
| `{ext}` | Extension, with its dot |
| `{counter}` | Auto-incrementing number |
| `{taken:FORMAT}` | Date and time the photo was taken (e.g., `{taken:yyyy-MM-dd}`) |
| `{modified:FORMAT}` | Date and time the original was last changed, in your time zone |
| `{date:FORMAT}` | Day of the run; it has no time |
| `{parent}` | Name of the folder the original is in |
| `{meta:KEY}` | Metadata value (requires upstream Metadata Extract node) |

In a date format, `yyyy` is the year, `MM` the month and `dd` the day; `HH`, `mm` and `ss` are hour, minutes and seconds. `mm` is accepted only together with an hour. Put other text in quotes: `{taken:'Year 'yyyy}` becomes `Year 2026`. Without a format, a date is written like `2026-05-01`.

`{taken}` is the time the camera's clock showed; it is never converted to another time zone. It is the date the picture was taken. If the photo does not have that one, it is the date the picture was digitized, or else the date the photo says it was last edited. When there is none of them, or it cannot be read, Photos without a date taken decides: `modified` uses the date the file was last changed, and `fail` reports the photo as failed and leaves the original where it is, with `move` too. The summary counts these photos, for example `2 without a date taken`.

A `{meta:KEY}` token whose key the file does not carry expands to an empty string, and the file's log says so. A file whose new name is then only an extension, such as `.jpg`, fails.

In the text a token stands for, slashes and characters Windows does not allow are written as `_`. A token this node does not know, such as `{dat}`, a brace without its partner, or a date or number format that cannot be read stops the run before it starts. The message says what to write instead.

<!-- node-fields:RenamePattern -->
| Field | Label | Required | Default | Options | Example | Description |
|---|---|---|---|---|---|---|
| `pattern` | Rename Pattern | yes | — | — | `{name}_{counter:000}{ext}` | {name}, {ext}, {counter:000}, {taken:yyyy-MM-dd}, {modified:yyyy-MM-dd}, {parent}, {date:yyyy-MM-dd} (today), {meta:KEY}. A / starts a folder. |
| `startIndex` | Counter Start | no | `1` | — | — | Starting number for {counter} token |
| `dateTakenFallback` | Photos without a date taken | no | `modified` | `modified`, `fail` | — | modified: use the day the file was last changed. fail: leave the photo where it is and say so. |
<!-- /node-fields -->

### Rename (Regex) (Process)

Regex find-and-replace on filenames. With the scope `fullpath`, the regex sees the whole path, and a `/` or `\` in the replacement starts a folder. With `filename`, the replacement cannot contain either.

<!-- node-fields:RenameRegex -->
| Field | Label | Required | Default | Options | Example | Description |
|---|---|---|---|---|---|---|
| `pattern` | Regex Pattern | yes | — | — | `\d+` | Regular expression to match against filename (e.g. \\d+ or \\.jpe?g$) |
| `replacement` | Replacement | yes | — | — | — | Replacement string ($1, $2 for capture groups) |
| `scope` | Scope | no | `filename` | `filename`, `fullpath` | — | filename: match name only, fullpath: match entire path |
<!-- /node-fields -->

### Rename (Add Affix) (Process)

Adds a prefix and/or suffix to filenames. Neither can contain a `/` or `\`.

<!-- node-fields:RenameAddAffix -->
| Field | Label | Required | Default | Options | Example | Description |
|---|---|---|---|---|---|---|
| `prefix` | Prefix | no | — | — | — | Text to prepend before filename |
| `suffix` | Suffix | no | — | — | — | Text to append after filename (before extension) |
<!-- /node-fields -->

### Filter (Process)

Passes on the files that meet the conditions. How many must be true says whether that means every condition (`all`), at least one (`any`) or not a single one (`none`); `any` and `none` need at least one condition. The other files are skipped: they are not delivered, and they are listed on the Skipped tab.

The Properties panel shows each condition as a row: what to look at, how to compare it, and with what. **+ Add a condition** adds a row, and **×** removes one. A size or date that cannot be read stays as you typed it, and the line under it says what to write.

Sizes and dates can be compared by order. In the form this is `larger than` and `smaller than` for a size, `from` and `before` for a date; in a pipeline file it is `greaterthan` and `lessthan`:

- `size` takes a number of bytes, or a number with `KB`, `MB` or `GB`, such as `500000`, `10MB` or `1.5 GB`. 1 KB is 1,024 bytes.
- `createdAt` and `modifiedAt` take an ISO date, with a time if you need one, such as `2026-05-01` or `2026-05-01T14:30`. The time is UTC unless it ends in an offset such as `+02:00`, and a date alone means its first moment. `greaterthan` means at that moment or later, `lessthan` before it.

Both dates are those of the original file, also after an image node. `size` is the size the file has when it reaches the filter.

In a pipeline file the conditions are a JSON list. When the form has no rows for what is there, a text box shows it instead, with one condition per line. The box checks the list while you type. Text that is not a whole list is not stored, and the line under the box says so: `This is not a whole list: check its quotes, commas and brackets. The pipeline keeps what it had.` Undo first takes back such text.

The other operators compare text, and `size` is then the number of bytes: `equals` `10MB` matches nothing. A condition with an unknown field or operator, or with a size or date that cannot be read, stops the run before it starts and names the condition.

<!-- node-fields:Filter -->
| Field | Label | Required | Default | Options | Example | Description |
|---|---|---|---|---|---|---|
| `match` | How many must be true | no | `all` | `all`, `any`, `none` | — | all: keep a file when every condition is true, any: when at least one is, none: when not a single one is |
| `conditions` | Conditions | yes | — | — | `[{"field":"extension","operator":"equals","value":".jpg"}]` | What to look at, how to compare it, and with what. In the pipeline file this is a list. Fields: extension, filename, size, createdAt, modifiedAt. Operators: equals, notequals, contains, startswith, endswith, matches; for sizes and dates greaterthan and lessthan. A size is a number of bytes or a number with KB, MB or GB (10MB), and a date is written 2026-05-01 or 2026-05-01T14:30. For dates, greaterthan means at or after |
<!-- /node-fields -->

### Sort (Process)

Reorders files in the pipeline. Dates are those of the original file, also after an image node; `size` is the size the file has at this point.

<!-- node-fields:Sort -->
| Field | Label | Required | Default | Options | Example | Description |
|---|---|---|---|---|---|---|
| `field` | Sort Field | no | `filename` | `filename`, `extension`, `size`, `createdAt`, `modifiedAt` | — | File property to sort by |
| `direction` | Direction | no | `asc` | `asc`, `desc` | — | asc: smallest/oldest first, desc: largest/newest first |
<!-- /node-fields -->

### Image Resize (Process)

Resizes image files and keeps their format. With `max`, the default mode, a picture that already fits the given width and height keeps its size: 800×600 into 2048×2048 stays 800×600. With only one of the two set, that side alone is the limit. `min` makes a picture smaller as long as it still covers both sides, and never enlarges it. `crop`, `pad` and `stretch` do enlarge smaller pictures. The bars `pad` adds are transparent in a picture that has transparency, and black in others.

A resized JPG keeps the quality of its source; where that differs for brightness and colour, both follow the brightness.

#### Which pictures the image nodes open

Image Resize, Image Convert and Image Compress open JPG, PNG, WebP, TIFF and GIF files. A `.jfif` file counts as JPG. FlowForge refuses a picture it cannot read completely, even if other programs still show it. A refused picture fails with the reason, its original stays, and the other files go on. These are refused:

- **HEIC and BMP** — files named `.heic`, `.heif`, `.bmp` or `.dib`, in a dry run too. Export HEIC photos as JPEG and save BMP pictures as PNG first. The job Several versions therefore copies a HEIC photo to its full-size folder only; the web size and the thumbnail are listed as failed.
- **Other content under a picture's name** — only the real run finds out.
- **Damaged or incomplete pictures** — also when the damage is outside the part that `crop` keeps.
- **Animated pictures and TIFFs with several pages** — only single pictures can be changed.
- **A few kinds of TIFF** — for example tiles packed as JPEG, or colours stored as fractions. Save such a file as PNG first.
- **Very large pictures** — files over 500 MB, more than 65,535 pixels on a side or more than 268 million pixels. A JPG can have at most 65,500 pixels on a side and a WebP 16,383.

#### Pictures that need no change

When a picture already has the format, the size and, if one is set, the DPI you ask for, Image Resize and Image Convert keep its file exactly as it is, with everything in it. Only its name may change: Image Convert to `jpg` turns `.jpeg` into `.jpg`. Image Compress always writes a new file. A dry run does not check this, so it cannot say which ones stay. A picture that stays and goes back into its own folder under its own name counts as already there, and `move` keeps it.

<!-- node-fields:ImageResize -->
| Field | Label | Required | Default | Options | Example | Description |
|---|---|---|---|---|---|---|
| `width` | Width (px) | no | — | — | — | Target width in pixels (leave blank to auto-calculate from height) |
| `height` | Height (px) | no | — | — | — | Target height in pixels (leave blank to auto-calculate from width) |
| `mode` | Resize Mode | no | `max` | `max`, `min`, `crop`, `pad`, `stretch` | — | max: shrink to fit within bounds and never enlarge, min: shrink but still cover the bounds and never enlarge, crop: fill and trim, pad: fit with margins, stretch: distort to exact size |
| `maintainAspect` | Maintain Aspect Ratio | no | `true` | — | — | Preserve original width-to-height ratio |
| `dpi` | DPI | no | — | — | — | Output resolution in dots per inch, up to 65535 (0 or blank keeps the original) |
<!-- /node-fields -->

### Image Convert (Process)

Converts images between formats.

Converting a JPG, PNG or WebP to another of these keeps the photo's metadata. A TIFF copy loses the camera, the date and the GPS position, and so does every new file made from a TIFF. This is a side effect of the conversion, not a reliable way to hide where a photo was taken: the file can name the place elsewhere too, and a TIFF that needs no change keeps everything. Use Remove Metadata to take the position out.

JPG has no transparency, so transparent parts become white; the other formats keep them. TIFF files are packed with LZW, which keeps every pixel. A PNG or GIF becomes a lossless WebP, a JPG or TIFF one with a quality of 75. PNG and TIFF can hold 16 bits per colour; JPG and WebP have 8. A JPG in printing colours (CMYK) is converted to screen colours when it becomes a PNG or WebP.

When any image node writes a new file, small previews stored inside the photo are left out. An HDR photo becomes a normal one, and a motion photo loses its film. The new file keeps the date its original was last changed.

<!-- node-fields:ImageConvert -->
| Field | Label | Required | Default | Options | Example | Description |
|---|---|---|---|---|---|---|
| `format` | Target Format | yes | — | `jpg`, `jpeg`, `png`, `webp`, `tiff` | — | Output image format |
<!-- /node-fields -->

### Image Compress (Process)

Saves JPG and WebP images with the quality you set. PNG files keep every pixel, so the quality does not change how they look. A file keeps its name and format unless you pick an Output Format. For a TIFF or GIF you have to pick one.

<!-- node-fields:ImageCompress -->
| Field | Label | Required | Default | Options | Example | Description |
|---|---|---|---|---|---|---|
| `quality` | Quality (1-100) | yes | — | — | `1-100` | JPEG/WebP quality level (1 = smallest file, 100 = best quality) |
| `format` | Output Format | no | — | `jpg`, `jpeg`, `png`, `webp` | — | Format to save as; the file is renamed to match (leave blank to keep each file's own format) |
<!-- /node-fields -->

### Metadata Extract (Process)

Reads EXIF and file metadata into pipeline variables for use in downstream Rename Pattern nodes via `{meta:KEY}`. A `{meta:KEY}` token takes the full key as written in `keys`, for example `{meta:EXIF:DateTaken}`, which becomes `2026_05_01 10_20_30`. To write that date in another way, use `{taken:FORMAT}`; it needs no Metadata Extract.

`File:CreatedAt` and `File:ModifiedAt` are the dates of the original, and `File:SizeBytes` is the size the file has at this point. Numbers are written with a decimal point in every language. Damaged XMP data costs only its own tags, and the file's log says so.

<!-- node-fields:MetadataExtract -->
| Field | Label | Required | Default | Options | Example | Description |
|---|---|---|---|---|---|---|
| `keys` | Metadata Keys | yes | — | — | `EXIF:DateTaken, File:SizeBytes` | Comma-separated keys. File: SizeBytes, CreatedAt, ModifiedAt. EXIF: DateTaken, CameraModel, CameraMake, GPS, FocalLength, ISO |
<!-- /node-fields -->

### Remove Metadata (Process)

Takes location, camera data, comments and previews out of JPEG, PNG and WebP. The picture itself is not changed.

Author and copyright go too. The picture, its colour profile, the way it is turned and its resolution stay. The picture is not saved again, so it loses no quality. A photo from a phone also loses the second picture that makes it brighter on an HDR screen, and a motion photo its film.

There is nothing to set. Put this node last, just before Folder Output: a Metadata Extract behind it no longer finds the camera or the position. `{taken}` still works there, because it reads the original.

A file that is damaged or animated, or of another kind, fails; nothing is saved of it, and its original stays. Convert a TIFF or GIF with Image Convert first. FlowForge cannot open HEIC photos, so they need another program.

The node does not touch these, and they can still say something about you or the place:

- the names of the file and its folders, also when they were made from the photo's data
- the date the file was last changed
- the name of the colour profile
- a backup (`.bak`) of a file that was replaced, which still holds everything
- what the picture shows, and data hidden inside its pixels

The job Web Export has this node. To keep author and copyright, delete the node and connect the two beside it; the location then stays as well.

<!-- node-fields:MetadataRemove -->
| Field | Label | Required | Default | Options | Example | Description |
|---|---|---|---|---|---|---|
<!-- /node-fields -->

### Folder Output (Save To)

Copies or moves processed files to a destination.

<!-- node-fields:FolderOutput -->
| Field | Label | Required | Default | Options | Example | Description |
|---|---|---|---|---|---|---|
| `path` | Output Folder | yes | — | — | — | Destination folder for processed files |
| `mode` | Mode | no | `copy` | `copy`, `move` | — | copy: leave the input files unchanged unless the output folder is the input folder or inside it with overwrite on, move: delete each input file once every delivery of it succeeded; the output folder must already exist, and an input file that changes during the run or that another program is still writing is kept |
| `overwrite` | Overwrite Existing | no | `false` | — | — | Replace a file at the destination that differs; one that already holds the same content is left alone, with this on or off |
| `preserveStructure` | Preserve Folder Structure | no | `false` | — | — | Recreate source folder hierarchy in output |
| `sourceBasePath` | Source Base Path | no | — | — | — | Leave empty to keep the folders below the input folder. |
| `enableBackup` | Backup Before Overwrite | no | `false` | — | — | Create a backup copy of existing destination files before overwriting; an earlier backup is kept and the new one numbered |
| `backupSuffix` | Backup Suffix | no | `.bak` | — | — | File extension appended to backup copies (e.g. .bak, .orig) |
<!-- /node-fields -->

Preserve Folder Structure keeps the folders a file has below the input folder, or below Source Base Path when that is set. A file outside that base folder is saved without its folders. Folders made by a rename node come inside the kept ones. When a folder already has the name of a result, the result gets a number, such as `trip_1`.

When the output folder is the input folder and `overwrite` is on, a delivered file may replace an input: for example, when Rename (Pattern) numbers `002.txt` and `a.txt` as `001.txt` and `002.txt`, `a.txt` is delivered onto the input `002.txt`. Every input is still read as it was when the run started, because a file takes the name of another only after everything the run makes of that other file is saved. When one of those results fails, the other file stays, and the one that wanted its name fails with `'002.txt' is a file of this run that stays where it is, so it was not replaced.` An input that another program changed after the run found it stays too, with `'002.txt' was changed during the run, so it was not replaced.`: what the run saved of it may be the state before the change.

A file that is replaced passes its access rights on to the new one, and its backup has them too: a file only you may open stays one. When the rights cannot be kept, the file there stays and the delivery fails. Disks without access rights, such as exFAT drives, have none to keep. On Linux and macOS the owner, the group and access lists of the old file are not passed on: the new file is yours, and the rights of a group may then apply to your own group. An encrypted file is only replaced by an encrypted one. What Windows keeps beside a file's content, such as the mark of a download, stays with the backup and does not pass to the new file.

Files that trade names, such as `1.jpg` and `2.jpg` numbered in reverse, are saved all together or not at all. Meanwhile each of them has a second name in the same folder, `1.jpg.<letters and digits>.kept`; when one cannot be saved or you stop the run, all get their own names back. Such files remain only when the program or the computer is stopped at that very moment, or when another program has put a file under the name meanwhile: they are your originals, so rename them back. On disks without hard links, such as exFAT drives, they are copies and need room on that drive. With `move`, a file that a delivery of the run lands on is never deleted. A dry run writes nothing; hovering the row of a file that is sure to trade names shows `Would keep '…' under a second name first: files of this run trade names [dry-run]`, and the CLI's `--format json` output lists the same line in that file's `nodeLog`.

## Running Pipelines

The top-right toolbar carries three run-related buttons — **Dry Run**, **Ignite**, and (while a run is in flight) **Quench** — plus a **Demo** toggle.

Before it touches a file, a run checks the settings of every station. If any are missing, it names all of those stations at once, each with the field to fill in, and stops. The command line does the same.

Files travel only along the wires: a pipeline may branch and merge, and each output receives only what is wired to it. A node with several outgoing wires sends its files down every one of them, and a node with several incoming wires receives the files from all of them.

### Dry Run (Preview)

Click **Dry Run** to simulate the pipeline. A dry run writes, moves and deletes nothing. It lists folders and reads file sizes and dates. It opens no file, unless you ask it to read the dates photos were taken. The execution log shows what *would* happen — useful for verifying your pipeline before committing to changes.

The summary line counts the files a real run would write, replace, skip or fail, for example `Dry run: 3 photos, up to 9 files would be written, up to 9 may replace files, 9 checked at the run`. `up to` stands there when a file of the same name has to be compared first, or when an earlier file decides whether one is replaced; only the real run can tell. A row says the same about its own file:

- `replaces a file` — another file has that name and is replaced; with backups on, `replaces a file, keeps a backup`.
- `may replace a file` — the same, but only if the content differs. Beside `name decided at the run` it is about the name the file asked for: an earlier file may leave it that name, and then the file there is replaced.
- `checked at the run` — the real run opens a picture, or compares a file already there, before it can tell.
- `name decided at the run` — the file may get another name. When the name depends on something only the real run reads, such as a picture's tags, or when a filter may still let the file through, the dry run cannot look up what is there: with `overwrite` on, such a file may replace one although its row does not say so.

If you change the pipeline after a dry run, the summary starts with `Preview out of date.` Undoing the change takes that away.

When names use `{taken}`, the summary also says `dates taken not read`: the names are made from the dates the files were last changed. Click **Read the dates** above the rows to repeat the dry run with each photo opened for the date it was taken, and for nothing else. The names are then those a real run gives. Photos that are only online are downloaded for this. The button goes when the preview is out of date.

When an output is set to `move`, the dry run also says what the real run does with each original. Hover a file's row to read it; if a file has several results, the line is in the log of one of them:

- **It would be deleted** — once every copy of it is in place, unless it changes before then or another program is still writing to it.
- **It would be replaced** — the run saves a file with other content under its name. This happens only when `overwrite` is on and results go into the input folder.
- **It would be kept** — with the reason, for example that one of its results fails.
- **It may be deleted, replaced or kept** — the line names what is possible; that depends on files a dry run does not open: a picture the real run may not be able to read, or an existing file it has to compare first.

### Ignite (Run)

Click **Ignite** to execute the pipeline for real. Files are processed according to the node configuration. Progress is shown live in the execution log, and each running station glows in its category colour while mercury beads travel the chrome pipes.

### Quench (Cancel)

While a pipeline is running, the Ignite button is replaced by **Quench**. Click it to stop processing. Files already processed are not rolled back.

### Demo

The **Demo** button on the toolbar toggles the "forge lit" running visuals (station aura, pipe liquid, traveling mercury beads) on every station and pipe without actually executing a real pipeline. It is disabled while a real run is in flight, and is useful for previewing how a graph will look during execution.

## Saving and Loading

- **Save** (Ctrl+S) — save the current pipeline to a `.ffpipe` file
- **Save As** (Ctrl+Shift+S) — save to a new file
- **Open** (Ctrl+O) — load a pipeline from a `.ffpipe` file
- **Recent Pipelines** — the toolbar's Recent flyout lists recently opened pipelines for quick access

Pipeline files are human-readable JSON and can be version-controlled or shared.

Files saved by an older version of FlowForge, which have the file version 1.0, still open. If something in them now works differently, the app lists the changes above the page or the canvas, with the steps they are about, until you click **Got it**. The file on disk stays as it was. The pipeline counts as unsaved until you save it, and after that the file opens without the list. The command line lists the same changes and runs nothing until you have opened and saved the file again in the app. A file saved by a newer version is refused.

## Running a Pipeline Twice

Files already there are left alone. When a file with the same name is in the output folder, the run compares its content with what it would save there:

- **The same content** — nothing is written and no backup is made. The file is listed as skipped, and its log says it was already there.
- **Different content, `overwrite` off** — the new file fails with a line that names the existing one, and the existing file stays.
- **Different content, `overwrite` on** — the existing file is replaced, with a backup if you asked for one.

Name, size and date alone never count as the same content. Two input files that got the names `x.jpg` and `x_1.jpg` the first time find both again. This also holds when only the second one is left in the input folder: its result is found under `x_1.jpg`, and `x.jpg` is not touched, with `overwrite` on or off.

With `move`, an original is kept when any of its results was already there. FlowForge deletes only originals whose results this run saved itself, so after a run that was stopped you may have to delete some originals yourself.

A pipeline that names files with `{counter}` cannot be topped up: a new file in the input folder shifts the numbers of the files after it, and those then meet different files under their new names. Image work is done again on every run, because only the finished picture can be compared.

A dry run does not open files to compare them. Where only the content can tell, the file's row says `checked at the run`, and with `overwrite` on also `may replace a file`.

FlowForge follows links to see that two paths lead to the same folder. It cannot see this for a Linux bind mount or for a network share with two names, so do not point two outputs at one folder that way.

## CLI Runner

Run pipelines from the command line for automation. The download holds the command beside the app: `flowforge` (`flowforge.exe` on Windows). The examples below call it by that name; if your system does not find it, give the path to it.

From the source tree, run the CLI project directly:

```bash
dotnet run --project src/FlowForge.CLI -- run pipeline.ffpipe
```

Or publish it, which produces `flowforge` in `<folder>`:

```bash
dotnet publish src/FlowForge.CLI -c Release -o <folder>
```

```bash
# Basic run
flowforge run pipeline.ffpipe

# Override input/output directories
flowforge run pipeline.ffpipe --input /photos/raw --output /photos/processed

# Preview without changing files
flowforge run pipeline.ffpipe --dry-run

# Preview with the real names of photos named after the date they were taken
flowforge run pipeline.ffpipe --dry-run --read-dates

# Verbose logging
flowforge run pipeline.ffpipe --verbose

# Machine-readable JSON output
flowforge run pipeline.ffpipe --format json
```

A dry run's summary has a line such as `Originals to delete: 3 (2 more decided at run)`. The first number counts the originals the real run deletes once every copy of them is in place; the second counts those it may delete or keep, depending on files a dry run does not open. Both are 0 when no output is set to `move`. `--verbose` prints the reason for each file.

The line above it has the form `Files to replace: 3 (1 with a backup), up to 2 more may be replaced`. The last part is there only when the real run has to compare files with the same name, or when an earlier file decides who gets a name. Each such file is named in the list too, for example `[OK] lake.jpg (replaces a file, keeps a backup)` or `[OK] lake.jpg (may replace a file)`.

Without `--read-dates`, a dry run opens no file. Where a name uses `{taken}`, it shows the date the file was last changed instead, says so, and counts the file as unresolved. With `--read-dates`, which does the same as the button **Read the dates** in the app, it opens each photo for the date it was taken, and for nothing else, and uses the names the run gives; `--verbose` lists them. Files that are only online are downloaded for it. A line such as `Photos      : 2 without a date taken` counts the files that have no such date, or none that can be read.

The summary ends with a `Checked at run or unresolved: n` line: the number of files whose preview may still differ from the real run, because an image node opens them only in the real run, because a file with that name already exists and is compared only then, or because their name or order depends on something only the real run can read. With `--format json`, each such job's `previewMarker` says which (`checkedAtRun` or `unresolved`); it is `null` for every other job and in a real run. `previewClaim` says what the output would do under the file's name:

- `new` — no file has that name.
- `replace`, `replaceWithBackup` — the file there is replaced.
- `alreadyThere` — the same content is there, so nothing is written.
- `comparedAtRun` — the real run compares the file there and does not replace it.
- `mayReplace`, `mayReplaceWithBackup` — the real run compares the file there and replaces it if the content differs. With `unresolved`, this is about the name the file asked for, which an earlier file may take first; the path shown is then the name it gets instead.

It is `null` in a real run and for a file that no output took. Where `previewMarker` is `unresolved`, the real run may still decide otherwise.

### Exit Codes

| Code | Meaning |
|------|---------|
| 0 | No file failed; files already there count as successes |
| 1 | Some files failed, others were saved or already there |
| 2 | Every file failed, or the run could not start or finish: invalid arguments, a pipeline file that cannot be loaded, an unexpected error |

A pipeline file that is not one is refused with a line that says where and why, for example `Failed to load pipeline: Node 2 (ImageResize) has no "id".` The app shows the same sentence when you open such a file. An unexpected error prints one line; `--verbose` adds its details.

### JSON Output

With `--format json`, the CLI writes structured JSON to stdout (logs go to stderr):

```json
{
  "isDryRun": false,
  "totalFiles": 10,
  "succeeded": 9,
  "failed": 1,
  "skipped": 0,
  "alreadyThere": 0,
  "originalsToDelete": 0,
  "originalsUndecided": 0,
  "withoutDateTaken": 0,
  "datesNotRead": false,
  "duration": "00:00:01.2340000",
  "jobs": []
}
```

`alreadyThere` says how many of the skipped files were already in the output folder with the same content; each such job has `"alreadyThere": true`. `originalsToDelete` and `originalsUndecided` are the two numbers of a dry run's `Originals to delete` line; in a real run both are 0. `withoutDateTaken` counts the files a `{taken}` name found no date for, and `datesNotRead` is `true` when a dry run without `--read-dates` used the file's date in such a name. `duration` is a `TimeSpan` string, and `jobs` holds one entry per processed file (empty here).

## Templates

FlowForge includes these pipeline templates:

<!-- templates -->
| Template | Nodes |
|---|---|
| Several versions (full size, web size, thumbnails) | Folder Input → Folder Output<br>Folder Input → Image Resize → Image Compress → Folder Output<br>Folder Input → Image Resize → Folder Output |
| Image Web Export (Resize + Convert to WebP) | Folder Input → Image Resize → Image Convert → Remove Metadata → Folder Output |
| Photo Import — Rename by EXIF Date | Folder Input → Rename (Pattern) → Folder Output |
| Batch Sequential Rename | Folder Input → Rename (Pattern) → Folder Output |
| Bulk Image Compress | Folder Input → Image Compress → Folder Output |
<!-- /templates -->

The first four are the jobs on the start screen. Bulk Image Compress is not on it; `samples/bulk-image-compress.ffpipe` does the same job.

## Sample Pipelines

The `samples/` directory contains example `.ffpipe` files demonstrating common workflows. Open them with the toolbar's Open button, or run them through the CLI.

## Logging

FlowForge uses structured logging via `Microsoft.Extensions.Logging` with Serilog as the provider:

- **UI app** — logs to console and to rolling files in a `logs` folder beside the executable: a new file each day, named by date (for example `flowforge20261014.log`), and a new numbered file (`flowforge20261014_001.log`, …) whenever one reaches 10 MB; the 7 newest files are kept
- **CLI** — logs to console (stderr in `--format json` mode)

Log files help to find the cause of a problem. They hold the names and folders of your files, and reports are public: look through a log file, and remove what is private, before you attach it to one.

## Licences

FlowForge is released under the [MIT licence](../LICENSE). Its image nodes use the libvips library, which is under the LGPL 3.0 and stays a file of its own beside the app, so you can replace it. [Third-party notices](../THIRD-PARTY-NOTICES.md) names the parts of that library, the texts of their licences and the way to their sources.
