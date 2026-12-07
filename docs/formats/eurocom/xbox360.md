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

### Level geometry

A `_geo` EDB (or one with a scene resource) also lists "level geometry", every entity in the file merged into one model.

## Not decoded yet

Animations (0xC6), animskins/skeletons (0xC5), scenes (0xCA), scripts, particles, sections and the other resource kinds are listed and export as decompressed bytes. Models show in bind pose without skinning.
