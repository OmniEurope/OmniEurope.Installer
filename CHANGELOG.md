# Changelog

Notable changes to this project are documented here, following the Keep a Changelog format.

## [Unreleased]

### Added

- `oe-installer msi` and `oe-installer setup` run on Linux (and the library builds without a Windows component): the
  setup icon is written by a managed PE resource writer instead of the kernel32 resource API, the file versions
  recorded in the MSI are read from the VERSIONINFO resource of every PE file (native ones included, which
  `FileVersionInfo` cannot read off Windows), and the MSI is read back by a managed reader when the setup is built.
  The reader accepts the 512-byte and the 4096-byte sector compound files (the managed writer and `msi.dll`).

### Security

- The setup host and the library load `msi.dll` and every other native library from System32 only
  (`DefaultDllImportSearchPaths`, `SetDefaultDllDirectories`), never from the folder of the setup program.
- The setup host extracts the MSI into a private folder (current user, SYSTEM and Administrators only, nothing
  inherited), keeps it open against writes and deletion until the end of the run, and checks it against the SHA-256
  the payload now carries before installing or repairing. The log viewer and the installed product are started
  through Explorer by its full path.

### Fixed

- The managed MSI reader reads the long strings of the string pool (65536 bytes or more, stored as a zero-length entry
  followed by the 32-bit length): such a string no longer shifts every later string of the database.
- The managed compound file reader checks each declared stream size against its sector chain before allocating,
  detects loops in the FAT, DIFAT and mini FAT chains and sector ids outside the file, and refuses any such damage with
  an `InvalidDataException` (no out-of-memory, overflow or endless loop on a damaged or hostile MSI).
- The PE resource writer refuses a file whose data directory table has fewer than the 5 entries it patches, a debug
  table outside its section and headers longer than the file; the resource reader ignores a resource entry past
  `NumberOfRvaAndSizes`, refuses a table larger than the optional header and caps the resource tree at the entries its
  section can hold.
- The file version recorded in the MSI follows the `FileVersionInfo` rule again: a file with a version resource is
  versioned with its fixed file version even when no string table holds a `FileVersion` string (the managed reader
  required one); a version resource present in several languages is read neutral first, then English (United States),
  then the first language.

- The integration scenarios and the unit tests that need Windows are reported as skipped, with their reason, when run
  without the `OE_INSTALLER_INTEGRATION=1` opt-in or on a platform other than Windows, instead of failing.
- The product definition is validated with the Windows file name and path rules whichever system runs the build: on Linux and
  macOS a folder named `Omni:Europe` or a main executable `C:\App.exe` was accepted (the host's rules were used).

### Changed

- The library and the tool no longer carry `SupportedOSPlatform("windows")`: only the `msi.dll` types are Windows-only,
  and every call to them is behind `OperatingSystem.IsWindows()`, so CA1416 is clean for a Linux consumer. The unit
  test projects target plain `net10.0` and `net11.0` and run on Linux, where the tests that need Windows are skipped.
- Writing the icon drops the data after the last section of the setup host (as the former kernel32 path did, which
  its source documented), clears the certificate table and zeroes the PE checksum; it keeps the code page of the other
  resources instead of stamping 1252 on them.
- **Breaking**: setup payload format `OESETUP2` (trailer with the MSI SHA-256, `SetupPayload.MsiSha256`);
  `SetupPayload.Read` and the setup host refuse a payload of the former `OESETUP1` format, so a setup executable built
  by version 1.0.0 cannot be read by this version. The host and its payload are always written together by
  `oe-installer setup`.
- `oe-installer setup` refuses a `--host` that does not read the current setup format (`OESETUP2`) instead of writing a
  setup that fails on the end user's machine; the wizard and a recorded install folder refuse a folder that resolves
  to a drive or share root (`C:\..`, `\\server\share`).
- The product definition is refused when a text stored in the MSI does not fit the Windows-1252 code page (it was
  stored as U+007F), and when a shortcut name, shortcut folder or install folder is not a valid Windows file name.
- The build is refused, naming the relative path, when a published file or folder name does not fit the Windows-1252
  code page (it was stored as U+007F in the `File` and `Directory` tables, so the product installed under another name).
- Wizard: Enter and Escape trigger the primary and Cancel buttons, system colors in high contrast, language
  preselected from the Windows display language; a recorded install folder is used only when it is an absolute path.
- The setup host ends with `1603` and a message on a malformed registry value, a denied key or a failed Windows call.
- The setup host checks the extracted MSI before closing the running application, so a damaged package no longer
  closes it for nothing; Windows device names written with superscript digits (`COM¹`, `LPT³`) are refused as file
  names.

### Added

- Groundwork for building an MSI without `msi.dll` (not yet used by `oe-installer`): a managed writer of the compound
  file container an MSI database is stored in, read back by Windows structured storage in its tests.
- Groundwork, same purpose: a managed writer of the MSI database image (string pool, table streams, binary values,
  summary information) fed the same statements as the `msi.dll` writer; `msi.dll` reads its output back like its own
  in the tests.
- `MsiBuildRequest.DatabaseEngine` (`Automatic`, `WindowsInstaller`, `Managed`): `MsiPackageBuilder` writes the
  database through `msi.dll` on Windows (unchanged default, `oe-installer` included) and through the managed writer on
  other platforms, so `oe-installer msi` now produces an MSI on Linux; the published paths use `\` on every build
  machine, so a Linux build keeps the file identifiers and component GUIDs of a Windows build. On Windows, the same product built both ways
  reads the same through `msi.dll` (every table, binary value and summary property) and through an independent
  decoder. Not yet done: an install test of a managed-built package on Windows.
- CI installs each variant of the packed `oe-installer` tool (.NET 10 and .NET 11) and builds an MSI and a setup with
  it (`.github/scripts/test-tool.ps1`).
- The publication workflow refuses a release tag that is not a bare version and a release commit that is not on
  `main`.

## [1.0.0] - 2026-11-11

### Added

- NuGet packages `OmniEurope.Installer` (library) and `OmniEurope.Installer.Tool` (the `oe-installer` .NET tool, setup
  host bundled), version `1.0.0`, with symbol packages; publication workflow `.github/workflows/publish-nuget.yml`
  (trusted publishing, run when a release is published) and package content check
  `.github/scripts/test-packages.ps1`, see `docs/publishing.md`.
- `oe-installer setup`: `--host` is optional and defaults to the setup host bundled next to the tool; an explicit
  `--host` behaves as before.

- MSI generator: database written through `msi.dll`, embedded MSZIP cabinet, per-machine installation, shortcuts,
  registry values, major upgrade with downgrade refusal; `oe-installer` tool (`msi`, `setup`).
- Setup executable (.NET Framework 4.7.2 host) built by `oe-installer setup`: French and English wizard, quiet mode
  (`/quiet`, `/uninstall`, `/log`, `PROPERTY=value`), closing of the application started from its install folder,
  removal of the entry left by a former setup bundle.
- Windows Installer exit codes (`0`, `3010`, `1603`, `1605`, `1638`, `87`); the computer is never restarted
  automatically (`REBOOT=ReallySuppress` on every operation, `3010` when a restart is still needed).
- Unit tests (`tests/OmniEurope.Installer.Tests`) and integration tests (`tests/OmniEurope.Installer.IntegrationTests`)
  running the setup executable for real, quietly, on a fixture product in five scenarios: install then uninstall
  leaving nothing behind, update to a single entry with a refused downgrade, running application closed, former
  setup entry removed, file held by another program giving `3010` without restart. They run only with
  `OE_INSTALLER_INTEGRATION=1` and administrator rights.
- Continuous integration on Windows (`.github/workflows/ci.yml`): Release build without warnings, unit tests,
  integration tests, mandatory TRX reports.

### Changed

- .NET 10 and .NET 11: built with the .NET 11 SDK (`global.json` floor 11.0.100); the library and the `oe-installer`
  tool target `net10.0` and `net11.0`, marked Windows-only (a .NET tool cannot target a platform), and the unit tests
  run on both runtimes. The setup host stays on .NET Framework 4.7.2
  so it runs on any Windows without a .NET runtime.

- The MSI is a dual-purpose package: per machine by default (`msiexec`, Group Policy), or for the current user only,
  without administrator rights, with `MSIINSTALLPERUSER=1` (files under `%LOCALAPPDATA%\Programs`, the user's Start
  menu and desktop, HKCU). Windows Server refuses this to a standard user with `1625` unless the `DisableMSI` policy
  is 0.
- The setup executable starts without administrator rights: the wizard asks "for me only" (preselected) or "for all
  users" for a first installation, `/peruser` and `/permachine` choose on the command line, and `/quiet` alone
  installs for all users. A per-machine operation runs the setup again elevated (UAC prompt); an update, repair or
  uninstall keeps the context of the installed product.
- Registry root `Installation` (HKCU per user, HKLM per machine): used for each shortcut's key path, and required
  for the component that records `setup.settingsKey`. The setup reads the recorded choices from the installed
  context's hive, and under HKCU for an older per-machine installation.
- A repair passes the chosen properties to Windows Installer, before the context, `REINSTALL`, `REINSTALLMODE` and the
  restart suppression.
- The entry left by a former setup is removed only by a per-machine run, which has the rights to do it.

### Fixed

- A product property declared with an empty default (an option unchecked by default) no longer breaks the MSI build
  (Windows Installer error 2210): it is left out of the `Property` table, which leaves it unset.
- A product definition with a JSON `null` for a required field or in a list, or an enum given as a number or an
  unknown name, is refused with an error instead of crashing or falling back to another value.
- A setup executable whose configuration is damaged, or whose payload lengths are impossible, fails with `1603`
  instead of an unhandled exception.
- `MsiPackageBuilder.Build` and `SetupPackageBuilder.Build` refuse an invalid definition with
  `InvalidDataException` before writing anything, as loading the same definition from JSON does.
- `oe-installer` refuses an unknown option with exit code `2` before writing anything, instead of ignoring it.
- A product name holding a path separator no longer breaks the extraction of the MSI or the log path.
- The wizard can uninstall a newer installed version, as `/quiet /uninstall` already could.
- A product version written with non-ASCII digits is refused as invalid instead of crashing.
