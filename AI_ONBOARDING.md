# AI Assistant Onboarding Guide for AssetStudio

**Purpose**: what an assistant needs to know before changing this code, checked against the code as of 2.5.0 (December 2026). The version itself is in [VERSION](VERSION). User-facing documentation is in [README.md](README.md), the release process in [RELEASE.md](RELEASE.md), and the Unity 6 format work in [UNITY_6000_FIXES.md](UNITY_6000_FIXES.md).

---

## Project overview

AssetStudio reads Unity game files (bundles, serialized files, resource files) and exports their assets (textures, meshes, models, audio, shaders, MonoBehaviour data...) to standard formats. It supports Unity 2.x through Unity 6 (6000.x), and a list of games with their own encryption or containers (miHoYo, UnityCN and others, chosen with `--game`).

- **Language**: C#. Every project targets both `net8.0-windows` and `net10.0-windows`; the tests target `net10.0-windows`.
- **Programs**: a Windows Forms GUI (`AssetStudio.GUI`) and a command-line tool (`AssetStudio.CLI`).
- **Version**: one place, the `VERSION` file. `Directory.Build.props` stamps it on every assembly. Never set `Version`, `AssemblyVersion` or `FileVersion` in a `.csproj`.

### Project structure

```
AssetStudio/                    Core library: file formats and Unity class readers
├── Classes/                    One reader per Unity class (Texture2D.cs, Shader.cs, Mesh.cs, Renderer.cs, ...)
├── AssetsManager.cs            Loads files and folders, reads objects
├── SerializedFile.cs           Serialized file header, type trees (in the file, or from 6000.5 kept outside it by hash), object table, Unity version
├── BundleFile.cs               Bundle decompression
├── TypeTreeHelper.cs           Reads an object through its type tree (JSON export, Dump, GUI preview)
├── DumpNode.cs, DumpJson.cs    The Dump tab's tree view (no WinForms), and the DumpJSON export
├── GameManager.cs              GameType and the per-game settings behind --game
└── Logger.cs, ILogger.cs       Logging

AssetStudio.Utility/            Converters used by both programs
├── Texture2DConverter.cs       Texture decoding (every Unity format but ARGBFloat/RGBFloat)
├── Texture2DSwitchDeswizzler.cs
├── ShaderConverter.cs          .shader text: ShaderLab, programs, parameter listing; DxbcContainer checks a program before native code
├── MonoBehaviourConverter.cs   Type trees for MonoBehaviours from dummy DLLs
├── ModelConverter.cs           GameObject/Animator to the FBX exporter
├── SpriteHelper.cs             Cuts a sprite from its texture (rect, or its mesh for tight and diced sprites)
├── ExportPaths.cs              Output names: one reservation per path, --filename_format, container folders
├── RawExport.cs                Raw export's extras (--raw_resource_data, --raw_byte_array)
├── TextSearch.cs               The GUI's search rules (Exclude, exact name), kept out of the window to test
└── AudioClipConverter.cs       Audio through FMOD

AssetStudio.CLI/                Program.cs (Run, exit codes), Components/CommandLine.cs (options), Studio.cs, Exporter.cs
AssetStudio.GUI/                MainForm.cs (window, asset list), Studio.cs (export), AssetBrowser.cs (AssetMap browser),
                                Theming/ (light and dark palettes, owner-drawn lists, tabs, preview, menus),
                                Components/DumpTree.cs (the Dump tab as a tree)
AssetStudio.FBXWrapper/         Managed side of FBX export
AssetStudio.FBXNative/          Native FBX library (C++); prebuilt copies are in AssetStudio.GUI/Libraries
AssetStudio.PInvoke/            Native DLL loading
AssetStudio.Tests/              xunit tests
```

The CLI builds into the GUI's output folder (`AssetStudio.GUI/bin/Release/<tfm>/`), so both programs ship side by side.

---

## How loading and export work

```
LoadFiles / LoadFolder (AssetsManager)
  → files loaded in parallel batches (Parallel.For), bundles decompressed
  → ReadAssets: each object read by its Classes/*.cs reader, one object at a time
  → ProcessAssets: links (containers, GameObject trees), one at a time
  → asset list (GUI) or filters (CLI)
  → Studio.ExportAssets: Parallel.ForEach over groups of assets that share a file name;
    the assets of one group export one after another, so names never collide
```

- **Shared streams**: objects of one file read from the same stream. `Object.cs` and `ResourceReader.cs` lock `reader.BaseStream` around every read of shared data, because export runs in parallel (`SharedStreamTests` covers it).
- **Output names**: every exporter gets its path from `ExportPaths.TryReserve` (AssetStudio.Utility), which hands each path out once. Reservations last one export in the GUI and one whole run in the CLI: `Program.Run` resets them once, because the CLI exports each input file on its own. `--overwrite` / "Overwrite existing files" replaces only what an earlier run left. `ExportPaths` counts the skips by reason for the line `ExportPaths.Summary` writes after an export (`ExportPathsTests` covers it).
- **Safe names and folders**: both Exporters name a file with `ExportPaths.FileName` (the `--filename_format` / "File names" setting: Name, `name @PathID` or PathID), which calls `ExportPaths.FixFileName`. It changes only what would fail or leave the folder: characters Windows rejects become `_`, a name longer than 255 with its extension is cut and ends in `~` and a hash of the whole name, and a folder name of only dots and spaces becomes underscores. Container folders (grouping by container) come from `ExportPaths.ContainerFolder`, which cleans each folder name and keeps `..` and rooted containers inside the output folder; `--strip_prefix` takes a start off them (`ExportPaths.StripPrefix`). `TryReserve` refuses a path that is not directly in its folder. Defaults must give the same names as before: a change that renames a file that used to export is a breaking change for scripts that read the output (`ExportNamingTests` covers it).
- **Image alpha**: `ImageExtensions.WriteToStream` keeps the alpha channel unless `dropAlpha` is set. `--drop_alpha` (CLI, `Studio.DropAlpha`) and "Export images without alpha" (GUI, the `dropAlpha` setting) set it for Texture2D and Sprite exports, which are then written as RGB. Model exports (`ModelConverter`) always keep the alpha (`ImageExtensionsTests` covers it).
- **Sprites** (`SpriteHelper.GetImage`): a sprite in a SpriteAtlas is cut from the atlas's render data; when the atlas lacks its entry, its texture or its rect, from the sprite's own. Unity marks unpacked sprites Tight too, so nearly every sprite is cut out by its mesh: the triangles go into one path, filled with the nonzero rule on a mask, and only the pixels outside it are cleared, so the colour under alpha 0 stays for `--drop_alpha`. A sprite with an empty texture rect (diced) is drawn from its mesh instead. ImageSharp.Drawing stays at 1.0.0-beta15 (3.x has a split licence); its non-antialiased fill has quirks on rects that are not whole pixels, which `SpriteHelperTests` pin down.
- **Audio** (`AudioClipConverter`): each conversion makes its own FMOD system and releases it, the sound and the subsound on every path, failures included; at most four run at once, below FMOD's limit of eight systems (the GUI's player keeps one). A clip FMOD cannot decode is exported as its own data under its usual extension, with a warning naming it. `AudioClipConverter.Wav` writes FMOD's samples as a WAV: 8-bit samples made unsigned, floats as 16-bit PCM unless the clip has 32 bits per sample. FMOD's native library is not next to the tests: `AudioClipConverterTests` covers what runs without it.
- **Raw export** (`ExportRawFile`): an object's bytes as `name.dat`, the same with every option. `--raw_resource_data` (CLI, `Studio.RawResourceData`) and "Raw: add resource data" (GUI, the `rawResourceData` setting) also write what a Texture2D, AudioClip or VideoClip keeps in a .resS or .resource file (`RawExport`, AssetStudio.Utility). A file written with a .dat takes its name with another extension (`RawExport.CompanionPath`) and is not reserved in `ExportPaths`: every raw file ends in .dat, so none can have its name. A resource file that cannot be read is a warning, and the .dat is still written (`RawExportTests`). `--raw_byte_array` (CLI, `Studio.RawByteArray`) and "Raw: MonoBehaviour bytes" (GUI, the `rawByteArray` setting) also write a MonoBehaviour's first field as `name.bytes` when it is a byte array (`RawExport.LeadingByteArray`): with a type tree only a vector/array of UInt8 or SInt8 or TypelessData counts; without one, the int after m_Name (`MonoBehaviour.FieldsOffset`) is taken as a length when that many bytes fit in the object. The .dat keeps the array: AssetStudioMod cuts it out, we do not (`RawByteArrayTests`).
- **Sprite alpha textures**: a sprite whose render data (or atlas entry) names an `alphaTexture` (Unity's ETC1 split alpha) takes its alpha from that texture's red channel, as Unity's sprite shader does, before the rect is cut (`SpriteHelper.ApplyAlphaMask`). On by default; `--no_alpha_mask` (CLI) and the `spriteAlphaMask` setting (GUI) turn it off. A sprite without an alpha texture must come out byte-identical either way.
- **Sprite sizes**: a sprite exports as its texture rect, the part Unity kept when it trimmed the transparent border. `--keep_sprite_size` (CLI) and the `keepSpriteSize` setting (GUI), off by default, put it back on a canvas of its own rect at `textureRectOffset`. Pixels are copied onto the canvas, never blended, so the colour under alpha 0 stays for `--drop_alpha`.
- **Normal maps**: `Texture2D.m_LightmapFormat` is Unity's TextureUsageMode; 3 (NormalmapDXT5nm) marks a normal map stored packed, x in alpha (DXT5nm) or red (BC5) and y in green. `--unpack_normal_maps` (CLI) and the `unpackNormalMaps` setting (GUI), off by default, rebuild it for Texture2D export and preview only (`Texture2DExtensions.UnpackNormalMap`: x = red × alpha, as Unity's `UnpackNormalmapRGorAG`, z into blue, alpha 255). Model exports and sprites never unpack; any other texture is the same either way (`NormalMapTests` covers it).
- **Texture2DArray** (`Texture2DArray.cs`): read by version (the layout of AssetStudioMod 188ee08). When that throws or does not end at the object's end and the file has a type tree, it is read again from the type tree (`ReadFromTypeTree`); without one, an end that does not match is a warning and image data past the object's end an error. `m_Format` is a GraphicsFormat in every version, decoded as the TextureFormat of the same layout (`GraphicsFormatExtensions.TryGetTextureFormat`). Each slice is `image_data.Size / m_Depth` bytes (`ResourceReader.Slice`), decoded by `Texture2DConverter`'s size-and-format constructor (`ConvertSliceToImage`) and named by `ExportPaths.SliceFileName` (`name_0`, counted from 0 as Unity counts slices) (`Texture2DArrayTests` covers it).
- **Default type options**: a type added to the default `types` setting goes into the GUI's `Settings.settings` and `Settings.Designer.cs`, the CLI's `App.config` and the ExportOptions types list. `TypeFlags.AddMissingTypes` (GUI `Program.Main`) adds it, set as the defaults set it, to options saved by an earlier version; without that the saved options leave it unparsed and the types list can't turn it on.
- **GUI look**: `Theming/Theme.cs` styles a form and every control in it. Each form calls `Theme.Apply(this)` after `InitializeComponent`, and a new form must too, or it shows the system's grey in dark mode. The `theme` setting holds System, Light or Dark; `Theme.SetMode` restyles every open form. Detail lists are owner-drawn; `ListPainter` draws what owner drawing does not reach (group titles, the space below the rows, the header right of the last column). Column widths and grid rows are scaled to the display's DPI when a form is styled the first time. Export switches belong in the Export options dialog (`ExportOptions.cs`), not in the Options menu.
- **A reader that throws**: `AssetsManager.ReadAssets` catches each object's failure and logs "Unable to load object"; the rest of the file still loads. Readers themselves do not catch: a wrong layout should fail loudly, not produce half an object.
- **Renderers fall back to the type tree** (`Renderer.Read`, through `MeshRenderer.Read` and `SkinnedMeshRenderer.Read`): the field-by-field reader goes first. When it throws, or does not end exactly at the object's end, and the object has a type tree, the object is read again with `TypeTreeHelper.ReadType` and the fields the code uses are taken from that (one Debug line per object). If that read fails too, a warning is logged and the object ends as the first read left it: its exception, or its values. A renderer the reader gets right never takes this path, so the readers read every field to the object's end, unused ones included; a version branch that stops early sends every renderer of that version to the type tree (`RendererTypeTreeTests`).
  - SkinnedMeshRenderer's tail (`m_RootBone`, `m_AABB`, `m_DirtyAABB`) is read for every game, but outside the Genshin group a tail that runs past the object is dropped and the reader goes back to where it started, because only that group read it before: a game's shorter renderer still loads without a type tree.
- **Type tree reads** (`TypeTreeHelper.ReadType`): a field that fails is logged as a warning, set to null, and the fields after it are left out, because the stream is out of step from there.
- **Dump tab**: the text dump is `TypeTreeHelper.ReadTypeString`, and its format must not change; anything new (types, PPtr targets) goes in the tree view only. The tree (`DumpNode` in AssetStudio, `DumpTree` in the GUI) is built from what `ReadType` gives and the type tree's nodes, and makes children only when a node is opened, `DumpNode.PageSize` at a time, so a huge array never fills the TreeView at once (`DumpNodeTests` covers it).
  - `char` takes the size its node gives: one byte (Unity's char; a Font's `m_FontData` is shown as bytes), two for a node without a size (trees built from scripts).
  - A node typed `string` whose first child is a field is a class of that name. One whose only field is a string (Unity 6's PropertyName: `string exposedName` over `string id`) still reads as that string.
  - A vector of a primitive type is read in one go. Its values are boxed as the element reads box them, so JSON and Dump text are the same (`TypeTreeReadTests`).
- **Models** (`Mesh`, `ModelConverter`, `FbxExporterContext`): a model still exports when a part of it cannot be used, and the log names the part.
  - An AnimationClip that fails to convert is left out of the model; the other clips stay.
  - A submesh drawn as lines or points, and a mesh with no index buffer, load without faces there. A submesh's `indexCount` always equals the indices it has in `m_Indices`, and the faces loop never reads past them.
  - A skinned mesh with blend indices and no weight channel (one bone per vertex) gets weight 1 for that bone.
  - A bone with no node in the model gets an empty cluster slot (logged at Debug).
  - `ModelConverter.Options.exportAnimations = false` lists the clips by name and sample rate without converting them; the FBX takes its frame rate from the first clip, so its output does not change. It defaults to true; the CLI and GUI exporters do not pass their `exportAnimations` setting to it yet.
  - `MeshDecodingTests` (Mesh objects written byte by byte) and `ModelConverterTests` (hand-made GameObjects) cover these.
- **Zip and APK files**: an entry loads as a file at `<zip's folder>/<zip name>/<entry path>` would. Resource files (.resS, .resource) in a zip stay open in `resourceFileReaders`, an entry's externals are not looked for on disk, and split files (`x.split0`, `x.split1`...) are joined in any folder of the zip (`ZipLoadingTests`). WebGL data files (`UnityWebData1.0`, also gzip or brotli) load the same way (`WebFileTests`).
- **Sprite atlases**: after loading, each SpriteAtlas points the sprites it packs at itself when a sprite names no atlas, a variant, or an atlas that is not loaded (`AssetsManager.LinkPackedSprites`).

---

## Critical concepts

### Unity version

`reader.version` is an `int[]`. 6000.0.58f2 is `[6000, 0, 58, 2]`: the last number is the one after the letter, and the letter itself is in `SerializedFile.buildType`.

```csharp
if (version[0] > 2020 || (version[0] == 2020 && version[1] >= 2)) // 2020.2 and up
```

Unity 6 is `version[0] >= 6000`; 2023 is the year before it.

**Stripped versions**: some games write `0.0.0` in their headers (Marvel Snap does). The user then gives the version: `--unity_version` in the CLI, `AssetsManager.SpecifyUnityVersion`. In the GUI, `AssetsManager.OnVersionPrompt` opens a dialog once, and the answer applies to the rest of the batch.

### Texture formats

`TextureFormat` uses Unity's numbers. Read it through `Texture2D.ReadTextureFormat(value, version, game)`, never with a raw cast. miHoYo games (`GameType.IsMhyGroup()`) and files from before Unity 2019 write an R16 variant at 66 and every later format one higher; the method maps those back.

### Type trees and `[SerializeReference]`

- When a file has type trees, `TypeTreeHelper` reads any object through them. That is how MonoBehaviours become JSON and Dump text.
- A file without type trees (common in IL2CPP games) needs dummy DLLs: `--dummy_dlls` in the CLI, or the "Select Assembly Folder" dialog in the GUI. `MonoBehaviourConverter` then builds the tree from the script class.
- A MonoBehaviour's `references` block (`ManagedReferencesRegistry`) is read as UnityPy reads it. Each entry's `data` is laid out by the reference type it names in the file's `m_RefTypes`. Registry version 1 is written in version 2's shape.

### Shaders

`Shader.cs` parses Unity 6 shaders fully. `ShaderConverter` writes ShaderLab text:
- Player builds from 2021.3.10 / 2022.1.13 keep their programs in `m_PlayerSubPrograms` (indexed by hardware tier). Each sub program's blob holds code entries and separate parameter entries (`m_ParameterBlobIndices`).
- An entry is read only through the index that names it.
- Each sub program starts with a parameter listing (`ConstBuffer`, `Vector 1248 [unity_MatrixVP]`, `BindCB`, `SetTexture`...) built from its parameter entry and `m_CommonParameters`.
- No native shader call without a checked DXBC container. The HLSL decompiler and d3dcompiler's disassembler trust the sizes and offsets in the bytes they get, and a crash in them ends the process (exit code 139) instead of throwing. `DxbcContainer.Find` finds the container (after Unity's header, or by its magic) and checks it; only its own bytes are passed on, and a program that fails the check is written as `// DXBC program not decoded: <reason>`. Give a native call a pinned address (`fixed`): `span.GetPinnableReference()` passed where an `IntPtr` is expected compiles, but passes the first byte's value as the address.
- The details and the checks behind them are in UNITY_6000_FIXES.md.

### Games

`GameType` (in `GameManager.cs`) lists the supported games: `Normal` for an ordinary Unity game, plus the GI/SR/ZZZ/BH3 families and their betas, UnityCN games (with a key index) and others. `--game` is required in the CLI, and `--help` lists the values.

---

## Logging

- Call `Logger.Verbose`, `Debug`, `Info`, `Warning` or `Error` with one message string. There is no format-string overload; use interpolation. `Logger.Error(message, exception)` adds the exception.
- `Logger.Flags` picks which levels are shown. Each level is checked on its own; the flags never change which code runs.
- **CLI**: `--logger_flags Warning,Error` (values joined with `,` or `|`, or given separately). The default is Debug, Info, Warning and Error. `--silent` hides everything.
- **GUI**: the **Debug** menu has **Logged events** and **Enable file logging**.
- **File log**: `log.txt` next to the exe; the previous run's is kept as `log_prev.txt`. On by default in the GUI. In the CLI, only when the app setting `enableFileLogging` is set.

---

## CLI behaviour worth knowing

- Exit code **1** for:
  - a bad argument, an unknown game or key index;
  - a `--types` value that is not a class type (it used to export everything);
  - a missing input path, or one that holds no files;
  - an unexpected exception.

  Otherwise **0**, even if single assets failed to export: those are logged as errors.
- `--names` and `--containers` take several values. Each is a case-insensitive regex, or the path of a file with one regex per line. `--exclude_names` and `--exclude_containers` take the same and leave out any asset that matches one of them. `--path_ids` keeps only the given PathIDs, matched exactly. All of them live in `AssetFilter` (CLI `Studio.cs`); the AssetMap options (`--map_op`) still use only `--types`, `--names` and `--containers`.
- Whether a type is exported at all follows its own export setting (`ClassIDType.X.CanExport()`) in `Studio.ProcessAssetData`, as in the GUI. Fonts used to follow GameObject's setting, so `--types Font` exported nothing.
- `--extract` only unpacks bundles (`Studio.ExtractFolder` / `ExtractFile`) into `<file>_unpacked` folders, as the GUI's Extract menu does. `--max_export_tasks` sets the parallel export count (0: one per CPU core); the GUI has it as "Export tasks".
- `--export_type JSON` writes the type-tree JSON (the same as `Convert` for a MonoBehaviour), and `Dump` writes the type-tree text.
- `--export_type DumpJSON` (GUI: Export → Dump (JSON)) writes every type's type-tree fields as JSON through `DumpJson.Serialize` (AssetStudio), serialized as a MonoBehaviour's JSON is; a MonoBehaviour goes through `ExportMonoBehaviour`, so its file is the Convert export's. An object without a type tree falls back to the `JSON` export's reflection JSON. Add new `ExportType` values at the end of the enum, and never change what an existing export type writes: scripts depend on the files.

---

## Development guidelines

- **Version checks**: compare the full version, as above. Before you change a reader, find the Unity version where the field appeared, in a type-tree dump or AssetRipper / UnityPy.
- **Unity 6 changes**: get the layout from real data, not from a guess. The type tree of a file that has one is the ground truth. UNITY_6000_FIXES.md shows how each Unity 6 change was confirmed.
- **Threading**: anything an export reads from a shared stream must hold the stream's lock. Keep readers free of shared state.
- **Tests**: add a test for each fix in `AssetStudio.Tests`. Readers and converters are tested on hand-built streams and type trees (see `TypeTreeReferencesTests`, `ShaderConverterTests`, `TextureFormatTests`, `CommandLineTests`).
- **Test against a game** when you have one. Copy its files out first: loading a folder can write merged split files next to the input.

---

## Build, test, release

```powershell
dotnet build AssetStudio.sln -c Release
dotnet test AssetStudio.Tests/AssetStudio.Tests.csproj -c Release
```

- CI (`.github/workflows/build.yml`) builds both frameworks and runs the tests on every pull request, and on every push to main that changes more than Markdown files.
- To release: bump `VERSION`, commit, then push a tag `vX.Y.Z` equal to it. `.github/workflows/release.yml` checks the tag against VERSION, builds and signs AssetStudio's own binaries (Azure Artifact Signing, publisher DOTGG PTY LTD), checks every signature, and publishes two zips. The details, including what signing needs, are in RELEASE.md.

---

## Troubleshooting

- **"Unable to read beyond the end of the stream"** or **"String length ... exceeds"**: a reader expects fields the file does not have (or misses some it has) for that Unity version. Compare with the class's type tree. With a stripped version, check first that the right `--unity_version` was given.
- **A field read as null in JSON, with a warning naming it**: `TypeTreeHelper` lost its place at that field. Look at its node type in the type tree.
- **Wrong or swapped texture colours**: check the format through `ReadTextureFormat`, and for Switch games the deswizzle.
- **Corrupt files in a parallel export**: look for a shared stream read without the lock, or two assets writing the same path.

---

## References

- [AssetRipper](https://github.com/AssetRipper/AssetRipper) and [UnityPy](https://github.com/K0lb3/UnityPy): the two best references for formats.
- [Perfare/AssetStudio](https://github.com/Perfare/AssetStudio) and [RazTools/Studio](https://github.com/RazTools/Studio): where this fork comes from.
