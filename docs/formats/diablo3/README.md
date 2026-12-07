# Diablo III console assets (Xbox 360, PS3, Switch)

The plugin reads a user's own disc or dump. It does not ship game bytes or keys. Switch NSP/NCA decryption is not built in; open an already-extracted RomFS folder (the `CPKs` folder) instead.

Labels: **verified** was checked against real files from all three consoles, **inferred** is a hypothesis, **unknown** is not known. Offsets are data offsets (file offset − 0x10) unless they say otherwise.

## Which console

The console comes from the CPK header (**verified**):

| Console | CPK version | Byte order |
| --- | --- | --- |
| PS3 | 6 | big-endian |
| Xbox 360 | 7 | big-endian |
| Switch | 7 | little-endian |

Some Switch CPKs start with an empty compressed sector, so two sectors can share the decompressed offset 0. Repeated starts are allowed; only a decreasing start falls back to the slow whole-stream path.

## SNO header

A 0x10-byte file header: `0xDEADBEEF` in the file's byte order at 0x00, then the header version at 0x04. Data offset 0 is the SNO id. A pointer is (u32 offset, u32 size), both relative to the data.

| Type | Xbox 360 | PS3 | Switch |
| --- | --- | --- | --- |
| Appearance (`.app`) | 0x12E | 0x127 | 0x132 |
| Texture (`.tex`) | 0x3D | 0x3A | 0x42 |

## Texture (`.tex`)

| Offset | Field |
| --- | --- |
| 0x10 | pixel format |
| 0x14 | width |
| 0x18 | height |
| 0x20 | mip count |
| 0x30 | mip 0 pointer |

Formats: 9 and 10 DXT1, 11 DXT3, 12 DXT5, 0 ARGB8, 4 ARGB1555, 7 L8. Uncompressed pixels use the file's byte order.

- **Xbox 360:** tiled with the `XGAddress2DTiledOffset` layout (width in blocks aligned to 32), and block-compressed data has its 16-bit words byte-swapped (**verified**).
- **PS3:** linear (**verified**).
- **Switch:** mip 0 starts with a 512-byte `NvFD` header, then Tegra block-linear data: 64-byte-wide, 512-byte GOBs; the block height is the largest of 16, 8, 4, 2, 1 GOBs with height-in-blocks ≤ (block height ÷ 2) × 8 (**verified**).

A texture SNO id resolves to a name through the TOC files (group 44, Textures), then to the CPK member `Textures\<name>.tex`. The largest copy in the same console's archives wins.

## Appearance (`.app`)

Shared header:

| Offset | Field |
| --- | --- |
| 0x14 / 0x18 | bone count / bones pointer |
| 0x60 / 0x64 | mesh-piece (subobject) count / pointer |
| 0x128 | bounding box |
| 0x210 | Xbox 360 / Switch: shared index buffer of the static pieces |

The layout is picked from the subobject stride: 240 bytes is the Xbox 360 / Switch layout, 308 is the PS3 layout. Positions are int16 × 3 in the file's byte order, scaled by the piece's per-axis scale and added to its origin. Normals are bytes, `(b − 127) / 127`. UVs are little-endian u16 on every console, `(u − 32768) / 512`. Diablo III is Z-up; the plugin returns Y-up as (x, z, −y).

### Xbox 360 and Switch

| Record | Size | Fields |
| --- | --- | --- |
| Bone | 256 | name hash 0x00, parent 0x08, bind position 0x44 |
| Subobject | 240 | material hash 0x64, geometry pointer 0xB8, origin 0xD8, scale 0xE4 |
| Geometry | 0x68 | vertex count 0x18, vertices 0x28 (36-byte stride), index count 0x30, indices 0x40 |
| Material | 24 | hash 0x00, states pointer 0x08 |
| Material state | 248 | texture parameters 0x64 |
| Texture parameter | 32 | slot 0x00 (1 = diffuse), texture SNO 0x18 |

Materials: count 0x16C, pointer 0x170. Vertex: position 0x00, normal 0x08, colour 0x0C, UV 0x14; skinned vertices add joints 0x1C and weights 0x20 (dword-reversed on the Xbox 360).

A static piece has no geometry block (pointer size 0). Its vertex count is at subobject 0xA0, its vertices at 0xB0 (28-byte stride, same fields up to the UV) and its index count at 0x28. Its indices are the next run of the shared buffer at header 0x210, in subobject order (**verified**).

### PS3

| Record | Size | Fields |
| --- | --- | --- |
| Bone | 176 | parent 0x04, bind position 0x40 |
| Subobject | 308 | inline name 0x48, material hash 0xC8, geometry batch count 0xFC, batches pointer 0x100, origin 0x118, scale 0x124 |
| Geometry batch | 0xA0 | index count 0x10, indices 0x18, vertex count 0x24, positions 0x2C, skin 0x54, attributes 0x6C |
| Material | 20 | hash 0x00, states pointer 0x08 |
| Material state | 184 | textures 0x44 |
| Texture entry | 24 | slot 0x00, texture SNO 0x14 |

Materials: count 0x17C, pointer 0x180. A piece is split into batches (**inferred:** one per bone palette), each with its own streams and local indices. Skinned batches use 10-byte positions (normal at 6) and 16-byte attributes (colour 0, UV 8). Static batches use 6-byte positions and 20-byte attributes (normal 0, colour 4, UV 12).

## Not yet read

- Bone and material names: console builds keep 32-bit hashes only.
- Looks: pieces that belong to different looks (for example a ghost or no-crown variant) are all drawn together.
- Skin weights, and animations (`.ani`).
- Cloth pieces (no geometry block on any console); appearances made only of cloth do not open.
- Switch NSP/NCA decryption and update (BKTR) patches.
