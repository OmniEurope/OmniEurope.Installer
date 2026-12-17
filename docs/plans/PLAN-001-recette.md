<!-- SPDX-License-Identifier: EUPL-1.2 -->
# PLAN-001: Acceptance list

> Status: **open** (created 2026-12-03). Every requested item that is not finished, with its state: `[ ]` to do,
> `[~]` in progress, `[x]` done with its proof on the line, `[!]` blocked with the reason, `[?]` waiting for an owner decision
> (options and recommendation on the line). A done item keeps its proof until the owner closes it. Reserved number: this file is always
> PLAN-001; the former initial-scope plan is now [PLAN-004](PLAN-004-initial-scope.md).

## Acceptance

### Review of 2026-12-03 (changes since `fe8ccee`)

- [x] R-01 The setup host checks the extracted MSI before closing the running application. Proof: commit `516b682`,
  `SetupSession.Run`; host build 0 warning.
- [x] R-02 Windows device names with superscript digits (`COM¹`, `LPT³`) are refused as file names. Proof: commit
  `516b682`, `MsiPackageBuilderTests` (33/33 in the targeted run, net11.0).
- [x] R-03 Work-folder cleanup failures are traced instead of swallowed (setup host and test helper). Proof: commit
  `516b682`; the repository rule check reports no empty catch.
- [x] R-04 The repository scan helper of the guard tests follows model version 3 (pipeline work directories skipped).
  Proof: commit `516b682`, `RepositoryScanTests`.
- [x] R-05 Every wizard page renders without truncated text in French and English. Proof: 2026-12-03, a sample setup
  built from `tests/OmniEurope.Installer.Tests/Samples/product.json` with `/render-pages`, 14 pages (7 per language)
  read one by one. High contrast not covered.
- [x] R-06 The changelog marks the `OESETUP2` payload format as breaking and lists additions under `Added`.
  Proof: `CHANGELOG.md` [Unreleased].
- [x] R-07 PLAN-002 lot 3 (integration scenarios, standard user included) proven. Proof: CI run 44111634720 on
  `c7d3f56`, `integration.trx: 9 executed, 9 passed, 0 failed`.
- [x] R-08 A recorded or chosen install folder that resolves to a drive or share root (`C:\.`, `C:\`) is refused, in
  the wizard too. Proof: merge `a577191`; `An_install_folder_must_resolve_below_a_drive_or_share_root` fails 7 of 12
  cases without the fix, passes with it.
- [x] R-09 The setup builder refuses a `--host` that does not read the current payload format. Proof: merge `a577191`;
  `A_host_that_does_not_read_the_current_payload_format_is_refused_without_writing_output` fails without the check.
- [x] R-10 Published file and folder names outside Windows-1252 are refused instead of stored as U+007F. Proof: merge
  `cc4efea`; `A_published_file_or_folder_named_outside_the_msi_code_page_is_refused` fails 2 of 2 without the check.
- [x] R-11 Tests that fail without the host hardenings: Explorer by full path, `SetDefaultDllDirectories`, the
  widened `1603` failure filter, the remaining Windows-1252 and install-folder cases. Proof: merges `cc4efea` and
  `c6c5a2c`; `NativeSearchPathTests` fails without the `SetDefaultDllDirectories` call; unit suite 206/206 on .NET 11
  and .NET 10.

### Release tags (request of 2026-11-19, relayed 2026-12-05)

- [x] R-23 Every published version carries a tag, named after the version without prefix, on the published commit of
  `main`. Proof, 2026-12-05: nuget.org lists only `1.0.0` for both packages; the publish run that pushed them ran on
  `a99e56e` (success); `git ls-remote --tags origin` lists `refs/tags/1.0.0` at `a99e56e`, the tip of `origin/main`;
  `publish-nuget.yml` starts from a GitHub release (which creates the tag), refuses a tag that is not a bare version
  and a release commit that is not on `main`. No tag was missing, none was added.

### Decisions for the owner

- [?] R-12 Version after the `OESETUP2` break (1.0.0 is published). Options: (a) next version 2.0.0; (b) keep reading
  `OESETUP1` in `SetupPayload.Read` and the host, stay on 1.x; (c) 1.1.0 with the break documented (not SemVer).
  Recommended: (a).
- [?] R-13 Default language of a first `/quiet` install, changed from a fixed French to the Windows display language.
  Options: (a) keep the Windows display language; (b) back to French; (c) require `/lang` in quiet mode.
  Recommended: (a), documented in the README.
- [?] R-14 The CI installs a second SDK (`dotnet-version: 10.0.x`) to run the .NET 10 tests, which the one-SDK-floor
  rule flags. Options: (a) record a justified exception for this line; (b) install only the .NET 10 runtime with the
  official install script; (c) stop running the .NET 10 tests in CI. Recommended: (b).

### Blocked on an environment or another repository

- [!] R-15 ICE validation of a produced MSI (PLAN-004 lot 1): the Windows SDK MSI tools are not installed here (checked again 2026-12-05).
  Options: (a) install the Windows SDK MSI tools on this machine; (b) run ICE validation in the CI job if its image
  carries them.
- [!] R-16 A complete interactive run of the wizard (PLAN-004 lot 3), the log viewer started without the setup's
  rights, Enter and Escape, real high contrast and the elevated (UAC) path: needs a person at the desktop or a
  disposable machine; no automation drives the desktop here.
- [!] R-17 Group Policy deployment on a test machine (PLAN-002 lot 4, PLAN-004 lot 4): no test machine in a domain.
- [!] R-18 Standard-user scenario on a client edition of Windows (PLAN-003): only the server CI image ran it.
- [!] R-19 The first application's upgrade check with its own build, and its definition moved to the installation
  hive (PLAN-004 lot 4, PLAN-002 lot 4): work in that application's repository.
- [!] R-20 Automatic update (PLAN-004 lot 5): needs a publication place for the signed manifest and the MSI.
- [!] R-21 Adoption by the other desktop applications (PLAN-004 lot 6): work in their repositories.
- [!] R-22 Code signing (PLAN-004 lot 7): deferred until a certificate is wanted.

### Request of 2026-12-16

- [~] R-23 Build the MSI on Linux (owner request 2026-12-16): today the MSI is written through msi.dll (Windows only, SupportedOSPlatform windows), so the installers of the desktop applications can only be produced on a Windows agent. Write the MSI database in managed .NET (compound file + MSI tables, no msi.dll) so oe-installer msi runs on Linux, with byte-level validation against the msi.dll output (msiinfo/msitools or Windows validation) and an install test on Windows.
  Step 1 done (2026-12-16, wt/nx1i): the compound file container (`Compound/CompoundFileWriter`, MS-CFB v3: mini stream, FAT, DIFAT chain, red-black directory), managed, validated three ways: a strict independent reader (`CompoundFileReader`) on Linux Docker (139 passed, 0 failed) and Windows (230/230); Windows ole32 `StgOpenStorageEx` reads back the root class, the directory enumeration and every stream byte for byte, including a 9 MiB stream that needs a DIFAT sector (`CompoundFileWindowsTests`); a mutation of the tree colouring is caught by the reader. Step 2 done: the product definition validation follows the Windows name and path rules on every platform (red/green below under D16-27 follow-up). Step 3 done (2026-12-17, wt/pi01): the MSI database image itself, managed (`Database/ManagedMsiDatabase`: string pool, `_Tables`/`_Columns`, column-major table streams ordered by primary key, binary and `_Streams` values, stream name packing, summary information; it is fed the same `CREATE TABLE` / `INSERT INTO ... VALUES (?, ...)` statements as the msi.dll writer, tables read from `MsiSchema`). Proof: one shared set of statements (every schema table and column kind, two binary values, a `_Streams` cab) run against msi.dll and against the managed writer, then (a) msi.dll opens the managed file and returns the same rows for all 18 tables, the same `_Tables`/`_Columns`, the same binary values and summary properties, (b) an independent decoder reads both files stream by stream: same tables, columns, rows, binary values and the same string reference counts, (c) the summary information stream is byte-identical to msi.dll's, the 88 column type words and the stream names equal msi.dll's captured values. Mutations caught: a wrong type word; rows not in key order (msi.dll itself rejects such a table with error 1615); a 16-bit sign-extension defect found by the decoder before msi.dll was consulted. More than 65535 strings use 3-byte string ids and msi.dll reads them (70,000 rows). Linux Docker (sdk 11.0, net11.0-windows with EnableWindowsTargeting): the 45 tests of the writer, 42 passed and 3 skipped (the msi.dll comparisons), 0 failed; Windows unit suite 275/275 on net11.0 and net10.0. Known differences from msi.dll, none harmful to a reader: string ids start at 1 (msi.dll leaves ids 2 to 4 free) and follow statement order (msi.dll numbers localizable columns first), so the table streams are equal once decoded, not byte for byte. Step 4 done (2026-12-17, wt/pi02): `MsiPackageBuilder` writes through a seam (`IMsiDatabaseWriter`: msi.dll `MsiDatabase` or `ManagedMsiDatabaseFile`), chosen by `MsiBuildRequest.DatabaseEngine` (`Automatic` = msi.dll on Windows, unchanged default for the CLI, managed elsewhere; `WindowsInstaller` off Windows is refused); relative paths use `\` on every platform (`SourceTree.ToMsiPath`, `ParentOf`, `NameOf`, also in `DirectoryLayout`), so a Linux build keeps the Windows identifiers and component GUIDs; the builder tests take a real PE from the test assembly instead of `expand.exe`, and a managed MS-CAB reader (cross-checked against `expand.exe` on Windows) checks cabinets on every platform. Proof: the same product built both ways (fixed product code, package code and time) reads the same through msi.dll (18 tables, `_Tables`, `_Columns`, `_Streams`, icon and cabinet bytes, summary properties 1 to 19) and through the independent decoder (tables, rows, binary streams, summary bytes, string counts); mutations caught: summary not passed to the managed writer (2 failures), prepared insert keeping only its first row (3 failures). Windows: 286/286 on net11.0-windows and net10.0-windows. Linux Docker (sdk 11.0, --cpus 2 --memory 4g): 286 total, 214 passed, 72 skipped, 0 failed; the managed package test builds the MSI and the decoder and cabinet reader read it; red probe: without the `\` normalization 2 tests fail on Linux, green after restoring; `oe-installer msi` on Linux (default engine) wrote a 252,928-byte MSI that Windows msi.dll opens read-only (Property, File with versions, Directory chain, `_Streams`, summary). Remaining: an install test of a managed-built package on Windows (install, upgrade, uninstall); `FileVersionInfo` on Linux reads the version of managed assemblies only, so a native DLL would get no `Version` in a Linux build (to check and, if confirmed, read the PE version resource in managed code); the assembly still declares `SupportedOSPlatform("windows")` (CA1416 for a Linux consumer).
- [x] D16-27 (superseded by the done lines below, same item) pipeline run on a Linux agent: OmniEurope.Installer.IntegrationTests failed 9 of 9: cause (Linux or a real defect) and correction. Lot wt/in1k.
- [x] D16-27 pipeline run on a Linux agent (9 of 9 integration tests failed): the integration tests are opt-in and their fixture threw without the opt-in; they are now skipped, with a reason, outside Windows plus the opt-in, and 47 Windows-only unit test methods are marked (check: exactly the 47 that failed on Linux). Proof: Linux Docker unit 106 passed / 0 failed / 100 skipped, integration 9 skipped; Windows unit 412/0. Merge wt/in1k. Follow-up: 3 theories to split (16 rows would pass on Linux), see the next line.
- [x] D16-27 follow-up (3 theories whose 16 rows pass on Linux). Read the rows before splitting: 9 of the 16 are the product definition rules (a real defect, see below), 2 + 5 are setup host code (`SetupFileNames.Safe`, `InstallChoices.IsUsableInstallFolder`) that only pass on Linux by accident (the host is a Windows program; its true rows pass because the Linux path rules happen to agree), so they stay `WindowsTheory`: a Linux pass would say nothing about Windows. Root cause of the 9: `ProductDefinitionValidator` used `Path.GetInvalidFileNameChars` and `Path.IsPathRooted`, which follow the build machine, so on Linux `Omni:Europe` and `C:\App.exe` were accepted (a Linux build would have produced an MSI with an invalid folder). Fix: explicit Windows rules (`HasWindowsInvalidCharacter`, drive-letter and leading separator checks), the theory is a plain `[Theory]` with 10 more rows (`* ? " < > | tab \` in a folder name, `\App.exe`, `C:App.exe`, `/App.exe`). Proof, red: Linux Docker (mcr dotnet sdk 11.0, net11.0-windows with EnableWindowsTargeting) with the new rows and the old validator: 11 failed, 116 passed; green after: 0 failed, 127 passed, 89 skipped; Windows 216/216. Commit `f5b2416`.
- [x] D16-28 (lot wt/oi02, 2026-12-17) A pipeline agent must grade the repository: second Linux failure behind D16-27. The unit test project targets net10.0-windows and net11.0-windows, but an agent holds the SDK of global.json alone (.NET 11 runtime): every net10.0-windows run died on the missing runtime (exit code 150, handshake failure), so the project failed as soon as the integration project passed. Fix: `OmniEurope.Installer.Tests.csproj` adds the net10.0-windows target only when the .NET 10 runtime sits next to the dotnet that builds (`TestNet10=true|false` overrides the detection); `ci.yml` sets `TestNet10: true` on the unit job, which installs .NET 10, so it can never degrade silently there. Proof, red then green, by running the pipeline's own generic .NET test commands (solution restore, build, `dotnet test --project` of every test project, dotnet-coverage) in a limited container (`docker run --cpus 2 --memory 4g`, mcr dotnet sdk 11.0, `EnableWindowsTargeting`): before, the unit project ends `Test run summary: Failed!`, exit code 150, handshake failure of net10.0-windows; after, integration 9 skipped (0 failed), unit 214 passed / 0 failed / 72 skipped (Windows-only, reason shown), 0 warnings, 0 errors, command exit 0. The managed MSI writer tests (ManagedMsiDatabase*, CompoundFile*) are among the 214 that run on Linux. Windows (net10.0 and net11.0): 286 + 286 passed, 0 skipped. Predicted quality measures on that run (measured here, not yet by the platform): line coverage 77.2 % (Linux, merged cobertura), duplication 0.54 % (jscpd 5.4.2), maximum cyclomatic complexity 14 (lizard).
