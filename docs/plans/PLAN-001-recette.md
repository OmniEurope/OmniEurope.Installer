<!-- SPDX-License-Identifier: EUPL-1.2 -->
# PLAN-001: Acceptance list

> Status: **open** (created 2026-12-03). Every requested item that is not finished, with its state: `[ ]` to do,
> `[~]` in progress, `[x]` done with its proof on the line, `[!]` blocked with the reason, `[?]` waiting for an owner decision
> (options and recommendation on the line). A done item keeps its proof until the owner closes it. Reserved number: this file is always
> PLAN-001; the former initial-scope plan is now [PLAN-004](PLAN-004-initial-scope.md).

## Acceptance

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

### Request of 2026-12-18

- [x] D18-31 The tests must never install an MSI on the developer machine (owner decision 2026-12-18, recorded in the decisions register): isolate every MSI-installing test (run only where an install is allowed, with a registered skip reason elsewhere, or inside a disposable environment), then uninstall the leftover "App 1.2.3" product (owner approved). Proof: merged 2bb498b (wt/in18 1ffbb56, verifier PASS): default unit run 300 tests, 0 failed, 1 skipped with its reason; integration project 9 skipped by default; HostInstallGuardTests fails on an unisolated installing test; no MsiInstaller event during the runs. No leftover product: no "App 1.2.3" in the Uninstall keys, Installer\Products or ProductsEx; the 61 event-11707 lines came from `msiexec /a` administrative images only, nothing to uninstall. Not proved: a real run on a disposable machine.
- [ ] D18-30b Confirm Quality grade A after D18-30 (merge 1d7f857): the analyzer run in the lot showed 0 type cycles and 0 matching opengrep finding, but no pipeline grade has been recorded since (last recorded: B, 2026-12-17 22:53 UTC). Action: run the candidate pipeline on `develop` and record the grade. (to verify: grade after the next quality run)
### Demande du 2026-12-18 (nuit)
- [ ] D18-24 Compiler et verifier ce projet sur n'importe quel agent de build, Linux compris autant que possible (le code propre a Windows isole ou remplace pour les tests) ; recherche des solutions en cours, proposition a valider par l'utilisateur.
- [ ] D18-24e Linux (suite de R-23) : icone du setup copiee en managed (remplacer kernel32 BeginUpdateResource dans Setup/IconResources.cs par un lecteur/ecrivain PE managed, licence compatible) ; version des fichiers natifs lue dans la ressource VERSIONINFO en managed (MsiPackageBuilder.FileVersion) ; retirer SupportedOSPlatform("windows") de la bibliotheque en gardant les seuls appels msi.dll sous OperatingSystem.IsWindows() ; tests en net11.0 si aucune API Windows ; validation independante sous Linux par msitools (msiinfo, msidump ; jamais wixl). Job Linux (build, tests, MSI managed, lecture msitools) + job Windows (tests Windows-only, comparaison msi.dll, installation sur machine jetable).
