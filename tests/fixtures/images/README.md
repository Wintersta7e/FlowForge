# Image fixtures

Synthetic images for tests that need input the tests cannot draw themselves. Each row is enough to regenerate the picture with any independent encoder; the hash belongs to the file that is here.

| File | Bytes | SHA-256 | Recipe |
|---|---|---|---|
| `ccitt-g3.tiff` | 494 | `d51b280e7721436f799fae406ea33b8c1a0390a99e750382c04e7559f6267d71` | Classic little-endian TIFF, 64×48, 1 bit per sample, 1 sample per pixel, PhotometricInterpretation 1 (BlackIsZero), Compression 3 (CCITT T.4, one-dimensional, no T4Options tag), one strip of 48 rows. Pixel (x, y) is black when ⌊(x + y) / 8⌋ is even, else white. Deterministic, no seed. No resolution, EXIF, ICC or XMP tags. |
| `ccitt-g4.tiff` | 282 | `382d3e07761349e40f6286288fd72f3130c5403ab72f06e0f45602499f60c980` | As `ccitt-g3.tiff`, with Compression 4 (CCITT T.6). |
| `photo-tagged.jpg` | 7926 | `4f603f7c47a5da429f4ed17711d3b6a0ef8dbb6776308bf8c5ae8446202c09e6` | The drawing as JPEG, quality 95, 4:2:0, 300 DPI, with the sRGB profile Little CMS builds. Then the tags below. |
| `photo-tagged.tiff` | 5462 | `86327008fa9eb935a5bd3c959777fda70b8c573bbb6765314210f708406ecfc9` | The drawing as classic little-endian TIFF, RGB, 8 bits, LZW with predictor 2, one strip, 300 DPI, the same profile. Then the tags below. |
| `photo-mixed-quality.jpg` | 2752 | `d5c0271524301083aff03841de429156500b694bda5537225097d3c91227350d` | The drawing as JPEG, 4:2:0, with the standard brightness table at quality 90 and the standard colour table at quality 60. No tags. |
| `photo.gif` | 2651 | `afd01e7576909d50a5e3b3054c5f240b1c92b34e35519254312824734dae3e8d` | The drawing as a GIF with one picture, reduced to at most 255 colours by median cut, no dithering. |
| `palette.png` | 713 | `356500695a886301182a45b82c21dffa2d8bea5e7f0b79d1506a5d351d493a1d` | The drawing as PNG with a palette (colour type 3), reduced to at most 64 colours by median cut, no dithering. |
| `lossless.webp` | 432 | `db911c3db5b6b9e09fa039b27c4bd2f19db21a7dab5673f6d7decfb013b389e0` | The drawing as lossless WebP (VP8L). |
| `cmyk.jpg` | 5670 | `f30b06619a712af76d8b6f1aaa1d9f3741f868c8733f7fcdbc16d31bae4a4c31` | The drawing as four-colour JPEG, quality 90: C, M and Y are 255 minus red, green and blue, K is 20 everywhere. No profile. |
| `cut-lzw.tiff` | 3939 | `5c6a3e1438835b765fe3e4101eb2f4f6b00fe6c90d3c8c61c8b78bf09543a873` | The drawing as classic little-endian TIFF with the tags before the pixels: RGB, 8 bits, LZW without predictor, eight strips of 16 rows. The file ends after 60% of its 6565 bytes: three strips are whole, the rest is cut off. |
| `gray-16bit.png` | 313 | `9255a3750b1e7ff748a7c7d2c47dc082a49755c88cfce799d788e939bbca46bc` | 64×48, grey, 16 bits. Pixel (x, y) is 300 + 821·x + 173·y, so hardly any value has equal halves. |
| `half-transparent.png` | 401 | `5637b5e30a4944d94ff02ecb04263ac728e5643ec973d7ed3f72ae7f57681f0d` | 64×64, RGBA. By the distance from the centre (31.5, 31.5): up to 18 opaque (200, 40, 40), up to 25 the same colour with alpha 128, beyond that alpha 0 with the hidden colour (0, 255, 0). |
| `animated.gif` | 324 | `2d0fb206014f0a37b175f7b2a0ba66be31798cc377f4b99a015339b48ebb8fc9` | Three frames of 32×32, 200 ms each, endless. Background (40, 60, 90); in frame i = 0, 1, 2 a block of (240, 200, 60) covers x from 4 + 8·i to 11 + 8·i and y from 8 to 23. |
| `animated.webp` | 240 | `e714d335ea560c781a10e02f396200e2f0a569ea33fe75c7f36528545e204abb` | The frames of `animated.gif` as lossless animated WebP. |
| `animated.png` | 350 | `830ef2c62b57968b8d58f17ea59add671e2a23baa1c3759b43b1ce009167008b` | The frames of `animated.gif` as animated PNG (`acTL` before the first `IDAT`). |
| `two-page.tiff` | 736 | `4a0210bdd8257d6e8c29ee3a5e4721c943215fb16b3ae4647907bcba1387172b` | The first two frames of `animated.gif` as two pages of one TIFF, RGB, LZW. |
| `bigtiff.tiff` | 3304 | `e302dd9156635748fb369f45d5add3bc8220749f45d13b75680315affc3d442b` | The first frame of `animated.gif` as a valid BigTIFF, RGB, uncompressed. |

All but the two fax files were written with Python's Pillow 12.2.0; `cut-lzw.tiff` was put together by hand from the strips Pillow compressed.

**The drawing** is 160×120 pixels, and nothing in it is symmetric, so a turned, mirrored or shifted copy shows. Later lines cover earlier ones, and fractions are cut off:

1. The sky: from (70, 120, 190) in row 0 to (240, 210, 170) in row 119, in equal steps.
2. The sun: (255, 244, 214) where (x − 112)² + (y − 38)² ≤ 196.
3. The hill: (50, 100, 55) where y > 78 + 10·sin(x / 18).
4. The house: (200, 40, 40) for x from 24 to 43 and y from 84 to 99.

**The tags** were written with ExifTool 12.76. They describe no real camera, place or person; the position is in the open sea: Orientation 6, Make `Fixture Cameras`, Model `Fixture One`, DateTimeOriginal `2024:05:06 07:08:09`, GPS position 10.5 N 130.25 W, XMP title `A drawn hill`.
