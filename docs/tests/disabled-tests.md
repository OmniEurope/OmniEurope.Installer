# Disabled and conditionally skipped tests

Every test that is disabled, or that skips itself at run time on a detected precondition, is listed here with the
error, the date and the cause. Re-enabling a test removes its line.

| Test | Skipped when | Error seen | Date | Cause | Covered instead by |
| --- | --- | --- | --- | --- | --- |
| `MsiPackageBuilderTests.An_administrative_install_extracts_every_file_unchanged` | `msiexec /a` exits with 1601 and its verbose log holds `Failed to connect to server.` (both conditions; any other failure fails the test) | `Failed to connect to server. Error: 0x80070005` (event 1015, localized on the agent), `Note: 1: 2774 2: 0x80070005`, `MainEngineThread is returning 1601` | 2026-12-17 | A pipeline agent running as a virtual service account (`NT SERVICE\<name>`) is not granted Local Activation of the Windows Installer COM server (`{000C101C-0000-0000-C000-000000000046}`, no AppID launch permission, so the machine default applies): System event 10016 (DistributedCOM) for that account and CLSID, then MsiInstaller event 1015. msiexec hands every quiet installation, administrative ones included, to that service. | `MsiPackageBuilderTests.The_administrative_image_laid_without_the_installer_service_holds_every_file_unchanged` (msi.dll tables and `expand.exe`, no service), whose layout the skipped test checks against the real `msiexec /a` image wherever the service is reachable. |
