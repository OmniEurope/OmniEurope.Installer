<!-- SPDX-License-Identifier: EUPL-1.2 -->
# Publishing to NuGet.org

Two packages are published together, with the same version (`Version` in `src/Directory.Build.props`):

| Package | Content |
|---|---|
| `LyraEuropa.Installer` | The library (`lib/net10.0` and `lib/net11.0`, runs on Windows and Linux; only the `msi.dll` path needs Windows, elsewhere a managed writer builds the MSI): MSI tables, `msi.dll` calls, cabinet writer, setup payload. |
| `LyraEuropa.Installer.Tool` | The `lyra-installer` .NET tool (net10.0 and net11.0, runs on Windows and Linux), with the setup host (`LyraEuropa.Installer.Setup.exe`, .NET Framework 4.7.2, runs on Windows only) bundled next to `lyra-installer.dll`; the MSI and the setup it builds install on Windows only. |

Each package comes with its `.snupkg` symbol package. Nothing is published from a developer machine: the publication
is the `Publish NuGet` workflow (`.github/workflows/publish-nuget.yml`), run when a GitHub Release is published. It
signs in to NuGet.org with trusted publishing (a short-lived key issued through GitHub's OpenID Connect token), so
no API key is stored anywhere.

## Prerequisites (once)

1. **GitHub environment `release`** in the repository settings (Settings, Environments). Add its protection rules
   (for example required reviewers); the publish job waits for them.
2. **Secret `NUGET_USER`**: the nuget.org account name (the profile name, not an email address) that owns the
   packages. Store it as a secret of the `release` environment (or of the repository).
3. **Trusted publishing policy** on <https://www.nuget.org/account/trustedpublishing>, with:
   - repository owner and name: `LyraEuropa` and `LyraEuropa.Installer`;
   - workflow file: `publish-nuget.yml`;
   - environment: `release`.

## Steps

1. Set the new `Version` in `src/Directory.Build.props` and move the changelog entries under it in `CHANGELOG.md`.
2. Push `main` (merge `develop` into it) and wait for the `CI` workflow to be green on that commit: it builds, runs
   the tests, packs both packages, checks their content (`.github/scripts/test-packages.ps1`), installs each variant of
   the tool from the packed files and builds an MSI and a setup with it on .NET 10 and .NET 11
   (`.github/scripts/test-tool.ps1`), and uploads the packages as the `nuget-package` artifact.
3. Create a GitHub Release whose tag is the version without prefix (for example `1.0.0`), targeting `main`, and
   publish it.
4. Follow the `Publish NuGet` run. It refuses a tag that is not a bare version and a release commit that is not on
   `main` (these two checks were added after `1.0.0` was published and first run on the next release), finds the
   successful CI run of the release commit, downloads the exact
   packages that run built, checks again that their version equals the tag, then pushes each package with
   `--skip-duplicate` (pushing a version that already exists is ignored, not an error).
5. Check <https://www.nuget.org/packages/LyraEuropa.Installer> and
   <https://www.nuget.org/packages/LyraEuropa.Installer.Tool>; a new package can take several minutes to be listed
   and validated.

A version published to nuget.org can be unlisted but never replaced: fix forward with a new version.

## Checking the packages locally

```powershell
dotnet build LyraEuropa.Installer.slnx -c Release
dotnet pack src/LyraEuropa.Installer/LyraEuropa.Installer.csproj -c Release --no-build -o artifacts/packages
dotnet pack src/LyraEuropa.Installer.Tool/LyraEuropa.Installer.Tool.csproj -c Release --no-build -o artifacts/packages
./.github/scripts/test-packages.ps1 -PackageDirectory artifacts/packages -ExpectedVersion 1.1.0
./.github/scripts/test-tool.ps1 -PackageDirectory artifacts/packages -Framework net10.0 -Definition tests/LyraEuropa.Installer.Tests/Samples/product.json
```
