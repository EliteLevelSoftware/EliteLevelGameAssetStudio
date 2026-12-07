# Eurocom EngineX (Pirates of the Caribbean: At World's End, PC)

The plugin reads a user's own disc. It does not ship game bytes, hash tables, or sound headers. Names come from `hashcodes.h` and `sound.h` on that disc when those files are present.

Labels: **verified** was checked against the format, **Eurochef** is the field order from the Eurochef reader, **inferred** is a hypothesis, **unknown** is not known. Little-endian on PC. A relptr is a signed 32-bit offset from the address of the relptr field.

The layout is chosen by game. Ice Age 2 is also EDB version 252 and keeps the older vertex and strip records. At World's End uses 32-byte vertices and 16-byte strips. A folder with no recognised executable uses the At World's End layout.

## Filelist

Versions 5–7 share one header. Versions 9–10 share another. Version 7 is what At World's End ships. Byte 0 selects the endian: non-zero means little-endian.

| Offset | Field |
| --- | --- |
| 0x00 | version |
| 0x04 | size of the `.bin` |
| 0x08 | file count |
| 0x0C | `build_type` (**unknown** meaning). 0 on `Filelist`, 1 on the other packs |
| 0x0E | `num_filelists`, the last data-file index, not a count. One `.000` is 0 |
| 0x10 | name-table offset relative to 0x10 |
| 0x14 | file records |

A version 5–7 record is length, hash, version, flags, location count, then `addr` and data-file index per location. **Unknown:** `flags`, and what more than one location means. The reader uses the first location.

The name table is one u32 per file, each relative to its own slot. Version 7 stores each byte as `plain - 0x16 + i + j`, where `i` is the name's rank after sorting the string offsets and `j` is the byte index. Decoding stops at the first plain NUL. Version 9 uses that same scramble. Version 10 uses `plain + 0x6a + 4*i + 4*j`. Paths may start with a drive prefix; listed paths drop it.

## EDB v252

Magic `GEOM` (`4D 4F 45 47` on a little-endian file). Lists are `EXGeoHashArray`: i16 count, i16 `hash_size` (**unknown**), i32 relptr. The common record is hash, section, debug, absolute address, and an unused pointer.

| Offset | List | Record size |
| --- | --- | --- |
| 0x50 | entities | 20 |
| 0x58 | animations | 32 |
| 0x60 | skins | 36 |
| 0x70 | maps | 16 |
| 0xB0 | materials | present, **not decoded** |
| 0xB8 | textures | 28 |

Object types that are read: 0x601 mesh, 0x603 split, 0x606 instance, 0x607 navmesh, 0x608 map zone (the zone's refptr is **not** followed), 0x500 map, 0x102 animation, 0x200/0x201 skin. Hashes `0x8xxxxxxx` have no names. Global names are read from the user's `hashcodes.h`.

### Meshes

At World's End vertices are 32 bytes: position, normal, uv. The older v252 vertex is 24 bytes: position, a packed dword that is not a normal, uv. Strips are 16 bytes on At World's End and 20 bytes on the older layout: triangle count, texture index, min index, index count, flags, transparency. **Unknown:** `face_collision`, `face_info`, the dword at +0x70, and what `trans_type` means beyond being stored.

Strips walk the index buffer in order. Each takes `tricount + 2` indices, with alternating winding. If entity flag bit 0 is set, the strip's texture index selects the entity texture list; otherwise it selects the EDB texture list.

Flag 0x10 is never drawn. Those strips are kept as collision surfaces. On the older layout the flag is not treated as never-drawn.

Vertex colour on disk is D3DCOLOR (B, G, R, A). For At World's End, RGB is multiplied by two and clamped, because the renderer modulates colour by two and 0x80 is neutral. Alpha is unchanged. The older layout does not scale.

### Textures

The texture object (**Eurochef** field order) starts with width, height, depth, game flags, scroll, frame count, image count, frame rate, mip count and format. Version 250 and later has an external-file hash; when it is set, frame 0 lives in another file and is not decoded here. Decoded PC formats are RGB565, ARGB1555, ARGB8, DXT1, DXT1A, DXT2/3 and DXT4/5. ARGB4 is named and not decoded.

### Skins and animation

A skin stores a translation-only bind pose, a parent (0xFFFF is a root), and per-part palettes. A weight index is a palette slot times 3. The four strongest influences are kept and renormalised. Bone names are not in the file; the plugin labels them `bone_N`. The per-instance remap at runtime offset 0x2AC is **unknown** (its builder was not traced) and is not applied.

An animation channel is a 5th-order polynomial in `frame / frame_count`. Missing coefficients are zero. Quaternion `w` is rebuilt from xyz. If the stored z is at least 2, the real z is `z - 4` and `w` is negative. Root offset is added to bone 0. **Inferred:** 30 frames per second. It is not stored; every clip is marked inferred. Face and morph clips have no bones and are listed without curves. Anim sets and anim modes are not decoded.

### Maps, audio, video

The BSP is a 32-byte node: plane, two child indices, pad. A child above 0 is an internal node. 0 or a negative child is a zone leaf (`-k` is zone k). The node count follows only positive children, so a large negative leaf does not read off the end of the file. The BSP has no render geometry. Zone and placement offsets in the loaded object do not match the file offsets used here; that difference is **unknown**, and level pairing is not implemented.

MUSX v10 is recognised from `MUSX`, `PC__` and `DAT4` (rate, channels, data size, payload at 0x800). DAT4 frame layout is **unknown** and is not decoded to samples. An SBNK bank is an IFF `FORM SBNK` at 0x800. `PARA` holds a name and element hashes. `WAV_` points into `AUDD`. `WAV_` fields 6 and 7, and `STRM`, are **unknown**. Bank bytes are sliced out and not decoded as audio.

An MJP movie is a 16-byte header (frame count, width, height, an **unknown** fourth field) and concatenated JPEG frames. The frame rate is **unknown**.

## Follow-ups

- Morph and face animation, and the position deformers.
- Animation sets and modes, and the 0x2AC remap.
- Material-list contents. Local texture hashes have no names.
- Map zones, placements, and pairing a gameplay file with its visual file.
- Spreadsheet rows. The section header is known; the item table used by text export is not wired up.
- DAT4 samples, SBNK `STRM`, and loop markers.
- A stored frame rate for MJP, and the meaning of header field 5427 on the retail movies.
- Filelist `build_type`, `flags`, and multiple locations.
- glTF export. The host still exports raw bytes.

The Xbox 360 release uses a later EDB layout with EDL compression; see [xbox360.md](xbox360.md).
