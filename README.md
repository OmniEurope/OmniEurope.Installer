<!-- SPDX-License-Identifier: EUPL-1.2 -->
```text
██╗███╗   ██╗███████╗████████╗ █████╗ ██╗     ██╗     ███████╗██████╗
██║████╗  ██║██╔════╝╚══██╔══╝██╔══██╗██║     ██║     ██╔════╝██╔══██╗
██║██╔██╗ ██║███████╗   ██║   ███████║██║     ██║     █████╗  ██████╔╝
██║██║╚██╗██║╚════██║   ██║   ██╔══██║██║     ██║     ██╔══╝  ██╔══██╗
██║██║ ╚████║███████║   ██║   ██║  ██║███████╗███████╗███████╗██║  ██║
╚═╝╚═╝  ╚═══╝╚══════╝   ╚═╝   ╚═╝  ╚═╝╚══════╝╚══════╝╚══════╝╚═╝  ╚═╝
                MSI  ·  Setup executables  ·  Upgrades
```

# LyraEuropa.Installer

Builds Windows Installer packages (MSI) and setup executables for desktop applications, from a published
application folder and a short JSON product description. Licensed under EUPL-1.2.

## What it produces

- **An MSI** that installs either for every user of the machine (64-bit `Program Files`, the default, also for Group
  Policy) or for the current user only without administrator rights (`%LOCALAPPDATA%\Programs`): every published
  file, Start menu and desktop shortcuts, registry values, an Add/Remove Programs entry with the product icon, and
  major upgrades (one entry per product, an older version is refused, the same version can be reinstalled). The MSI
  database is written
  through the Windows Installer API (`msi.dll`) on Windows and by a managed writer on other platforms
  (`MsiBuildRequest.DatabaseEngine` chooses explicitly; packages from the managed writer are not yet install-tested);
  the files are stored in a cabinet embedded in the MSI. Everything else is managed code too (the cabinet, the file
  versions read from the PE version resources, the MSI read back when the setup is built), so a package can be built
  on Linux; only installing it needs Windows.
- **A setup executable** (its icon is copied by a managed PE resource writer, so it is built on Linux as well) that carries the MSI: a French and English wizard (language, "for me only" or "for all
  users", license, install folder, options, then update, repair or uninstall), closing of the running application before its files are replaced, and
  a quiet mode for scripted deployment.

Limits: the MSI database uses the Windows-1252 code page, so the product name, manufacturer, messages, shortcut
names and other text of the product definition, as well as the names of the published files and folders, must be
representable in Windows-1252; the build refuses anything else. The files go into a single cabinet, limited to about
2 GiB and 65,535 files. A setup executable signed with Authenticode cannot read its payload yet.

## Product description

A product is described in JSON (comments allowed, unknown fields rejected):

```jsonc
{
  "name": "Sample App",
  "manufacturer": "LyraEuropa",
  "upgradeCode": "3B8E2F14-6C0D-4A7B-9E51-2D4C7A9F0B63",   // never changes between versions
  "mainExecutable": "SampleApp.exe",
  "installDirectory": ["LyraEuropa", "Sample App"],         // under Program Files
  "downgradeErrorMessage": "A newer version of Sample App is already installed.",
  "properties": { "INSTALL_DESKTOP_SHORTCUT": "1" },        // public properties and their defaults
  "shortcuts": [
    {
      "id": "DesktopShortcut", "location": "Desktop", "name": "Sample App",
      "condition": "INSTALL_DESKTOP_SHORTCUT",
      "registryKey": "Software\\LyraEuropa\\SampleApp", "registryName": "DesktopShortcut"
    }
  ],
  "registryComponents": [
    {
      // Records the choices so that the next setup run (update, repair) starts from them.
      "id": "InstallerSettings", "root": "Installation", "key": "Software\\LyraEuropa\\SampleApp\\Installer",
      "values": [
        { "name": "InstallFolder", "type": "String", "value": "[INSTALLFOLDER]" },
        { "name": "DesktopShortcut", "type": "String", "value": "[INSTALL_DESKTOP_SHORTCUT]" }
      ]
    }
  ],
  "setup": {                                                // wizard of the setup executable
    "settingsKey": "Software\\LyraEuropa\\SampleApp\\Installer",
    "options": [
      { "property": "INSTALL_DESKTOP_SHORTCUT", "settingName": "DesktopShortcut",
        "labelFr": "Créer un raccourci sur le bureau", "labelEn": "Create desktop shortcut" }
    ]
  }
}
```

A complete example is [tests/LyraEuropa.Installer.Tests/Samples/product.json](tests/LyraEuropa.Installer.Tests/Samples/product.json).

| Field | Meaning |
|---|---|
| `name`, `manufacturer` | Shown in Installed apps |
| `upgradeCode` | Identity shared by every version; a new version replaces any installed one with the same code |
| `mainExecutable` | Executable relative to the published folder: shortcut target and icon source |
| `installDirectory` | Folder chain under 64-bit Program Files; the last one is `INSTALLFOLDER` |
| `downgradeErrorMessage` | Shown when a newer version is already installed |
| `properties` | Public properties and their defaults; the command line can override them. The names the package sets itself, and those starting with `OE_RECORDED_`, are refused at build |
| `exclude` | File name patterns (`*`, `?`) left out of the published folder |
| `shortcuts[]` | `id`, `location` (`ProgramMenu` or `Desktop`), `folder` (Start menu sub-folder), `name`, `description`, `condition`, and the `registryKey`/`registryName` that records the shortcut (in the installation's hive) |
| `registryComponents[]` | `id`, `condition`, `root` (`Installation`: HKCU for a per-user installation and HKLM for a per-machine one, required for the component that records `setup.settingsKey`; or a fixed `CurrentUser` or `LocalMachine`), `key`, `values[]` of `name` (omitted for the default value), `type` (`String` or `Integer`) and `value` (may reference properties such as `[INSTALLFOLDER]`) |
| `setup.settingsKey` | Key read to prefill the wizard from the installed context's hive (HKCU per user, HKLM per machine): `InstallFolder`, `Language` and each option's `settingName`, as written by a registry component. When an older per-machine installation recorded nothing under HKLM, its options and language are read from HKCU, never its folder: that one comes from Windows Installer (see [Upgrading a very old installation](#upgrading-a-very-old-installation)) |
| `setup.languageProperty` | Public property receiving `fr` or `en`; omitted when the product has no language choice |
| `setup.options[]` | Check boxes: `property` (`"1"` when checked, empty otherwise), `settingName`, `labelFr`, `labelEn`. Give only these two values: for the MSI, any value that is not empty checks the option, `0` included, while the setup reads only `1` as checked |
| `setup.legacyBundleUpgradeCodes` | BundleUpgradeCodes of former setup bundles whose Installed apps entry is removed after a successful operation |
| `setup.licenseNoticeFr` | French note shown above the license text |

## Installing the tool

Two NuGet packages are published (see [docs/publishing.md](docs/publishing.md)):

- `LyraEuropa.Installer.Tool`: the `lyra-installer` .NET tool, with the setup host bundled. Runs on Windows and
  Linux with the .NET 10 or .NET 11 runtime (the MSI and the setup it builds install on Windows only).
- `LyraEuropa.Installer`: the library (`net10.0` and `net11.0`), for code that builds packages itself.

A local tool manifest is recommended, so that every machine builds with the same pinned version:

```powershell
dotnet new tool-manifest
dotnet tool install LyraEuropa.Installer.Tool --version 1.1.1
dotnet tool run lyra-installer
```

A global install also works: `dotnet tool install --global LyraEuropa.Installer.Tool --version 1.1.1`.

## Building a package

The `lyra-installer` tool (`src/LyraEuropa.Installer.Tool`) builds the MSI, then the setup executable:

```powershell
lyra-installer msi   --definition product.json --source <published folder> --version 1.2.3 --output App-1.2.3.msi
lyra-installer setup --definition product.json --msi App-1.2.3.msi `
                   --icon <published folder>\App.exe `
                   [--host <LyraEuropa.Installer.Setup.exe>] [--license License.rtf] --output App-1.2.3-Setup.exe
```

`--icon` is the executable whose icon the setup shows. `--host` is the setup host, built from
`src/LyraEuropa.Installer.Setup` (.NET Framework 4.7.2, part of Windows); it is optional and defaults to the host
bundled next to the tool. Without `--host` and without a bundled host, the tool stops with an error. `--license` is an
RTF document: an empty or plain-text file is refused, as is an MSI that does not install the definition's
`mainExecutable`.

## Running the setup executable

Without arguments, the setup shows its wizard. On the command line:

| Argument | Effect |
|---|---|
| `/quiet` | Installs, updates or repairs without any window, with the recorded or default choices |
| `/quiet /uninstall` | Removes the product |
| `/peruser`, `/permachine` | Installs for the current user only (no administrator rights) or for all users; without it, the wizard asks and `/quiet` installs for all users. An installed product keeps its context |
| `PROPERTY=value` | Overrides a choice, e.g. `INSTALL_DESKTOP_SHORTCUT=` to leave the box unchecked |
| `/lang fr`, `/lang en` | Wizard language; without it, the wizard starts on its language page. The preselected language, and the one a first `/quiet` installation records, follows the Windows display language (French for French, English otherwise); set the product's language property (e.g. `INSTALL_LANGUAGE=fr`) to choose it |
| `/log <path>` | Writes the log to this file, in an existing folder (default: `%TEMP%\<product>-Setup-<date>-<time>.log`). A path that is itself an argument of this table is refused (`87`): Windows PowerShell 5.1 drops the empty value of `/log ""`, and the next argument would be taken as the path |

Exit codes are those of Windows Installer:

| Code | Meaning |
|---|---|
| `0` | Success |
| `3010` | Success; some files in use are replaced at the next restart. The setup never restarts the computer itself. |
| `1602` | Cancelled, including a declined administrator prompt |
| `1603` | Failure, including a damaged setup file or a file of yours that the installation would replace |
| `1605` | Uninstall requested but the product is not installed |
| `1622` | The log cannot be written; nothing was installed or removed |
| `1638` | A newer version is already installed |
| `87` | Invalid argument |

Before installing, updating, repairing or uninstalling, the setup asks the application started from its install folder to
close, as a click on its close button does, and waits 5 seconds. When it is still open:

- **with the wizard**, nothing is ended without an answer: the user closes it and the setup checks again, or accepts that
  it is ended and that its unsaved work is lost, or cancels, and nothing is changed;
- **with `/quiet`**, there is nobody to ask: the application is ended, **its unsaved work is lost**, and the log says so
  (`did not close within 5 s: ending it`). Close the application, or warn its users, before a quiet run.

The other Windows sessions count too: with administrator rights, the setup also ends an instance that another user opened from
that folder. It cannot ask the windows of another session to close, so that user is not warned and loses their unsaved
work.

An instance started from another folder is left running and reported in the log (`left running`). Windows can refuse to
say where a process runs from, for example while it is closing: the setup then waits up to 5 seconds for it to end or to be
identified. One that stays unidentified is never ended: the setup goes on, and the log says that the files it may hold
are replaced at the next restart. The same goes for an application that Windows does not let the setup end, one started as
administrator when the setup is not for example: the setup waits up to 5 seconds more, goes on, and the log says
`is still running`.

The setup never replaces a file of yours. When the install folder already holds a file with the name of a product file, and
the product is not installed there, nothing is installed: the wizard names the file and lets you choose another folder,
`/quiet` ends with `1603` and names it in the log. Your other files stay, during the uninstall too. A folder picked
with "Browse" that is not empty gets a sub-folder named after the product. In the folder of the installed product, an update
or a repair replaces every file it brings, one of yours with the same name included. The MSI used alone does not make this
check.

An update removes the former version and installs the new one in a single Windows Installer transaction: when it fails
or is cancelled, Windows Installer rolls back to the former version. This needs rollback to be enabled (a machine policy,
`DisableRollback`, or the `DISABLEROLLBACK` property turns it off) and enough free disk space to keep the replaced files
until the end; without either, a failed update can leave the machine without the product.

### Updating with the MSI alone

An update run with the MSI itself (`msiexec`, Group Policy) keeps the folder, the language and the options of the installed
version. The MSI reads what the registry component of `setup.settingsKey` recorded (`InstallFolder`,
`Language` and the `settingName` of each option, each holding the property alone, such as `[INSTALLFOLDER]`), under HKLM for an
installation for all users and under HKCU for a per-user one. A property given on the command line wins. A first
installation, or a product that records nothing, uses the default values.

An option that the installed version did not have takes its default value only when the installed package was built with a
version later than 1.0.2: such a package lists its options in the registry value `RecordedOptions`, which the MSI adds to that
component. A package built with 1.0.0 to 1.0.2 has no such list, and the MSI cannot tell a new option from an unchecked
one: it leaves the new option unchecked and records it so, whatever its default value. The setup gives it its
default value. To check it, update with the setup, or pass the property to the MSI:

```powershell
msiexec /i App-1.2.3.msi /qn INSTALL_NEW_OPTION=1
```

This relies on `InstallFolder` being recorded: when a package built with 1.0.0 to 1.0.2 did not record it, its unchecked
options take their default value again.

### Upgrading a very old installation

An installation for all users that recorded nothing for the machine, and whose folder Windows Installer cannot give (one
made by another installer, for example, or whose main executable has since been renamed), is upgraded into the default
folder under `Program Files`: a folder chosen back then is not kept. Give it on the command line, with or without
`/quiet`:

```powershell
.\App-1.2.3-Setup.exe INSTALLFOLDER="D:\Apps\Sample App"
```

### When it fails

The cause of a failure is written in the log, including one of the setup program itself (damaged file, full disk,
administrator rights that could not be obtained), and the message shown gives the path of the log. A setup too damaged to
name its product logs to `%TEMP%\<setup file name>-<date>-<time>.log`. An instance started with administrator rights under
another account writes its default log in the `%TEMP%` of that account. The setup's own lines never contain its command line;
the lines of Windows Installer (verbose) list the properties it received, so pass no secret as a `PROPERTY=value`. A
failure after Windows Installer has succeeded (log line, entry of a former setup) is logged and does not change the exit
code.

### Administrator rights

The setup starts without administrator rights. For an installation for all users, it copies itself alone into a new
folder of `%TEMP%`, removes the user's right to add files to that folder, checks that the copy is alone in it, and starts
that copy with administrator rights. So
nothing lying next to the downloaded file (`<setup>.exe.config`, libraries, resource folders such as `fr`) is loaded by the
elevated instance; the MSI it installs is the one the file carries, checked against its SHA-256.

What this does not cover:

- **"Run as administrator" on the downloaded file**, or a deployment tool that starts it already elevated: the .NET
  Framework reads the configuration file next to it before any code of the setup runs. Start the setup normally, or from
  a folder only administrators can write to.
- **The first instance**, which runs from the download folder with the user's rights: a configuration file planted there
  runs code as that user, which can then ask for administrator rights in its own name. Check the program named by the
  Windows prompt, and keep the setup in a folder of its own.
- **A program already running as the same user**, malware for instance. It can act as above, and it can watch for the new
  folder: the folder belongs to the user until its permissions are closed, and a handle opened before that keeps its
  rights, so a file can still be added next to the copy before it starts.

## Development

```powershell
dotnet build LyraEuropa.Installer.slnx -c Release
dotnet test --project tests/LyraEuropa.Installer.Tests/LyraEuropa.Installer.Tests.csproj -c Release
```

Warnings are errors. The continuous integration (`.github/workflows/ci.yml`, Windows) builds the solution and runs
the unit tests on .NET 11 and .NET 10 on every push and pull request to `main` and `develop`, then packs the two NuGet
packages, checks their content and runs each variant of the packed tool. Publication to NuGet.org:
[docs/publishing.md](docs/publishing.md).
The unit job collects coverage of the library (`src/LyraEuropa.Installer`) and enforces 95% line coverage, 85% branch
coverage and a maximum CRAP score of 30 without exceptions. The setup host and the tool run as separate processes in
the tests and are not part of that measure; the host logic without WinForms is unit tested through linked source
files. The tests also have the real setup draw every page of the wizard at 100, 150 and 200 %
(`/render-pages <folder> /render-dpi <n>`, which installs nothing) and fail on a text that is cut or covered.
Both jobs reject missing, empty or unsuccessful TRX results.

A second job runs `tests/LyraEuropa.Installer.IntegrationTests`: the setup executable is run for real, quietly, on a
throwaway fixture product (install, then uninstall leaving no file, folder, shortcut, entry or setting; update to a
single entry; refused downgrade; running application closed; former setup entry removed; file held by another
program giving `3010` without restart; repair; failed update that keeps the installed version; unwritable log refused before
installing; folder recorded by the user ignored for an installation for all users; elevated private copy; update by the MSI alone that keeps the folder and the options, also from a package built with
the published version 1.0.2, taken from nuget.org; file of the user in the install folder neither replaced nor deleted). These tests install on the machine, so they never run on a developer machine or a
plain build agent: see "Tests that install" below. Without the isolation, or on another platform, they are
reported as skipped with their reason (never as passed).

### Tests that install

A test that installs, or that hands work to the Windows Installer service of the machine (the integration scenarios, and
the unit test that cross-checks the administrative image against a real `msiexec /a`), carries the trait
`Category=Isolated` and runs only when both conditions hold:

1. `OE_INSTALLER_INTEGRATION=1` (the opt-in), on Windows;
2. a proof that the machine is disposable: the Windows Sandbox account (`WDAGUtilityAccount`), a GitHub-hosted runner
   (`GITHUB_ACTIONS=true` and `RUNNER_ENVIRONMENT=github-hosted`), or `OE_INSTALLER_DISPOSABLE_MACHINE=1` set in
   the image of a throwaway virtual machine or container, never in the profile of a working PC.

The opt-in alone is refused. Everywhere else the tests are reported as skipped with that reason, and the default
`dotnet test` of the unit project installs nothing: the administrative image is also proved without the service
(`The_administrative_image_laid_without_the_installer_service_holds_every_file_unchanged`). The integration scenarios
need administrator rights on top.

To run them, start a throwaway Windows (Windows Sandbox, or a VM reverted after the run), build the solution, then:

```powershell
$env:OE_INSTALLER_INTEGRATION = '1'      # Windows Sandbox and GitHub-hosted runners need nothing more
$env:OE_INSTALLER_DISPOSABLE_MACHINE = '1'   # a throwaway VM or container only
dotnet test --project tests/LyraEuropa.Installer.IntegrationTests/LyraEuropa.Installer.IntegrationTests.csproj
dotnet test --project tests/LyraEuropa.Installer.Tests/LyraEuropa.Installer.Tests.csproj --filter-trait "Category=Isolated"
```

A guard test (`HostInstallGuardTests`) fails the default suite when a test reaches `msiexec` or
`MsiInstallProduct`, or starts a built setup without `/render-pages`, and is not an `IsolatedMachineFact`, or when a test of the integration project is not an
`IntegrationFact`.

The library and the tool run on Windows and Linux; only `msi.dll` (the Windows Installer database engine, behind
`OperatingSystem.IsWindows()`), ACLs and Windows paths need Windows. The unit suite builds and runs on Linux too
(`dotnet test` in a .NET 11 SDK container): the tests that need Windows are reported as skipped, with the reason
`Needs Windows`; the others still run. A package built on Linux can be inspected there with `msitools`
(`msiinfo`, `msidump`, `msiextract`).

The standard-user scenario additionally requires the disposable CI runner: its elevated controller creates a
temporary account in Users, runs install/update/uninstall with that account's profile, checks that its token is
neither elevated nor a member of Administrators, and removes the account and profile. This scenario refuses to
create an account outside the opted-in CI environment. Its installation proof must come from that runner;
compiling it or running the unit suite does not provide that proof.

Git flow: `main` for released versions, `develop` for integration. Contributors branch `feature/*` from `develop` and open a pull request to `develop`; the maintainer commits to `develop` directly.

## Dependencies

The shipped code uses no third-party package: only .NET, .NET Framework 4.7.2 (setup host) and, on Windows only,
`msi.dll`. The PE resource reader and writer, the version resource reader and the MSI reader are our own code
(`System.Reflection.PortableExecutable` of .NET parses the PE headers). Packages used by the tests only:

| Package | License | Purpose |
|---|---|---|
| `xunit.v3` | Apache-2.0 | Test framework |
| `Shouldly` | BSD-3-Clause | Readable assertions |
| `Microsoft.Testing.Extensions.TrxReport` | MIT | TRX test reports |
| `coverlet.MTP` | MIT | Code coverage |

Build only: `Microsoft.NETFramework.ReferenceAssemblies` (MIT), reference assemblies to compile the setup host
without a targeting pack installed; nothing of it is shipped.
`Microsoft.CodeAnalysis.CSharp` (MIT) builds the internal GEN008 convention analyzer; its dependencies are
private build assets and are not included in the library package or setup executable.

## License

EUPL-1.2, see [LICENSE](LICENSE).
