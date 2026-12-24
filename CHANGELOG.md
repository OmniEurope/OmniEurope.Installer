# Changelog

Notable changes to this project are documented here, following the Keep a Changelog format.

## [Unreleased]

## [1.1.1] - 2026-12-24

### Fixed

- The setup no longer replaces the files of an application that is still closing. Windows can refuse to say where such a
  process runs from: the setup then took it for a stranger and went on at once. It now waits, up to 5 seconds, for the
  process to end or to be identified. One that stays unidentified is still never ended, and the log says that the files it
  may hold are replaced at the next restart.
- An application that refuses to be ended, because it is already closing for example, is waited for in the same way, and
  the log says when it is still running. The setup now really waits the announced time before saying that an application
  did not close, also when Windows refuses it the right to wait for that application.
- "Force close" ends the application that the wizard asked about, and no other program. When the application closed while the
  question was on the screen, Windows could give its process number to another program, which the setup would have ended.

## [1.1.0] - 2026-12-24

### Upgrading

- A product definition that names a property starting with `OE_RECORDED_` is now refused at build: rename that property.
- A script that reads the default values of the language and of the options from the `Property` table of the MSI must read
  them from the product definition: the table now holds `OE_NOT_GIVEN` for those read back at an update.
- `/log` followed by another argument instead of its path (`/log /uninstall`, or `/log ""` from Windows PowerShell 5.1) is
  refused with `87`.
- A setup built with 1.1.0 refuses to install into a folder that already holds a file of the user under the name of a
  product file (`1603` with `/quiet`): pick another folder.

### Added

- `SetupConfig.Files`, a new public member: the files the MSI installs, relative to the install folder. The setup reads it
  to refuse a folder where one of them would replace a file of the user.
- The MSI writes the registry value `RecordedOptions` next to the settings of the setup: the list of the options this version
  has, which the next update run with the MSI alone reads.

### Changed

- A property name starting with `OE_RECORDED_` is refused at build: the package uses these names itself.
- In the `Property` table of the MSI, the language and the options that are read back at an update hold `OE_NOT_GIVEN`
  instead of their declared default value; actions of the MSI set the recorded value, or the default one, at installation. A
  script that reads the default values from that table must read them from the product definition.
- The wizard no longer ends a running application without a warning: when it does not close within 5 seconds, the user
  closes it, accepts to lose its unsaved work, or cancels (`1602`, nothing changed). The quiet mode still ends it, writes
  in the log that its unsaved work is lost, and the README says so.
- An option followed by another argument instead of its value (`/log /uninstall`) is refused with `87`. Windows PowerShell
  5.1 drops the empty value of `/log ""`: the setup took `/uninstall` as the log path and installed.

### Fixed

- An installation into a folder that already holds a file with the name of a product file is refused before anything is
  changed (`1603` with `/quiet`): that file was replaced, then deleted by the uninstall. "Browse" proposes a sub-folder
  named after the product when the picked folder is not empty.
- A folder given on the command line (`INSTALLFOLDER=...`) is shown by the wizard, and the one chosen there is used: the
  command line silently won.
- An update run with the MSI alone (`msiexec`, Group Policy) keeps the folder, the language and the options that the
  installed version recorded; it went back to the default ones. The MSI reads them itself, with standard Windows Installer
  tables only, from the package built with this version onwards. When the installed package was built with 1.0.0 to 1.0.2, an
  option it did not have is left unchecked, whatever its default value: pass `PROPERTY=1`, or update with the setup.
- The entry of a former setup whose uninstall command has no quotes and spaces in its path is removed: the command was cut
  at the first space. A command that does not show where its program ends is not run, and the log says so.
- The wizard follows the scale of the display: at 150 % and 200 % only its texts grew, so they were cut and overlapped.

## [1.0.2] - 2026-12-23

### Security

- The elevated instance of the setup runs from a copy of the program alone in a new private folder: a configuration
  file, a library or a resource folder planted next to the downloaded setup is no longer loaded with administrator
  rights. Neither a setup started directly with "Run as administrator" nor a program already running as the same user
  is covered, see the README.
- A first installation for all users no longer takes its folder from the settings of the current user, which can be
  written without administrator rights. An older per-machine installation keeps its options, and its folder is read from
  Windows Installer.

### Changed

- A log that cannot be written, a malformed `/log` path included, stops the setup with `1622` before anything is
  installed or removed.
- An upgrade no longer takes the folder of an installation for all users from the settings of the user. When that very
  old installation recorded nothing for the machine and Windows Installer cannot give its folder (another installer, a
  main executable renamed since), a folder chosen back then is not kept and the default one under `Program Files` is
  used: run the new setup with `INSTALLFOLDER="D:\Apps\Name"` to keep yours.
- A relative `/log` path is resolved before the setup runs again with administrator rights.

### Fixed

- A successful operation is no longer reported as failed (`1603`) when a log line cannot be written or the entry of a
  former setup cannot be removed afterwards.
- The cause of a failure of the setup program is written in the log, and the message shown gives the path of the log.
- An error while asking for administrator rights is shown and logged as it is, no longer as declined rights.

## [1.0.1] - 2026-12-23

### Fixed

- An update that fails or is cancelled no longer leaves the machine without the product: the former version is removed
  inside the transaction of the new one (`RemoveExistingProducts` right after `InstallInitialize`, no longer before
  it), so Windows Installer rolls back to it.
- `lyra-installer setup` (and `SetupPackageBuilder.Build` in the library, with `InvalidDataException`) refuses a
  license that is empty or not RTF, and an MSI that does not install the main executable of the definition.

## [1.0.0]

Formerly OmniEurope.Installer. The packages are renamed LyraEuropa.Installer and LyraEuropa.Installer.Tool (the command
is now `lyra-installer`) and their version restarts at 1.0.0.

### Added

- NuGet packages `LyraEuropa.Installer` (library) and `LyraEuropa.Installer.Tool` (the `lyra-installer` .NET tool,
  setup host bundled), with symbol packages; publication workflow `.github/workflows/publish-nuget.yml` (trusted
  publishing, run when a release is published; it refuses a release tag that is not a bare version and a release
  commit that is not on `main`) and package content check `.github/scripts/test-packages.ps1`, see
  `docs/publishing.md`.
- MSI generator: embedded MSZIP cabinet, per-machine installation or per-user installation (`MSIINSTALLPERUSER=1`),
  shortcuts, registry values, major upgrade with downgrade refusal. The database is written through `msi.dll` on
  Windows and through a managed writer on other platforms (`MsiBuildRequest.DatabaseEngine`), so `lyra-installer msi`
  also produces an MSI on Linux with the same file identifiers and component GUIDs; file versions are read from the
  VERSIONINFO resource of every PE file.
- Setup executable (.NET Framework 4.7.2 host) built by `lyra-installer setup`: French and English wizard, "for me
  only" or "for all users" choice, quiet mode (`/quiet`, `/uninstall`, `/peruser`, `/permachine`, `/log`,
  `PROPERTY=value`), closing of the application started from its install folder, removal of the entry left by a former
  setup bundle. `--host` is optional and defaults to the setup host bundled next to the tool.
- The setup payload carries the SHA-256 of the MSI; the host extracts the MSI into a private folder, keeps it open
  against writes and deletion, and checks it before installing or repairing.
- Windows Installer exit codes (`0`, `3010`, `1603`, `1605`, `1638`, `87`); the computer is never restarted
  automatically (`REBOOT=ReallySuppress` on every operation, `3010` when a restart is still needed).
- Product definitions are validated with the Windows file name and path rules on every platform, and refused when a text
  does not fit the Windows-1252 code page; `lyra-installer` refuses an unknown option with exit code `2` before writing
  anything.
- The setup host and the library load `msi.dll` and every other native library from System32 only.
- Unit tests (`tests/LyraEuropa.Installer.Tests`, run on Linux where the tests that need Windows are skipped) and
  integration tests (`tests/LyraEuropa.Installer.IntegrationTests`) running the setup executable for real, quietly, on a
  fixture product; they run only with `OE_INSTALLER_INTEGRATION=1` and administrator rights, on a disposable machine.
- Continuous integration (`.github/workflows/ci.yml`): Release build without warnings, unit tests, integration tests,
  mandatory TRX reports, and an installation of each variant of the packed `lyra-installer` tool (.NET 10 and .NET 11)
  that builds an MSI and a setup with it (`.github/scripts/test-tool.ps1`).
- .NET 10 and .NET 11: built with the .NET 11 SDK (`global.json` floor 11.0.100); the library and the tool target
  `net10.0` and `net11.0`. The setup host stays on .NET Framework 4.7.2 so it runs on any Windows without a .NET
  runtime.
