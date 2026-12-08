# Unity Extractor Utility Asset Studio (multi-threaded)

**Current version:** see the [VERSION](VERSION) file or the [Releases](https://github.com/Razviar/assetstudio/releases) page.

A Unity asset extraction tool for Unity 2.x through Unity 6, with a GUI for browsing and a command-line tool for batch work. Loading and export are multi-threaded.

## What's new

**2.7.1**

- **Options → Specify UnityCN Key** picks a key again ([#40](https://github.com/Razviar/assetstudio/issues/40)). A key was chosen by double-clicking its row header, which the 2.7.0 theme hides, so no key could be chosen and a double-click on a key started editing it. Now a double-click anywhere on a key's row picks it, and so does the new **Use key** button. F2 or typing still edits a cell, and the empty last row is still for adding a key.
- A key typed in that list with a character that is not a hex digit is left out with a warning, as a key of the wrong length is, instead of showing an error.
- **Misc. → Asset Browser**: a click selects the whole row, so **Load Selected** and **Export Selected** act on the rows clicked. With the row headers hidden since 2.7.0, a click selected only one cell.

**2.7.0**

Many of these changes are ported from [AssetStudioMod](https://github.com/aelurum/AssetStudioMod) (aelurum, MIT).

*Unity versions*

- Files from Unity 6000.5 and later load: serialized file formats 23 to 26 (type trees stored outside the file or shared between trees), UnityFS bundle format 9, `cah:/` resource paths, and the new Sprite, SpriteAtlas, Mesh, AnimationClip, AnimatorController and Shader layouts. Ported from [AssetStudioMod](https://github.com/aelurum/AssetStudioMod) and [UnityPy](https://github.com/K0lb3/UnityPy).
- Fixes from AssetStudioMod for every Unity version:
  - A bundle whose blocks info is at its end loads when the file is padded or holds more bundles.
  - Format 6 bundles from 2019.4 with a padded header load.
  - An LZMA or Zstd block of the wrong size is an error instead of a short block.
  - A Unity version that does not parse is read as stripped, so `--unity_version` applies.
  - Sprites' secondary texture names are read correctly.

*GUI*

- The GUI has a new look, light or dark: **Options → Theme** follows Windows or picks one. Lists, menus, tabs and dialogs are redrawn flat, the preview shows transparency over a checkerboard, and the layout scales with high-DPI displays.
- **Export images without alpha**, **Allow duplicate names** and **Overwrite existing files** moved from the Options menu into **Options → Export options**, under Output, next to the other export settings.
- Files and folders given to `AssetStudio.GUI.exe` on the command line are loaded at start, and the title bar shows the version.
- **Options → Show dump as a tree** shows the Dump tab as a tree of fields with their names, types and values, and names what each PPtr points to. Large arrays open a thousand elements at a time. Right-click a line to copy it, its name or its value, or to go back to the text dump.
- Scene Hierarchy has a right-click menu: **Related assets** jumps to the object's components and meshes in the Asset List, **Select all**, **Select children** and **Clear selection** set the check boxes, the selected objects export split or merged, and the tree expands or collapses at once. **Exact name** next to the search box finds nodes named exactly as typed, any case, instead of by regex.
- **Exclude** next to the Asset List search box turns the search around: the assets it matches by name, container or PathID are hidden and the rest are shown.

*Export*

- `--image_format Webp` (CLI) and **Webp** in **Options → Export options** (GUI) write Texture2D and Sprite images as lossless WebP, smaller than PNG with the same pixels. A model's textures are still written as PNG, since few FBX readers load WebP.
- Texture2DArray assets are listed and exported: each slice as its own image, named `<name>_<index>` with the index counted from 0, in the image format chosen for Texture2D (with **Convert Texture2D** off, each slice's raw data as `.tex`). The GUI shows the first slice. Type options saved by an earlier version get Texture2DArray added, parsed and exported.
- `--unpack_normal_maps` (CLI) and **Unpack normal maps** in **Options → Export options** (GUI) export Texture2D normal maps that Unity stores packed (DXT5nm or BC5, x and y only) as ordinary normal maps, with z rebuilt in blue and alpha opaque. Off by default.
- A sprite whose alpha Unity keeps in a second texture (ETC1 split alpha) takes its alpha from it, so it exports transparent instead of opaque. `--no_alpha_mask` (CLI) or unticking **Apply sprite alpha masks** in **Options → Export options** (GUI) exports it as before. Other sprites are unchanged.
- `--keep_sprite_size` (CLI) and **Keep original sprite sizes** in **Options → Export options** (GUI) export each sprite at the size of its own rect, with the transparent border Unity trimmed off when it packed the sprite put back. Off by default.
- `--export_type DumpJSON` (CLI) and **Export → Dump (JSON)** (GUI) write any asset's type-tree fields as JSON, the Dump export's content in JSON. `JSON` keeps writing the type tree only for MonoBehaviours. Objects of a file without type trees are written as `JSON` writes them.
- `--raw_resource_data` (CLI) and **Raw: add resource data** in **Options → Export options** (GUI): a raw export also writes the data a Texture2D, AudioClip or VideoClip keeps in a `.resS` or `.resource` file, next to its `.dat` as `name.resS` or `name.resource`. Off by default; the `.dat` files are the same either way.
- `--raw_byte_array` (CLI) and **Raw: MonoBehaviour bytes** in **Options → Export options** (GUI): a raw export also writes a MonoBehaviour's first field, when it is a byte array (a script that keeps a table or a blob as `byte[]`), next to its `.dat` as `name.bytes`. With a type tree the field must be an array of bytes; without one (common in IL2CPP games) the four bytes after the name are taken as its length when an array that long fits, so a script that starts with something else can come out as a few bytes of its data. Off by default; the `.dat` files are the same either way.
- `--filename_format Name|Name_PathID|PathID` (CLI) and **File names** in **Options → Export options** (GUI) name files `name @PathID`, or by PathID alone.
- CLI: `--exclude_names` and `--exclude_containers` leave out the assets that match, and `--path_ids` exports only the PathIDs given, matched exactly.
- CLI: `--strip_prefix` takes a start off container folders with `--group_assets ByContainer`. `--extract` only unpacks bundles. `--max_export_tasks` (GUI: **Export tasks**) sets how many assets export at once.
- CLI: `--types Font` exports fonts. Each type now follows its own export setting, as in the GUI; fonts used to follow GameObject's setting, which is off.

*Fixes*

- WebGL builds load again: every `.data` file (and `.data.gz` / `.data.br`) failed to open.
- Assets inside a zip or APK export their textures, sounds and videos again, and split files (`.split0`, `.split1`...) in a folder of the zip are joined.
- Loading no longer stops when a packed sprite names a sprite atlas that is not loaded: the sprite uses the atlas that packs it.
- Type trees read Unity's one-byte `char`, so a Font's data and the fields after a char array read right (Dump and JSON). A class named `string` is read as the class it is.
- MovieTexture placeholders from Unity 2019.3 on load instead of failing; they hold no movie, so nothing is exported for them.
- UnityCN key for Punishing: Gray Raven Global/KR 4.8, at the end of the key list, so every other key keeps its index.
- Models whose MeshRenderer or SkinnedMeshRenderer the built-in reader cannot read are read from the file's type tree when it has one, so they export with their meshes, materials and bones instead of failing to load or coming out empty ([#4](https://github.com/Razviar/assetstudio/issues/4), [#11](https://github.com/Razviar/assetstudio/issues/11)). Those files no longer need "Parse" unticked for renderers.
- Meshes with line or point submeshes, or no index buffer, load and export without those faces instead of failing to load.
- Skinned meshes that leave out the weight channel (one bone per vertex) export bound to their bones, and FBX export no longer fails when a bone has no node in the model.
- Compressed meshes that keep 32-bit indices as raw bytes no longer come out with garbled triangles.
- Model export no longer fails on one bad AnimationClip: that clip is left out with a warning. Clips are not converted at all when **Export animations** is off.
- Tight-packed sprites are cut out by their whole mesh at once, so long thin triangles no longer leave holes in them.
- Sprite exports keep the colour under fully transparent pixels, so `--drop_alpha` shows it for Sprites as it does for Texture2D; those pixels used to come out black.
- A sprite whose atlas lacks its entry, its texture or its rect is cut from its own render data instead of giving no image.
- An AudioClip that FMOD cannot convert to WAV (XMA on a PC, a damaged clip) is exported as its own data, such as `.fsb`, with a warning naming the clip. Before, nothing was written and nothing logged. A clip that fails no longer leaves FMOD open, which after a few failures stopped every later clip from converting. 8-bit clips, and clips FMOD decodes to floating point, are written as proper WAV files.
- Shader export no longer crashes the program (exit code 139) on a DX11 program the HLSL decompiler cannot read: the disassembler it falls back to was given a wrong address. Such programs are now disassembled. A program's DXBC container is checked before native code reads it, and one that is broken is written as a comment.
- Grouping by container: a `:` in a container no longer stops the export, and `..` or a rooted container no longer writes outside the output folder. A name too long for Windows is shortened the same way on every run, and a TextAsset with no extension anywhere is written as `.txt`.

**2.6.2**

- `--drop_alpha` (CLI) and **Export images without alpha** (GUI Options menu) write Texture2D and Sprite images opaque, without their alpha channel. Some games keep the colour under a fully transparent alpha and use the alpha as a mask for a shader, as Marvel Snap does in its card backgrounds. Their PNGs looked blank or black, and only a JPEG showed the art.

**2.6.1**

- Sprites with an empty texture rect, such as diced sprites, are drawn from their mesh. Before, they were skipped with a warning, and the GUI preview showed nothing ([#1](https://github.com/Razviar/assetstudio/issues/1)).

**2.6.0**

- `--overwrite` (CLI) and **Overwrite existing files** (GUI) replace the files of an earlier export ([#3](https://github.com/Razviar/assetstudio/issues/3)). `--allow_duplicates` brings the Allow duplicates setting to the command line.
- The line after an export says why assets were skipped: a shared name, a file already there, or nothing to export ([#8](https://github.com/Razviar/assetstudio/issues/8), [#25](https://github.com/Razviar/assetstudio/pull/25)).

**2.5.0**

- Shader export lists each sub program's constant buffers, parameters and bindings before its code, so the decompiled `cb0[78]` can be read as `unity_MatrixVP` ([#23](https://github.com/Razviar/assetstudio/pull/23)).

**2.4.2** (the first release with signed binaries)

- Shaders from Unity 6 player builds export with their programs. Before, some failed with errors and the rest had no programs ([#22](https://github.com/Razviar/assetstudio/pull/22)).
- `[SerializeReference]` data is read in JSON and Dump exports ([#21](https://github.com/Razviar/assetstudio/pull/21)).
- Texture formats follow Unity's numbering from 66 up, so ASTC HDR, RG32, RGB48 and RGBA64 textures decode as the right format, and the eight `*_SIGNED` formats decode ([#19](https://github.com/Razviar/assetstudio/pull/19)).
- CLI:
  - exits with code 1 when it fails;
  - takes several `--names` / `--containers` values;
  - `--export_type JSON` writes a MonoBehaviour's full type-tree data ([#18](https://github.com/Razviar/assetstudio/pull/18)).
- Unity 6 Renderer and Shader objects parse, and Switch textures are unswizzled ([#17](https://github.com/Razviar/assetstudio/pull/17)).
- Fixes to parallel loading and export, and to the GUI options kept across updates (#6, #12 to #16).

Older changes are on the [Releases](https://github.com/Razviar/assetstudio/releases) page.

## Download

Get the latest build from the [Releases](https://github.com/Razviar/assetstudio/releases) page. There are two packages; pick the one for the .NET Desktop Runtime you have:

- **AssetStudio-net10.0-win.zip** (recommended): needs the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0).
- **AssetStudio-net8.0-win.zip**: needs the [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0). .NET 8 support ended on 10 November 2026, so use the .NET 10 package if you can.

Each package holds both programs:

- **AssetStudio.GUI.exe**: the graphical interface.
- **AssetStudio.CLI.exe**: the command-line version, for automation.

Since 2.4.2, AssetStudio's own executables and DLLs are code-signed by **DOTGG PTY LTD**. To check a download, run `Get-AuthenticodeSignature .\AssetStudio.GUI.exe` in PowerShell: it should say `Valid`. The third-party DLLs in the package are shipped as their authors built them.

## Project History

This project has evolved through several iterations:

1. **Original**: [Perfare/AssetStudio](https://github.com/Perfare/AssetStudio) - The original AssetStudio project
2. **Fork**: [RazTools/Studio](https://github.com/RazTools/Studio) - Enhanced version with additional features
3. **Current**: Both upstream projects have paused active development, so we continue maintaining and updating this fork independently

Only one feature needs an Internet connection: downloading a Genshin Impact asset_index in the GUI, which comes from [gi-asset-indexes](https://github.com/14eyes/gi-asset-indexes) on GitHub.

## Features

### What it exports

With the default export type (`Convert`):

| Asset | Exported as |
|---|---|
| Texture2D, Sprite | PNG (default), JPEG, BMP, TGA or lossless WebP |
| Texture2DArray | one image per slice, `<name>_0`, `<name>_1`..., in the Texture2D format |
| AudioClip | WAV (through FMOD); a clip FMOD cannot convert, as its own data (such as `.fsb`) |
| Mesh | OBJ |
| GameObject, Animator | FBX, with its meshes, materials, textures and (optionally) animations |
| AnimationClip | `.anim` |
| Shader | `.shader` text, with decompiled DX11 programs (disassembled when the decompiler cannot read one) |
| MonoBehaviour, Material | JSON |
| TextAsset | `.txt` (the raw bytes) |
| Font | TTF or OTF |
| VideoClip, MovieTexture, other types | raw data |

`--export_type Dump` writes Unity's type-tree text, and `DumpJSON` the same type tree as JSON, for every type. `JSON` writes the type tree as JSON for a MonoBehaviour and the fields AssetStudio reads for other types. `Raw` writes each object's bytes (with `--raw_resource_data`, also what it keeps in a `.resS` or `.resource` file; with `--raw_byte_array`, also a MonoBehaviour's leading byte array as `name.bytes`).

### Unity version support

**Supported versions**: Unity 2.x through Unity 6 (6000.0 to 6000.7).

- Unity 6 bundles, assets, textures, meshes, renderers and shaders all parse. Version strings use the 6000.x.y form.
- Unity 6000.5 and later write new file formats: a type tree can be kept outside its file (named by its hash) or share parts with other trees, bundles use format 9, and resource paths can start with `cah:/`. These are read. A serialized file format newer than the newest known (26) is read as 26, with a warning. The class layouts up to 6000.7 were checked against Unity's own type trees. The support for these versions follows [AssetStudioMod](https://github.com/aelurum/AssetStudioMod) (aelurum, MIT) and [UnityPy](https://github.com/K0lb3/UnityPy) (MIT).
- Unity 7000 alphas read as 6000.7, plus the discrete curves of an AnimationClip as AssetStudioMod reads them.
- Some games strip the Unity version from their files (the header says `0.0.0`). Give the real version with `--unity_version` (CLI) or **Options → Specify Unity version** (GUI). In the GUI, a dialog asks for it when such a file is loaded, and the answer applies to the rest of the batch.

### Textures

- Every Unity texture format decodes, except the legacy `ARGBFloat` and `RGBFloat`. That covers:
  - DXT/BC1–BC7 and the Crunched variants;
  - ETC, ETC2 and EAC;
  - ASTC, LDR and HDR;
  - PVRTC and ATC;
  - the 8- to 32-bit-per-channel formats, including RG32, RGB48, RGBA64 and the `*_SIGNED` formats.
- A signed value s is written as s + 128, so 0 becomes mid-grey.
- Switch textures are unswizzled. Textures swizzled for other consoles are not.
- PNG, BMP and TGA keep the alpha channel. Some games use a texture's alpha as a mask for a shader rather than as transparency. The colour under alpha 0 is still in the file, but most viewers show those pixels as empty or black. `--drop_alpha` (CLI) or **Export images without alpha** in **Options → Export options** (GUI) writes the image opaque: it looks the way a JPEG shows it, without the JPEG's loss. In the GUI preview, Ctrl+A turns the alpha channel off and on. Textures written with exported models always keep their alpha.
- Normal maps that Unity stores packed (DXT5nm or BC5) export as stored. `--unpack_normal_maps` (CLI) or **Unpack normal maps** (GUI) rebuilds them as ordinary normal maps.
- A Texture2DArray exports one image per slice, `<name>_0`, `<name>_1`...
- A sprite is cut from its texture by its texture rect. A sprite whose texture rect is empty is drawn from its mesh instead: each triangle takes the pixels its UVs point at. Diced sprites (for example Naninovel's SpriteDicing, whose texture is a jumble of square tiles) come out whole this way.
- A sprite whose alpha is in a second texture (ETC1 split alpha) takes its alpha from it; `--no_alpha_mask` turns that off. Unity trims a sprite's transparent border when it packs it: `--keep_sprite_size` (CLI) or **Keep original sprite sizes** (GUI) puts it back.

### Shaders

- A shader exports as ShaderLab text with its properties, passes and states, and its programs.
- DX11 programs are decompiled to HLSL. A program the decompiler cannot read is disassembled instead. Each program's DXBC container is checked before native code reads it, and one that is broken is written as `// DXBC program not decoded: <reason>`.
- Each sub program starts with its parameter listing (`ConstBuffer "$Globals" 2112`, `Matrix 1248 [unity_MatrixVP]`, `BindCB "$Globals" 0`, `SetTexture 0 [_MainTex] 2D 0`). Offsets are in bytes and a register is 16 bytes, so `cb0[78]` to `cb0[81]` is `unity_MatrixVP`.
- Unity 6 player builds are supported (programs in `m_PlayerSubPrograms`, parameters in their own blob entries).

### MonoBehaviours

- MonoBehaviours export as JSON read through their type tree.
- Some files carry no type trees (common in IL2CPP games). For those, give the folder of dummy DLLs with `--dummy_dlls` (CLI). The GUI asks for it with a "Select Assembly Folder" dialog the first time it needs one. Without them, the export logs a warning and writes only the object's name and script.
- `[SerializeReference]` data is included (see the notes below).

### GUI

- **Options → Theme**: Light, Dark, or Follow Windows.
- The Asset List search box takes a regex and matches the name, the container and the PathID. **Exclude** next to it hides what matches instead.
- The Dump tab shows the type-tree text dump, or with **Options → Show dump as a tree** a tree of fields with their types and values, which names what each PPtr points to.
- Scene Hierarchy's right-click menu lists an object's related assets, sets the check boxes (all, children, none), exports the checked objects split or merged, and expands or collapses the tree. **Exact name** makes its search match whole names instead of a regex.
- Files and folders given to `AssetStudio.GUI.exe` on the command line are loaded at start.

### Performance

- **Parallel bundle loading**: bundles are decompressed on several threads, which shortens load times for games with many bundles.
- **Parallel export**: assets are exported on all CPU cores.
- Each exported file gets its own name, so parallel exports never overwrite one another.

### File names

- When several assets share a name, only the first is exported. With **Allow duplicate names** (GUI, Options → Export options) or `--allow_duplicates` (CLI), the others are exported as `name (1)`, `name (2)`... in the same order on every run.
- A file already in the output folder is kept and its asset skipped. With **Overwrite existing files** (GUI, Options → Export options) or `--overwrite` (CLI), files an earlier export left are replaced. Assets of the same export still never replace one another.
- File and folder names change only where they would fail or leave the output folder: characters Windows rejects become `_`, a name longer than 255 characters with its extension is cut and ends in `~` and a hash, and container folders stay inside the output folder. `--filename_format` / **File names** can add the PathID (`name @123`) or use it alone.
- The line after an export says how many assets were skipped for each reason: a name taken by another asset, a file already there, or nothing to export (or an error, which the log shows).

---

## How to use

There is a GUI tutorial [here](https://gist.github.com/Modder4869/0f5371f8879607eb95b8e63badca227e) (thanks to Modder4869).

CLI examples:

```powershell
# Every texture in a folder of bundles, as PNG
AssetStudio.CLI.exe "D:\Game\StreamingAssets" "D:\Out" --game Normal --types Texture2D

# Export again into the same folder, replacing the files of the last export
AssetStudio.CLI.exe "D:\Game\aa" "D:\Out" --game Normal --types Texture2D --overwrite

# Textures whose alpha is a mask for a shader: write them opaque
AssetStudio.CLI.exe "D:\Game\aa" "D:\Out" --game Normal --types Texture2D --drop_alpha

# A game whose files say 0.0.0: give the Unity version
AssetStudio.CLI.exe "D:\Game\aa" "D:\Out" --game Normal --unity_version 6000.0.58f2 --types Sprite Texture2D

# One MonoBehaviour by name, as JSON, quiet log, with IL2CPP dummy DLLs
AssetStudio.CLI.exe "D:\Game\data.bundle" "D:\Out" --game Normal --types MonoBehaviour --names "^Title Shared Data$" --export_type JSON --dummy_dlls "D:\Game\DummyDll" --logger_flags Warning,Error

# Every material and its type-tree fields as JSON (the Dump export's content, as JSON)
AssetStudio.CLI.exe "D:\Game\aa" "D:\Out" --game Normal --types Material --export_type DumpJSON

# Card art without the masks, PathIDs in the names, container folders without their common start
AssetStudio.CLI.exe "D:\Game\aa" "D:\Out" --game Normal --types Sprite Texture2D --group_assets ByContainer --strip_prefix "assets/baked" --exclude_names "_mask$" --filename_format Name_PathID

# Two assets by PathID (negative ids work; values can also be joined with ',' or listed in a file)
AssetStudio.CLI.exe "D:\Game\aa" "D:\Out" --game Normal --path_ids -7667706610397469283 -5612407144788948367

# Unpack the bundles only
AssetStudio.CLI.exe "D:\Game\aa" "D:\Unpacked" --game Normal --extract
```

The CLI exits with code **0** when it ran, and **1** when it could not:
- a bad argument;
- an unknown `--game` or `--key_index`;
- a `--types` value that is not a class type;
- an input path that does not exist, or holds no files;
- an unexpected error.

A single asset that fails to export is logged as an error and does not change the exit code.

CLI options (`--game` and `--key_index` list their values in `--help`):

```
Description:

Usage:
  AssetStudio.CLI <input_path> <output_path> [options]

Arguments:
  <input_path>   Input file/folder.
  <output_path>  Output folder.

Options:
  --silent                                               Hide log messages.
  --logger_flags <Verbose,Debug,Info,Warning,Error,All>  Log events to show. Give several as separate values or joined with ',' or '|'. [default: Debug|Info|Warning|Error]
  --types <Texture2D|Shader:Parse|Sprite:Both|etc..>     Specify unity class type(s)
  --names <names>                                        Name regex filter(s), case-insensitive, matching anywhere in the name. Each value is a regex, or a file with one regex per line.
  --containers <containers>                              Container regex filter(s), case-insensitive, matching anywhere in the container. Each value is a regex, or a file with one regex per line.
  --exclude_names <exclude_names>                        Leave out assets whose name matches any of these regexes, taken as --names takes them.
  --exclude_containers <exclude_containers>              Leave out assets whose container matches any of these regexes, taken as --containers takes them.
  --path_ids <path_ids>                                  Export only the assets with these PathIDs, matched exactly. Give several as separate values or joined with ','. A value can also be a file with one PathID per line.
  --game <see --help> (REQUIRED)                         Specify Game.
  --key_index <see --help>                               Specify key index. [default: 0]
  --map_op <All|AssetMap|Both|CABMap|Load|None>          Specify which map to build. [default: None]
  --map_type <JSON|MessagePack|None|XML>                 AssetMap output type. [default: XML]
  --map_name <map_name>                                  Specify AssetMap file name. [default: assets_map]
  --unity_version <unity_version>                        Specify Unity version.
  --group_assets <ByContainer|BySource|ByType|None>      Specify how exported assets should be grouped. [default: ByType]
  --strip_prefix <prefix>                                With --group_assets ByContainer, leave this start off each container's folders: "assets/art" puts assets/art/cards/x.png in cards. '/' and '\' are alike and case is ignored. A container that does not start with it keeps its whole path.
  --export_type <Convert|Dump|DumpJSON|JSON|Raw>         Specify how assets should be exported. [default: Convert]
  --image_format <Bmp|Jpeg|Png|Tga|Webp>                 Specify texture export format for Texture2D and Sprite assets (Png, Jpeg, Bmp, Tga, Webp). Webp is lossless; models keep Png textures. [default: Png]
  --filename_format <Name|Name_PathID|PathID>            Name exported files after the asset's name, its name and PathID ("name @123"), or its PathID alone. [default: Name]
  --key <key>                                            XOR key to decrypt MiHoYoBinData.
  --ai_file <ai_file>                                    Specify asset_index json file path (to recover GI containers).
  --dummy_dlls <dummy_dlls>                              Specify DummyDll path.
  --allow_duplicates                                     Export assets that share a name as "name (n)" instead of skipping them (also the allowDuplicates setting in the config).
  --overwrite                                            Replace files an earlier export left in the output folder instead of skipping those assets. Assets of this run never replace one another.
  --drop_alpha                                           Write Texture2D and Sprite images without their alpha channel, every pixel opaque. For textures whose alpha is a mask for a shader rather than transparency: the image then shows the colour stored under it, as a Jpeg does.
  --raw_resource_data                                    With --export_type Raw, also write the data a Texture2D, AudioClip or VideoClip keeps in a .resS or .resource file, next to its .dat as name.resS or name.resource.
  --raw_byte_array                                       With --export_type Raw, also write a MonoBehaviour's first field, when it is a byte array, next to its .dat as name.bytes. A file without type trees does not say what that field is: the four bytes after the name are taken as the array's length.
  --no_alpha_mask                                        Export sprites without their alpha texture. A sprite whose alpha Unity keeps in a second texture (ETC1 split alpha) otherwise takes its alpha from it; other sprites are the same either way.
  --keep_sprite_size                                     Export each sprite at the size of its own rect, with the transparent border Unity trimmed off when it packed the sprite put back, instead of the trimmed part only.
  --unpack_normal_maps                                   Export Texture2D normal maps that Unity stores packed (DXT5nm or BC5, x and y only) as ordinary normal maps: x in red, y in green, z rebuilt in blue, alpha opaque. Other textures are the same either way.
  --max_export_tasks <count>                             How many assets are exported at once. 0 uses one per CPU core. [default: 0]
  --extract                                              Only unpack the input's bundles (and web, blk and block files) into the output folder, each into a <file>_unpacked folder of its inner files. Nothing is exported, and the filters do not apply.
  --version                                              Show version information
  -?, -h, --help                                         Show help and usage information
```

---

NOTES:

```
- a MeshRenderer or SkinnedMeshRenderer that the built-in reader cannot read (a Unity version or a game's own fields it does not know) is read from the file's type tree, when the file has one, and the log says so at Debug level. In a file without type trees they are read as before.
- in case of need to export models/animators without fetching all animations, untick "Collect animations" in "Options -> Export options" (Fbx group).
- games that strip the Unity version from their bundles (the header says 0.0.0, e.g. Marvel Snap) need the version given with --unity_version (CLI) or the "Specify Unity version" box in the Options menu (GUI).
- a MonoBehaviour's [SerializeReference] fields hold ids, and the objects they point to are in its "references" block, written as UnityPy reads it: {"version": 2, "RefIds": [{"rid", "type": {"class", "ns", "asm"}, "data"}, ...]}. A null reference has no "data". Files from Unity 2019.3 to 2021.1 (registry version 1) come out in the same shape, rid being the entry's index.
```

---

## Building from source

You need Windows and the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0); it builds the .NET 8 target too.

```powershell
dotnet build AssetStudio.sln -c Release
dotnet test AssetStudio.Tests/AssetStudio.Tests.csproj -c Release
```

- Both programs build into `AssetStudio.GUI/bin/Release/net10.0-windows/` (and `net8.0-windows/`). The CLI is copied next to the GUI.
- The native FBX library is prebuilt in `AssetStudio.GUI/Libraries`.
- The version comes from the `VERSION` file.
- How releases are made and signed is in [RELEASE.md](RELEASE.md). Unity 6 format notes are in [UNITY_6000_FIXES.md](UNITY_6000_FIXES.md).

---

Special Thank to:

- Perfare: Original author.
- Razmoth (Raz): Creator of [RazTools/Studio](https://github.com/RazTools/Studio) updated fork.
- Khang06: [Project](https://github.com/khang06/genshinblkstuff) for extraction.
- Radioegor146: [Asset-indexes](https://github.com/radioegor146/gi-asset-indexes) for recovered/updated asset_index's.
- Ds5678: [AssetRipper](https://github.com/AssetRipper/AssetRipper)[[discord](https://discord.gg/XqXa53W2Yh)] for information about Asset Formats & Parsing.
- mafaca: [uTinyRipper](https://github.com/mafaca/UtinyRipper) for `YAML` and `AnimationClipConverter`.
