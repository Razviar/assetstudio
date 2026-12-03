# Unity 2023.2 - 6000.3 parsing and Nintendo Switch texture fixes

This file describes what the code on branch `fix/unity6-parsing` does. An earlier version of it described a
`version[0] < 6000` gate in `SerializedPass` that was never in the code and blamed Unity 6 for removing fields
that were already gone in 2023.1; the type-tree dumps do not support either claim.

The field order was taken from Unity's own type-tree dumps (23 versions, 2022.3.0f1 to 6000.5.0f1; MeshRenderer,
SkinnedMeshRenderer, Shader and Texture2D were compared), the code style and the Switch swizzle from AssetStudioMod
(aelurum, MIT) and, for the swizzle, nesrak1's AssetsTools.NET (MIT).

## Renderer (`AssetStudio/Classes/Renderer.cs`)

The Renderer layout grew four times between 2023.2 and 6000.3. Without the new fields every Renderer from 2023.3 on
(that is all of Unity 6) was read at the wrong offset from the flag bytes on, so the materials, the static batch info
and everything after them were garbage. (The two bytes added in 2023.2 take the place of what used to be alignment
padding, so a reader without them was still in step on 2023.2.)

| Added in (first dump that has it) | Field(s), in file order | Where |
| --- | --- | --- |
| 2023.2.0b1 | `m_RayTracingAccelStructBuildFlagsOverride`, `m_RayTracingAccelStructBuildFlags` (1 byte each) | after `m_RayTraceProcedural` |
| 2023.3.0b1 | `m_SmallMeshCulling` (1 byte) | after the two bytes above, before the alignment |
| 6000.2.0f1 | `m_ForceMeshLod` (SInt16, aligned), `m_MeshLodSelectionBias` (float) | right after that alignment |
| 6000.3.0f1 | `m_MaskInteraction` (int) | after `m_SortingOrder`, at the end of the base class |

The gates compare `version[0]` and `version[1]` (2023.2, 2023.3, 6000.2, 6000.3), so an alpha build of one of these
minors (2023.2.0a6, 2023.3.0a3, 6000.2.0a1, 6000.3.0a2) still has the older layout and is not handled.

`SkinnedMeshRenderer.cs` and `MeshRenderer.cs` were compared with the dumps and needed no change: their own fields do
not differ between 2022.3 and 6000.5. `MeshRenderer` leaves its last field `m_EnlightenVertexStream` unread, as before.

## Shader (`AssetStudio/Classes/Shader.cs`)

* `SerializedPass`: `m_EditorDataHash`, `m_Platforms` (and the keyword masks older versions have there) are read only
  for 2020.2 <= version < 2023.1. The dumps show them in 2022.3.76f1 and gone in 2023.1.0f1.
* The early exit for `version[0] >= 6000` (read the rest of the object and return, so no Shader was ever parsed on
  Unity 6) is deleted; a Unity 6 Shader is parsed like any other.
* Two more gates stopped at 2022 although the dumps have the fields in every version up to 6000.5.0f1: in
  `SerializedProgram` `m_PlayerSubPrograms` and `m_ParameterBlobIndices`, and in `Shader` `stageCounts`. Both now
  also apply to 2023.1 and up.
* A Unity 6 Shader ends with `GUID m_AssetGUID` (16 bytes, since 6000.0.0f1) and, since 6000.3.0f1,
  `SInt64 m_AssetLocalIdentifierInFile` (8 bytes). They are not read, and nothing follows them, so skipping them
  costs nothing; a comment marks the place.

## Texture2D (`AssetStudio/Classes/Texture2D.cs`)

* `m_PlatformBlob` is a public field now (it was a local variable that was thrown away). It is what tells a Switch
  texture how it is swizzled.
* When `m_PlatformBlob`'s length is larger than the bytes left in the object, the reader still rewinds 4 bytes as
  before, and now logs `Logger.Warning` with the texture's name and both numbers.
* `TextureFormat` gets `RG16_SIGNED = 76` to `RGBA64_SIGNED = 82` (UnityPy's names and values). In this enum `R16_Alt`
  sits at 66, so every later name is one higher than in Unity (`RGBA64` is 75 here and 74 in Unity). Unity's
  `R8_SIGNED` is 75, the value this enum already gives `RGBA64`, so it is left out. The enum is not renumbered here,
  see the last section.

## Switch textures

`AssetStudio.Utility/Texture2DSwitchDeswizzler.cs` is a port of AssetStudioMod's class (header credits it, aelurum and
nesrak1). A Switch (Tegra X1) texture is stored in block-linear order: 16-byte units, a GOB is 4 x 8 units, and
`gobsPerBlock` GOBs on top of each other make a block. `Unswizzle(data, textureSize, blockSize, gobsPerBlock)` works on
the first mip level in place, for the padded size (width up to a multiple of `blockWidth * 4`, height up to a multiple
of `blockHeight * 8 * gobsPerBlock`), then crops the rows to the real width in the compressed domain, so the result is
a plain texture of the format. It returns false (and logs a warning, data untouched) when the data is shorter than the
padded size or an argument is not valid. `TryGetTextureFormatBlockSize` is AssetStudioMod's table of how many pixels fit
16 bytes per format.

`Texture2DConverter.cs` uses it only when `platform == BuildTarget.Switch` and `m_PlatformBlob` has at least 12 bytes:

* `gobsPerBlock = 1 << BitConverter.ToInt32(m_PlatformBlob, 8)`; a value outside 0..8 is refused with a warning.
* `RGB24` and `BGR24` on Switch are really `RGBA32` and `BGRA32` (as in AssetStudioMod) and are decoded as such.
* A format without a known layout is decoded as it was before, with a warning.
* `DecodeTexture2D` returns false when the data cannot be deswizzled.

Every other texture takes exactly the old path.

## Sprites (`AssetStudio.Utility/SpriteHelper.cs`)

The sprite's texture rect x and y are clamped to 0 (a negative origin put the crop rectangle outside the image), and a
rect that is empty after clamping to the texture is reported with `Logger.Warning` (sprite and texture name) and
`GetImage` returns null, as it already did when the sprite's texture is missing. All three callers
(`AssetStudio.CLI/Exporter.cs`, `AssetStudio.GUI/Exporter.cs`, `AssetStudio.GUI/MainForm.cs`) check for null.

## Tests (`AssetStudio.Tests`)

The project references `AssetStudio.Utility` now. `SwitchDeswizzleTests.cs` has its own port of UnityPy's
`swizzle()` (the encoder, written from UnityPy's bit formula and not from the deswizzler under test), swizzles
deterministic images in 13 formats (Alpha8, ARGB4444, RGBA32, RGB565, R8, DXT1, DXT5, BC4, BC7 and four ASTC block
sizes) at 8 sizes, including sizes that are not a multiple of the block, with 1, 2, 4, 8 and 16 GOBs per block, and
requires `Unswizzle` to return the original bytes. Further tests: the swizzle does move the data, short data fails and
leaves the buffer alone, an unknown format is reported, and `Texture2DConverter` end to end (Switch RGBA32 with
cropping, Switch RGB24 as RGBA32, data too short returns false, a non-Switch texture, a Switch texture without a blob
and one with a short blob all decode as before).

## How it was checked

* Build and tests: `dotnet build AssetStudio.sln -c Release` 0 errors, no new CS warning;
  `dotnet test AssetStudio.Tests/AssetStudio.Tests.csproj -c Release` 555 passed (with main merged in).
* Renderer, against the type trees inside a 6000.0.58f2 game's bundles (2174 renderers: 2168 `MeshRenderer`, 6
  `SkinnedMeshRenderer`): before this branch the material count was wrong for all 2168 `MeshRenderer`s and the 6
  `SkinnedMeshRenderer`s did not load at all ("Unable to load object"); now the material count is right for 2174 of
  2174 and `m_Mesh` for 6 of 6. Material PPtrs, `m_StaticBatchInfo`, `m_AdditionalVertexStreams` and the end of every
  `MeshRenderer` (12 bytes before the end of the object, the unread `m_EnlightenVertexStream`) match too.
* Shader, same data (108 Shader objects): name, sub shader, pass, sub program and property counts, the length of
  `compressedBlob` and `platforms` match the type tree for 108 of 108, and every parse ends exactly 16 bytes before
  the end of the object (the unread GUID).
* Export with the CLI, same data: Shaders went from 108 errors (`Value cannot be null (Parameter 'bytes')`) and nothing
  written to 41 `.shader` files (49 different shader names in 108 objects; the same name in several bundles is
  written once) and 8 errors, see below.
  Texture2D and Sprite from the 120 `cdn` bundles gave 693 PNG files and no error, each byte-identical to the same
  export made with the code from before this branch. Texture2D, Sprite, MonoBehaviour, TextAsset and AudioClip from
  the 408 `top` bundles: 32233 files from both main and this branch, the same contents in the same folders, and 0 errors
  instead of main's 6 (the `SkinnedMeshRenderer`s). Unnamed objects are numbered in load order (`MonoBehaviour#N`), so
  with 6 more objects loaded, some of those numbers move up by 6.
* Not checked on real data: Switch textures. The sample games are all StandaloneWindows64, so the deswizzler is covered
  by the round-trip tests only.

## Shader export (`AssetStudio.Utility/ShaderConverter.cs`, branch `fix/player-shader-programs`)

The Shader object parsed, but writing it as text failed for 8 of the 49 shader names in the sample, and the 41 files
that were written had no `Program` sections.

* The blob of sub programs is no longer read as a list of programs. Since 2021.3.10 / 2022.1.13 a player build keeps
  two kinds of entries in it: code entries, named by `m_PlayerSubPrograms[tier][i].m_BlobIndex`, and parameter
  entries (constant buffers and bindings), named by `m_ParameterBlobIndices[tier][i]`. A parameter entry starts with
  the same version number as a program, then its constant buffer count, which read as a program type is GLLegacy to
  GLCore41 for counts 1 to 7, then `$Globals` and its size where keywords were expected. Those were the "GL sub
  programs" of the 8 errors; the sample has only D3D11 programs. An entry is now read when a sub program names it,
  from its own segment and within its own offset and length, so a bad length cannot run on into the next entry.
* Programs in `m_PlayerSubPrograms` are written as `Program "vp" { SubProgram "d3d11 " { Keywords { ... } "code" } }`,
  the same as `m_SubPrograms`. The outer list is the hardware tier (Unity's UnityDataTools reads it so); `hw_tierNN`
  is written only when more than one tier has programs. The sample fills tier 3 of 4.
* A sub program that cannot be read (a length that does not fit its entry, an index outside the blob) is written as
  a `// sub program N could not be read: ...` comment and logged with `Logger.Warning`; the rest of the shader is
  written.
* A platform the converter has no program types for (NaCl, Flash, PSM or a number past PS5NGGC) made the platform
  lookup throw `NotSupportedException` and failed the shader; it is now skipped.
* Floats are written with the invariant culture: property ranges and defaults, `Offset` and the stencil values. The CLI
  and the GUI set en-US at startup, so their files already had dots; any other host on a culture with a decimal comma
  got `Range(0,002, 0,05)`. `Int` properties (2021.1 and up) are written as `Integer`; they threw
  `ArgumentOutOfRangeException` and failed the shader.
* `ShaderProgram` takes the decompressed segments (`byte[][]`) and reads entries on request (`GetSubProgram`,
  `ExportSubProgram`); its `m_SubPrograms` array and `Read` are gone. Nothing else in the solution used them.

Checked on the 408 `top` bundles of the 6000.0.58f2 sample (108 Shader objects, 49 names), CLI `--types Shader`:

* Before: 41 files, 8 errors. Now: 49 files, 0 errors, 0 warnings, 230 `Program` blocks with 28434 sub programs, none
  unreadable, every one decompiled by HLSLDecompiler. 37 s; the largest file (`SecondDinner/UberFX`, 20832 programs)
  is 66 MB.
* With the `Program` blocks taken out, the 41 files written before are identical to the files from main.
* Before the change, the layout was checked on the same data with a separate reader (Python, UnityPy for the type
  tree): every entry is named by a code index or a parameter index, never both and never neither, and all 28427 code
  entries and 2804 parameter entries parse to the exact end of their entry. A code entry is version, program type,
  4 stats, keywords, code (aligned), source map and bind channels; a parameter entry is version, constant buffers
  (name, size, parameters, structs) and the other bindings.
* `ShaderConverterTests` (12 tests): player programs with parameter entries between them, several tiers, entries in
  later segments, two platforms with their own blobs, an unknown platform, an unreadable entry and an index outside the
  blob, a code length past the end of its entry, the `m_SubPrograms` path with tiers and local keywords, numbers under
  de-DE, uk-UA and en-US, and an `Int` property. 10 of them fail on main; the other two (the `m_SubPrograms` path,
  en-US) pass on both.

Not written: the parameter entries and `m_CommonParameters`, that is the names of the constant buffers and their
fields and the texture and buffer bindings. Nearly all DX11 code in the sample carries no reflection data (18 of the
71803 constant buffers in the decompiled code have a name), so the code names its constant buffers `cb0`, `cb1`, ...
and their fields by register. The GUI's preview converts on the UI
thread, so previewing a shader with thousands of programs takes as long as exporting it.

## Not done, known limits

* The 8 Shader errors and the missing `Program` sections described here before are fixed on branch
  `fix/player-shader-programs`, see "Shader export" below. What is still not written: the parameter entries.
* `R16_Alt` shifts `ASTC_HDR_*`, `RG32`, `RGB48` and `RGBA64` one up against Unity, so those formats are decoded as
  the neighbouring format; fixing it means renumbering the enum and checking every user of those values.
* UnityPy only deswizzles with more than one GOB per block; this port, like AssetStudioMod, also accepts 1.
