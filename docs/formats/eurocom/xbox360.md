# At World's End on Xbox 360

The Xbox 360 release packs its data in `Data/FileList.bin` (plus `FileList.000`/`.001` and per-language packs), like the PC release. The EDBs inside are a different, later layout from the PC's v252 files. This page records what the plugin reads.

## Resource EDB

| Offset | Meaning |
|---|---|
| 0x00 | `GEOM` (big-endian file) |
| 0x04 | File hash |
| 0x08 | Version, `0x27A0` |
| 0x14 | Full file size (the Filelist length can be shorter) |
| 0x28..0xA0 | Lists of (u32 count, u32 pointer relative to the field + 4) |

The list at 0x30 is a name/hash table. Every other list holds 28-byte records: tag, hash, 0, sequence, file offset, stored size, decoded size. A decoded size of 0 means the bytes are stored as is. The top byte of the hash names the kind: 0xC2 texture, 0xC3 material, 0xC4 entity (mesh), 0xC5 animskin, 0xC6 animation, 0xC7 script, 0xC8 particle, 0xCA scene, 0xCF section.

## EDL compression

A block is `EDL`, a flag byte, the stored size and the decoded size, then a bit stream. Bit 0x80 of the flag means the stream's 32-bit words are big-endian. Bits are read least-significant first. Type 2 is an LZ77 variant: a 0 bit is a literal byte; a 1 bit starts a match whose length uses a short prefix code (an 8-bit extended length of 0 ends the stream, and length code 9 is a run of 12–72 literal bytes). Distances are 8 bits plus an optional 2–5 bit prefix that adds 0x100–0xF00.

## Decoded resources

Every resource starts with a 0x24-byte header (`AF 00 00 TT`, the type byte at 0x03). The word at 0x20 points (relative to 0x20) at a relocation table: u16 pointer count, u16 hash-reference count, then 8-byte pairs. GPU data starts after the table, aligned to 16.

### Textures (type 0x08)

Width and height are u16 at 0x24 and 0x26, the frame count at 0x2A, mips at 0x2D and the engine format at 0x2F: 1 DXT5, 4 DXT1, 6 L8, 0x0C DXN (two-channel normal maps). The first frame's pixels start at 0x1000. They use the Xbox 360 tiled layout with 16-bit words swapped, the same as Diablo III on Xbox 360 (`TextureSwizzle.Xbox360` in Geometry). Animated textures hold several frames; the first is shown.

### Materials (0xC3)

Texture hashes follow the material parameters in slot order. The first texture hash is used as the diffuse map.

### Entities (type 0x09)

| Offset | Meaning |
|---|---|
| 0x7C | Bone count (0 for static meshes) |
| 0x80 | Vertex count |
| 0x84 | Index count |
| 0xA0 / 0xB0 | Bounds of the first part |

Submeshes are 32-byte records: flags `0x00030000 | submesh number` (bit 31 can be set), triangle count, part vertex base, first vertex inside the part, vertex count, first index, material hash (0 for an untextured part), 0. They come in groups: one per part, then whole-mesh or shadow copies. The first group that covers the index buffer from 0 to the end is used. Indices are big-endian u16 triangle lists relative to the part vertex base. The buffer normally ends just before the relocation table (or before the positions that some skinned meshes keep in front of it). A few level parts claim a handful more vertices than the entity holds; their counts are clamped.

Streams are separate, not interleaved: float3 positions, three packed 10:10:10 direction streams (normal, tangent, binormal), half2 UVs, then for skinned meshes four half weights and four u8 bone indices. Positions follow the relocation table, except in skinned meshes where only 28 bytes per vertex follow it; there they sit right after the indices. UVs are 4 bytes per vertex before the skin streams (or at the end of static meshes). The viewer rebuilds smooth normals instead of reading the packed ones.

An entity with no vertices and no indices is a locator; it opens as an empty model.

#### Entity skinning

The last two streams of a skinned entity are four half-float weights (8 bytes) and four u8 bone indices (4 bytes) per vertex, so the weights start 12 bytes per vertex from the end and the indices 4 bytes per vertex from the end. Unused slots hold tiny or negative leftovers; weights at or below 0.0001 are dropped and the rest are normalized.

- **One part.** A vertex's bone indices are entity bone indices.
- **Several parts** (records with different part vertex bases). Each part has a bone palette, stored right after the last record of the part group: a u8 count, then that many u8 entity bone indices, one palette per part in part order. A vertex index selects from its part's palette.

The entity bone table is one 8-byte entry per entity bone, sorted by hash: u32 bone hash, three bytes of a second hash, then the entity bone index (0, 1, 2, ... in order). It has no fixed offset, so it is found by that shape. A few tables list one hash twice. One-bone entities have no table; their bone is the entry shaped like a one-entry table (eight zero bytes, hash, three bytes, index 0) whose hash the skin holds.

Entity bones map to skin bones by hash. Some (cloth and hair helpers, 16 of Jack's 115) are not in any skin; they fold into the skin bone nearest the weighted centre of the vertices they move.

### Skins (animskin, type 0x0A)

Fields from 0x2C on are relative pointers: the field's address plus its value.

| Offset | Meaning |
|---|---|
| 0x24 | u16 bone count |
| 0x2C | World bind poses, 32 bytes a bone: quaternion xyzw, position xyz, pad |
| 0x30 | Local bind poses, same layout |
| 0x34 | Hierarchy, 16 bytes a bone: i16 parent (−1 for the root; parents come first), u16 last descendant, two u16, u32 flags, pointer to a matrix |
| 0x38 | 8-byte header, then one 8-byte entry per bone sorted by hash: u32 hash, three bytes, bone index |
| 0x48 / 0x4C | Count of, and pointer to, 0x50-byte records naming the entities that wear the skin (u32 entity hash at +12) |

Bind rotations are identity, so a bone's world position is its parent's world position plus its local offset. An entity wears the skin that lists it, preferring one in the same EDB. If no skin lists it, the skin that holds at least 80% of its bone hashes stands in. Bones are named `bone <hash>`.

### Animations (type 0x0B)

| Offset | Meaning |
|---|---|
| 0x34 | Hash of the skin the clip was made on |
| 0x38 | Pointer to the clip header |
| 0x40 | Pointer to an 8-byte header and one 8-byte entry per clip bone: u32 hash, three bytes, clip bone index |
| 0x48 | Pointer to (u16 bone, u16) pairs listing the bones that carry translation |

The clip header holds u16 bone count, translated bone count, frames per second (0 for a single pose) and frame count, then at +0x20 the u16 track count and u16 block count. Blocks follow from +0x24, each starting on a 4-byte boundary: u32 descriptor word offset and u32 float offset (both from header +0x24), then one 6-byte entry per track: u16 first descriptor word, u16 first float, u16 resume frame. The first block's resume frames are 0xFFFF. A later block resumes a track after that frame, or holds 0xFFFF when an earlier block covers it. A block covers a track until the next block that resumes it.

Tracks are scalar curves, in this order:

1. x, y and z of every bone's local rotation. The rotation is a unit quaternion with w = +sqrt(1 − x² − y² − z²).
2. x, y and z of each translated bone's local translation.
3. Scalar extras, which are not used.

A track's descriptor words cover its frames in segments. The high byte + 1 is the segment's frame count, and the low byte is a mask. Mask 0 stores one float a frame. Otherwise there is one float for each set bit k: the coefficient of t^k, evaluated at t = frame ÷ frame count (the frame number counts from the start of the clip).

Clips name their bones by hash, so one clip set plays on every rig that shares most of its bones. A clip is offered on a skeleton when at least 70% of the smaller rig's bones are shared; the other bones keep their bind pose. A character's own clips are those in EDBs with the same name prefix (for example `jack_bp` and `jack_an_set1`). Those clips are what `egas export --format gltf` attaches by default. `--clips matching` adds every compatible clip on the disc.

### Level geometry

A `_geo` EDB (or one with a scene resource) also lists "level geometry", every entity in the file merged into one model. Level geometry stays unskinned.

## Not decoded yet

Scenes (0xCA), scripts, particles, sections and the other resource kinds are listed and export as decompressed bytes. Animation events (the pointer at 0x4C of a clip) are not read.
