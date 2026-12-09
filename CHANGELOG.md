# Changelog

## 0.3.1 - 2026-12-08

- The Windows installer can install to another folder or drive. Choose Change location, pick a folder, and Game Asset Studio is installed in `<folder>\EliteLevelSoftware\GameAssetStudio`. The window shows the full path, and Use default goes back to `%LocalAppData%\Programs\EliteLevelSoftware\GameAssetStudio` (Just me) or `%ProgramFiles%\EliteLevelSoftware\GameAssetStudio` (All users).
- The installer checks the free space on the drive you chose before it starts. When the drive is too small, the message names the drive, says how much is needed and free, and points to Change location. The window stays open with Try again, so a full C: is no longer a dead end. While installing to another drive, Setup keeps its scratch files on that drive too.
- The Start Menu shortcut, the Desktop shortcut, the Installed apps entry and uninstall all follow the chosen folder. Settings stay in `%AppData%\EliteLevelSoftware\GameAssetStudio`.
- For scripts, `--install-dir "<folder>"` installs silently into that exact folder.

## 0.3.0 - 2026-12-08

- The Spiderwick Chronicles (PS2) plugin. The disc is detected from `SYSTEM.CNF` (SLUS-21716) and its ZWD archives and PSW worlds.
  - ZWD files (SFZC-wrapped zlib) open as AWAD archives; every member is listed by name hash and type, and exports as decompressed bytes.
  - `pb` textures decode: PSMT8 with the CSM1 palette order, PSMT4, and the RGBA32 textures stored as PS2 IPU streams. All 4,485 textures on the US disc decode. The 2,231 stored in GS memory order are unswizzled, which also fixes the 4-bit textures whose alpha looked wrong.
  - All 339 PSPB props open in the viewer and export to glTF with their embedded texture. The reflection pass is dropped.
  - All 20 PSW worlds open as one level model each, with vertex colours (1.5 million triangles in total). Level texture mapping is not decoded yet.
  - All 247 character meshes (NM40) decode with their skeletons (aniz) and skin weights, and 223 have their body and head textures. They open in the viewer with animation playback and export to glTF with the skin and clips.
  - 3,361 of 3,363 animation clips (adat) decode, with root motion. Characters, skeletons and clips are named and linked through the archive's AMAP table (for example `Simon.nm40` and `Simon_Walk.adat`). A character plays only the clips its own skeleton names.
  - Everything is turned from the game's Z-up to Y-up.
  - Scripts, navigation meshes and audio are listed and export as raw bytes.
- glTF export: vertex colour and float weight buffers carry the vertex-buffer target, so skinned and vertex-coloured files pass the Khronos glTF validator with no issues.
- PS2 discs: `SYSTEM.CNF` gives the title ID (`SLUS-21716`) and the `ps2` platform.
- Tests that read the real disc are skipped until `EGAS_SPIDERWICK_PS2` points at your own copy.
- At World's End on Xbox 360: characters now come with their skeletons, skin weights and animations. Skeletons come from the animskin resources, weights from each entity's bone palettes, and all 2,785 clips decode. They play in the viewer and export with `egas export --format gltf`. A character's own clip sets (for example `jack_an_*` for `jack_bp`) are attached by default, and `--clips matching` adds every clip made on a compatible rig. Across the disc, 690 of 692 skinned entities get a skeleton and weights.
- Plugins can pair models and clips by bone name instead of bone count (`IClipMatcher`). Clips found this way decode only when played or exported.
- glTF export: animation translation outputs no longer carry a vertex-buffer target, so files pass the Khronos glTF validator.

## 0.2.0

- Bring your own keys: Settings has a Switch keys path, and every `egas` command takes `--keys <prod.keys or folder>`. The path is also read from `EGAS_KEYS`, then from `~/.switch/prod.keys`. Only the path is stored. No keys are included, and a missing keys file or an image that stays encrypted says what to do (`egas` exits 3).
- A missing game file or folder is reported with its path.
- Tests that read a real game are skipped, with the reason, until `EGAS_EUROCOM_AWE_ROOT`, `EGAS_EUROCOM_AWE360` or `EGAS_D3_SOURCES` points at your own copy.
- Windows, macOS and Linux installers on every release, with `SHA256SUMS.txt`. Windows installs to `%LocalAppData%\Programs\EliteLevelSoftware\GameAssetStudio` and includes `egas`.
- Settings moved to `%AppData%\EliteLevelSoftware\GameAssetStudio` (and the matching Application Support and `.config` folders). Settings from the older `EliteLevel` folder are copied on first start.
- The app has an icon.
- Discfolio is now consumed at 0.7.1.
- 3D model viewer: orbit, pan, zoom and frame, with textures, wireframe, skeleton and collision toggles. Textures preview in the same pane.
- Characters play clips shared by every model on the same rig, not only clips in their own file.
- glTF binary export (`egas export --format gltf`, and Export glTF in the viewer) with textures, skin and clips.
- `egas render` saves PNG renders of models, optionally posed on a clip frame.
- Diablo III (Xbox 360, PS3, Switch): models and textures open in the viewer and export to glTF, with diffuse textures found through the TOC files. DXT1/3/5, ARGB8, ARGB1555 and L8; Xbox 360 tiling and Switch block-linear layouts are undone. Static and skinned pieces, and the PS3's split streams and per-palette batches, are read. Bone and material names stay as hashes.
- Diablo III: CPKs over 2 GB open, and Switch CPKs that start with an empty sector read at full speed.
- At World's End on Xbox 360: the disc opens directly. Its resource EDBs (big-endian, EDL-compressed) list every resource; textures (DXT1, DXT5, DXN normal maps, L8, animated) and meshes (static, skinned in bind pose, multi-part, level parts) open in the viewer with their diffuse textures, and each `_geo` level also opens as one merged model. Animations, skeletons, scenes, scripts and particles are listed and export as decompressed bytes.
- Eurocom: EDB resources on Xbox 360 are read only when opened, so a whole disc no longer sits in memory; DXT decoding no longer slows down on large textures (PC and Xbox 360).
- The Xbox 360 texture address map moved to the shared Geometry library so every plugin uses one copy.
- Eurocom: EDBs are read in full from packs, so streamed textures and animations decode (At World's End: 3,979 models, 6,999 textures, 1,784 animations). One bad file or section no longer stops the whole game from opening.

## 0.1.0

- Diablo III console plugin: CPK versions 6 and 7, both byte orders, CoreTOC and Prefetch.
- Eurocom plugin for Pirates of the Caribbean: At World's End on PC.
  - Filelist versions 5–7 and 9–10, including v7 and v10 name unscrambling.
  - EDB v252 meshes, split entities, textures, skins and skeletal animation.
  - Strip flag 0x10 is kept as a collision surface. Vertex colour RGB is scaled by two.
  - Ice Age 2, which is also EDB v252, keeps the older vertex and strip layout when its executable is present.
  - Navmesh and instance entities, BSP trees sized from positive children only, SBNK banks, MUSX headers and MJP frames.
- Shared curve evaluation, skin-weight selection and an animation clock other plugins can use.
- The preview lists clips and can play, pause, scrub, and hold a character in place.
- Discfolio is consumed from the public HTTPS repository.
- The window uses Elite Level Design System v3: oxblood surfaces, a red-brown frame, one gold primary button per view, and the version credit in the status bar and About.
