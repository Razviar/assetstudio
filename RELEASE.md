# Release Instructions

## How to Create a New Release

This repository uses GitHub Actions to automatically build and publish releases.

The version lives in one place: the `VERSION` file at the repo root. `Directory.Build.props` reads it and stamps every assembly with it, so `AssetStudio.CLI.exe --version`, the GUI window title and the file properties of the DLLs all show it. Do not set `Version`, `AssemblyVersion` or `FileVersion` in a `.csproj`: a value there would win over `Directory.Build.props`.

### Steps:

1. **Update the VERSION file** with the new version, plain `X.Y.Z` (no leading `v`, no suffix such as `-beta`, because it also becomes the assembly version):

   ```bash
   echo "X.Y.Z" > VERSION
   ```

2. **Commit your changes**, VERSION included:

   ```bash
   git add VERSION
   git commit -m "Release vX.Y.Z"
   ```

3. **Create and push a version tag**. The tag must be `v` plus exactly what is in `VERSION`:

   ```bash
   git tag vX.Y.Z
   git push origin main
   git push origin vX.Y.Z
   ```

4. **Automated build will trigger**:

   - GitHub Actions first checks that the tag equals `VERSION`; if they differ (tag `v2.4.2` while `VERSION` says `2.4.1`) the job fails and nothing is built or published
   - Builds the CLI and the GUI for `net8.0-windows` and `net10.0-windows`
   - Signs AssetStudio's own executables and DLLs, then checks every signature (see [Code signing](#code-signing)); a failed signing stops the release
   - Creates two ZIP files, each holding both `AssetStudio.GUI.exe` and `AssetStudio.CLI.exe`:
     - `AssetStudio-net10.0-win.zip` (recommended)
     - `AssetStudio-net8.0-win.zip` (kept for people who only have the .NET 8 runtime)
   - Publishes them as a GitHub Release, with generated notes plus the text in `.github/workflows/release.yml`

5. **Release will appear** at: `https://github.com/Razviar/assetstudio/releases`

### If the tag check fails

Nothing was published. Fix `VERSION`, commit it, then move the tag:

```bash
git tag -d vX.Y.Z
git push origin --delete vX.Y.Z
git tag vX.Y.Z
git push origin main
git push origin vX.Y.Z
```

### Code signing

The release job signs this repo's own binaries in both packages: `AssetStudio*.exe` and `AssetStudio*.dll` at the package root, and `x64`/`x86\AssetStudio.FBXNative.dll`. Third-party DLLs (OpenTK, Mono.Cecil, fmod, acl, HLSLDecompiler, Texture2DDecoder and the rest) are shipped as they come.

- Signing uses Azure Artifact Signing: the same account and certificate profile as DOTGG's other Windows apps. The account is `dotgg-signing` at `https://neu.codesigning.azure.net/`, the profile `dotgg-public`, and the publisher shown is DOTGG PTY LTD. Each signature is SHA-256 and timestamped, so it stays valid after the certificate expires.
- The job signs in to Azure with GitHub OIDC, so no secret is stored in the repo. It needs:
  - an Entra app registration with a federated credential for subject `repo:Razviar/assetstudio:environment:release`, holding the role *Artifact Signing Certificate Profile Signer* on the `dotgg-public` profile;
  - the GitHub environment `release`, limited to tags `v*.*.*`;
  - the repo variables `AZURE_SIGNING_CLIENT_ID` (that app's client ID) and `AZURE_TENANT_ID`.
- If the variables are missing, the job stops at its first step with "Code signing is not set up", and nothing is built or published. After any failed release, fix the cause and move the tag as described in [If the tag check fails](#if-the-tag-check-fails).
- To check a download, run `Get-AuthenticodeSignature .\AssetStudio.GUI.exe` in PowerShell. It should say `Valid`, signed by `CN=DOTGG PTY LTD`.
- A manual release (below) is not signed.

### Version Numbering

Follow [Semantic Versioning](https://semver.org/):

- **Major** (2.x.x): Breaking changes
- **Minor** (x.1.x): New features, backward compatible
- **Patch** (x.x.1): Bug fixes

Examples:

- `v2.0.0` - Initial release with Unity 6 support + .NET 10
- `v2.1.0` - Add new export features
- `v2.0.1` - Fix texture decoding bug

### Manual Release (if needed)

If you need to create a release manually:

1. Build the solution:

   ```powershell
   dotnet build AssetStudio.sln -c Release
   ```

2. Package the files: zip the entire `AssetStudio.GUI/bin/Release/net10.0-windows/` folder, without the `.pdb` files. It holds both `AssetStudio.GUI.exe` and `AssetStudio.CLI.exe` (the CLI builds into the GUI's `bin` folder). Do the same with `net8.0-windows` for the .NET 8 package.

3. Create release on GitHub with the ZIP files attached, named like the workflow names them: `AssetStudio-net10.0-win.zip` and `AssetStudio-net8.0-win.zip`
