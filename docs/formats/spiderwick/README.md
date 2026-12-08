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

`AWAD`, version 1, entry count N. Then N pairs of (name hash, pointer). Each pointer leads to (type hash, data offset). There are no sizes: an entry runs to the next data offset in file order, or to the end. Names are hashes, so most assets are listed as `<hash>.<type>`. Characters, skeletons and clips get their real names from the archive's AMAP table (see below), for example `Simon.nm40`, `Simon.aniz` and `Simon_Walk.adat`.

| Type hash | Listed as | Decoded |
| --- | --- | --- |
| `01F1096F` | `.pb` texture | yes |
| `00020752` | `.pspb` prop mesh | yes |
| `0000BB12` | `.nm40` character mesh | yes, skinned |
| `FA5E717C` | `.aniz` skeleton and animation set | yes |
| `44FE8920` | `.adat` animation clip | yes |
| `2A7E6F30` | `.amap` name and link table | yes (used for names and links) |
| `690BE5E8`, `A117D668` | string table, subtitles | no |
| `194738A4`, `0006D8A6`, `009A2807` | navigation mesh, script, font | no |

## `pb` textures

A 0x80-byte header: `pb 05 00`, u32 data size at 0x04 (palette plus all mips), u16 width at 0x08, u16 height at 0x0A, u32 format at 0x0C, mip count at 0x1C and mip offsets from 0x24. The palette follows the header, then the pixels.

| Format | Pixels | Notes |
| --- | --- | --- |
| 4 | PSMT8, 256 RGBA colours | palette in CSM1 order: swap index bits 3 and 4 (**verified**) |
| 6 | PSMT4, 16 RGBA colours | low nibble first when linear (**verified**) |
| 0 | RGBA32, PS2 IPU stream | see below (**verified**, 490 on the disc); 3 are plain RGBA32 (data size is width × height × 4 and there is no end code) |

Alpha is PS2 style (0x80 is opaque) when no entry is above 0x80, and is then doubled. A palette whose alpha is all zero is treated as opaque. 16-colour palettes use the full 0–255 range.

### Swizzle (**verified**)

The u32 at 0x58 says how 8-bit and 4-bit pixels are stored. 4 means linear. 0 means they are in GS memory order: written as 32-bit (PSMCT32) and read back as PSMT8 or PSMT4, so they must be unswizzled. The exception is a texture as wide as a GS page but shorter than one (PSMT8 page 128×64, PSMT4 page 128×128), such as 128×32 8-bit or 128×64 4-bit, which is linear. 2,231 textures on the disc are swizzled. The "wrong alpha" seen on some 4-bit textures was this swizzle, not the palette.

### IPU textures (format 0, **verified**)

The pixel data is an MPEG-style intra stream for the PS2 IPU, from the first byte to the `00 00 01 B0` end code. There is no flags byte or picture header.

- Each macroblock is 16×16: four 8×8 luma blocks, then one Cb and one Cr block (4:2:0).
- Before each macroblock except the first: address increment `1`. Then the macroblock type: `1` (intra) or `01` (intra, then a new 5-bit quantiser code). There is no DCT type bit.
- DC uses the MPEG luma and chroma size tables (B.12, B.13) at 8-bit precision. The predictors run across the whole image and are never reset.
- AC uses Table B.14 with the zig-zag scan, a linear quantiser scale (2 × code) and the default intra matrix.
- Macroblocks run down the columns: top to bottom, then left to right. Each one is stored upright.
- Colour conversion is BT.601 YCbCr to RGB. Alpha follows the IPU threshold: pixels whose R, G and B are all below 8 are transparent (the reader's choice of threshold is **inferred**).

`ffmpeg`'s IPU decoder expects a flags byte and a DCT type bit, so it cannot read these.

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

`PSWB` version 0x3C, one level per file. The reader finds every VIF batch with the GIF unpack signature and merges them into one model with vertex colours. A world also embeds `pb` textures, which are listed. Each embedded texture follows a 16-byte record (texture id, offset of the texture, 0, 0); the ids run 0 to N−1 (193 textures in `GRGARAGE`), and the u32 at 0x94 points at the first records. The geometry is reached through DMA `ref` tags and has no TEX0 register writes. **Unknown:** how world batches pick their textures, and the PSW record layout in general.

## Axes (**verified**)

The game is Z-up. The plugin turns everything (props, levels, characters, skeletons and clips) to Y-up for the viewer and glTF: (x, y, z) becomes (x, z, −y), a −90° turn about X, so nothing is mirrored.

## AMAP (**verified**)

Version 1. 0x08 points at the name table (u32 count, then (hash, string offset) pairs), 0x0C at the object table (u32 count, then (hash, record offset) pairs). A record is u32 type, u32 count, then count × (key hash, value hash). The hashes are the AWAD hashes, so records link assets:

| Record type | Key | Value |
| --- | --- | --- |
| `007397FD` character | `00010552` | NM40 mesh |
| | `0009BEC3` | aniz skeleton and animation set |
| | `2C0E5B36` | body texture |
| | hash of `headtexture` | head texture |
| `4316D58F` animation | `0009BEC3` | the adat holding the clip it names |

On the disc 247 character meshes and 3,268 clips are linked. A few held items (the slingshot and butterfly net, 24 meshes) have no character record. Each takes the unclaimed aniz in the same archive with the fewest bones that still covers its highest skinned bone, and is named from that rig's clip prefix.

A character plays the clips its own aniz names (the plugin implements the host's clip matcher), so rigs that share a bone count no longer share clips. Some sets reuse another character's clips by name; Simon's lists nine Jared_ clips, for example.

## aniz skeletons (**verified**)

Version 10. The u32 at 0x0C points at the "hier" section: bone count at +8, then (relative to the section) the matrices' offset at +0x0C and the parent bytes' offset at +0x10. Each bone has three row-major 4×4 matrices with row vectors and translation in row 3: the inverse bind, the bind in model space, and a third rotation the reader does not need. A parent byte is the parent's number plus one (0 is the root). Each "anim" record (version 9) names one clip at +0x8C.

## adat clips (**verified**)

Version 4, 30 fps. 0x12 bone count (byte), 0x14 offset of the bone table, 0x18 length in milliseconds. The bone table is one u32 offset per bone; 0 means the bone keeps its bind pose. A bone's block is an 8-byte header (byte 1 translation key count, byte 2 rotation key count), the rotation keys, then the translation keys. Every key is a u16 time in milliseconds and three s16 values.

- Rotation: x, y and z of a unit quaternion over 32767, with w = +√(1 − x² − y² − z²). It is applied in the bone's own frame, before its bind rotation.
- Translation: the change from the bind offset, in 1/128 of a unit (found by checking the walk and run cycles for foot sliding).
- Bone 0 is the root and carries root motion.

The host poses bones with identity bind rotations, so each sampled pose is rebased: a bone's world matrix becomes inverse(bind rotation) × animated world, which is then split into local rotation and translation.

## NM40 character meshes (**verified**)

Versions 1 and 2. 0x08 skin matrix count (u16), 0x40 position offset and 0x50 position scale (three floats each), 0x5C mesh-table entry count and 0x60 its offset in qwords. Each entry is (u16, u16, u32 texture slot, u32 part count, u32 part record offset), and the parts map to the skinned chains in order. 0x6C is the qword offset of the skin bitmask: bit i set means hier bone i is skinned, and skin matrix k is the k-th set bit.

The geometry is a set of VIF chains, each starting with `STCYCL 4/4`, `BASE`, `OFFSET` and `ITOP`. A skinned batch is one `UNPACK V4-16` to address 0 (a header qword, then the vertices) and one `UNPACK V4-16` to address 127 (the strip index list). The header's word 3 counts the four-qword vertices as low byte plus high byte; they come first, and the rest have three qwords (checked on 499 batches with no mismatch).

| Vertex | Qwords |
| --- | --- |
| four qwords | (x, y, z, slot) (u, v, w0, w1) (n, n, n, w2) (b0, b1, b2, b3) |
| three qwords | (x, y, z, bA) (u, v, wA, slot) (n, n, n, bB) |

U and V are in 1/4096 of the texture (4096 is the far edge). Bone words are skin matrix addresses (index × 4; −4 is none). Weights are in 1/4096 and the last weight is what is left of 4096. Each index is a slot number (low 14 bits) in a vertex cache that lasts for the whole chain; bit 15 means no triangle (a strip restart). Batches that upload anything else are not drawn: the outline chain, the UV-only redraw passes (V3-16 to address 3) and the one-qword batch that ends some chains.

Materials are the AMAP body texture and the head texture (falling back to the body texture).

## Not decoded yet

- Level texture mapping.
- Audio.
