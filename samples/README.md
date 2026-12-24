# FlowForge Sample Pipelines

Example pipelines for FlowForge. Edit the input/output paths before running.

Rename and image nodes never change the input folder — rename nodes copy nothing and change only the delivered name, and image nodes write their results into a private run folder. Only Folder Output writes to your folders. With `copy` the input files stay as they were, unless the output folder is the input folder or inside it and `overwrite` is on: then a delivered file may replace an input, and every input is still read as it was when the run started. `move` deletes each input file only after every delivery of it succeeded.

## Pipelines

### photo-versions.ffpipe
Turns one folder of photos into three: unchanged copies, a web size (fits in 2048 × 2048 px, quality 80) and thumbnails (fits in 400 × 400 px).
- **Nodes:** Folder Input → Folder Output
- **Nodes:** Folder Input → Image Resize → Image Compress → Folder Output
- **Nodes:** Folder Input → Image Resize → Folder Output
- **Filter:** `*.jpg;*.jpeg;*.png;*.webp`
- A photo that already fits the target size keeps its size.
- All three versions keep the photo's metadata, including its GPS position.
- In the command line, start it from the folder that holds your `input` folder. The results go to `output/full`, `output/web` and `output/thumbs`. `--output` changes only the first of the three; to change the others, edit the file or open it in the app.

### photo-import-by-date.ffpipe
Files photos into a folder for each month, with the date taken in front of each name. A photo without a date taken uses the day its file was last changed.
- **Nodes:** Folder Input → Rename (Pattern) → Folder Output
- **Filter:** `*.jpg;*.jpeg;*.png;*.heic`

### batch-sequential-rename.ffpipe
Renames all files with sequential numbering (001, 002, ...).
- **Nodes:** Folder Input → Rename (Pattern) → Folder Output

### image-web-export.ffpipe
Resizes images to max 1920px wide and converts to WebP format. Its step Remove Metadata takes out the location and camera data stored in the photo, and author and copyright with them.
- **Nodes:** Folder Input → Image Resize → Image Convert → Remove Metadata → Folder Output
- **Filter:** `*.jpg;*.jpeg;*.png`

### bulk-image-compress.ffpipe
Compresses JPEG images to 80% quality.
- **Nodes:** Folder Input → Filter → Image Compress → Folder Output

## Usage

### CLI
```
dotnet run --project src/FlowForge.CLI -- run samples/photo-import-by-date.ffpipe --input ./my-photos --output ./sorted --dry-run
```

Add `--read-dates` to see the names a real run gives. Without it, the dry run opens no photo and uses the date each file was last changed.

### UI
1. Open FlowForge
2. Click Open in the toolbar and select a `.ffpipe` file from this directory
3. Edit the Source Folder and Output Folder in the Properties panel
4. Click DRY RUN to simulate, then IGNITE to run
