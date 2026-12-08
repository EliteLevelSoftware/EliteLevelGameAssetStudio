# The Spiderwick Chronicles (PS2)

The plugin reads a user's own PS2 disc (US, SLUS-21716). It ships no game bytes. The engine is Stormfront Studios' own; the PC release of the same game is documented by [spiderwick-chronicles-re](https://github.com/pelmentor/spiderwick-chronicles-re) (MIT), which helped with the ZWD and AWAD layout. Everything below was checked against the PS2 disc.

Labels: **verified** was checked against the disc, **inferred** is a hypothesis, **unknown** is not known. Everything is little-endian.

## Disc

`SYSTEM.CNF` boots `cdrom0:\SLUS_217.16;1`. Game data is under `WW` (world-wide), `US` and `NA`:

| Path | Contents |
| --- | --- |
| `*/WADS/*.ZWD` | AWAD archives, one per chapter or area plus `COMMON` |
| `WW/WORLDS/*.PSW` | one level each |
| `*/AUDIO/*.SEG`, `*.BNK` | sound segments (`seg\0ps2\0`) and banks (**unknown**, listed only) |
| `*.BIK`, `*.SUB` | Bink movies and their subtitles |

## Wrappers (**verified**)

A ZWD starts `SFZC`, a PSW starts `ZLIB`. Both are a 12-byte header (magic, compressed size, uncompressed size) and one zlib stream.

## AWAD (**verified**)

`AWAD`, version 1, entry count N. Then N pairs of (name hash, pointer). Each pointer leads to (type hash, data offset). There are no sizes: an entry runs to the next data offset in file order, or to the end. Names are hashes only, so assets are listed as `<hash>.<type>`.

| Type hash | Listed as | Decoded |
| --- | --- | --- |
| `01F1096F` | `.pb` texture | yes |
| `00020752` | `.pspb` prop mesh | yes |
| `0000BB12` | `.nm40` character mesh | no |
| `FA5E717C`, `44FE8920`, `2A7E6F30` | animation set, animation data, animation map | no |
| `690BE5E8`, `A117D668` | string table, subtitles | no |
| `194738A4`, `0006D8A6`, `009A2807` | navigation mesh, script, font | no |

## `pb` textures

A 0x80-byte header: `pb 05 00`, u32 data size at 0x04 (palette plus all mips), u16 width at 0x08, u16 height at 0x0A, u32 format at 0x0C, mip count at 0x1C and mip offsets from 0x24. The palette follows the header, then the pixels, which are linear (not swizzled).

| Format | Pixels | Notes |
| --- | --- | --- |
| 4 | PSMT8, 256 RGBA colours | palette in CSM1 order: swap index bits 3 and 4 (**verified**) |
| 6 | PSMT4, 16 RGBA colours | low nibble first (**verified**); a few palettes have alpha that does not match the shape (**unknown**) |
| 0 | compressed RGBA32 | high-entropy payload from 0x45 (**unknown**, not decoded) |

Alpha is PS2 style (0x80 is opaque) when no entry is above 0x80, and is then doubled. A palette whose alpha is all zero is treated as opaque.

## VIF meshes (**verified**)

Props and worlds draw with VU1 packets. Each batch begins with `UNPACK V4-32` to address 0 holding a GIF tag whose NLOOP is the vertex count, and ends with `MSCAL`/`MSCNT`. Then, with `STCYCL` 3 (textured) or 2 (untextured):

| Address | Format | Meaning |
| --- | --- | --- |
| 1 | V3-32, or V3-16 on props | position; V3-16 is quantised to the prop bounds: `min + v / 65535 * (max - min)` |
| 1 | S8 | strip kick; bit 0x80 means no triangle (restart) |
| 2 | V2-32 | UV |
| 2 | V3-32 (cycle 2) | normal |
| 3 | V3-32, V3-8 | normal (props) |
| 3 | V4-8 | vertex colour, 0x80 is 1.0 (worlds) |

Triangles are strips with alternating winding.

## PSPB props

Bounds min at 0x30 and max at 0x3C, the embedded `pb` texture offset at 0x58, and the VIF chain from 0x190 up to the draw-group record named at 0x140. Untextured batches that repeat the textured geometry are a reflection pass and are dropped.

## PSW worlds

`PSWB` version 0x3C, one level per file. The reader finds every VIF batch with the GIF unpack signature and merges them into one model with vertex colours. A world also embeds `pb` textures, which are listed. **Unknown:** how world materials pick their textures, and the PSW record layout in general.

## Not decoded yet

- NM40 character meshes: VIF with `STCYCL 4/4`, `BASE`/`OFFSET` double buffering, `UNPACK V4-16`, three quadwords per vertex with what look like bone matrix addresses in the w lanes. No skeletons or skinning yet.
- Animations (`aniz`, `adat`, `AMAP`).
- Format 0 compressed textures.
- Level texture mapping.
- Audio.
