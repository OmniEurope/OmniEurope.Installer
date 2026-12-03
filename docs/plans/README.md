<!-- SPDX-License-Identifier: EUPL-1.2 -->
# Implementation plans

Every numbered plan of the repository lives here. The code and the tests remain the structural sources; a plan
describes a piece of work, not the state of the product.

## Naming

- Required format: `PLAN-NNN-short-description.md`.
- `NNN` is dense and follows the order of the registry below.
- A finished plan moves to `archive/` and keeps its number.

## Active plans

| Plan | Remaining work |
|---|---|
| [PLAN-001](PLAN-001-recette.md) | Acceptance list (reserved number): every requested item not finished, with its state and proof |
| [PLAN-004](PLAN-004-initial-scope.md) | Initial scope: lots 1 to 3 done (MSI, major upgrade, setup executable), lot 4 adopted by a first application (upgrade check with its build and Group Policy test remaining); remaining: automatic update (needs a publication place), other applications, interactive wizard run, ICE validation (NuGet packages 1.0.0 published and installed from nuget.org); code signing deferred |
| [PLAN-002](PLAN-002-per-user-or-per-machine-installation.md) | Per-user or per-machine installation: lots 1 to 3 done (integration scenarios green in CI); remaining: Group Policy test, first application commit |
| [PLAN-003](PLAN-003-audit-corrections.md) | Eight audit corrections verified locally; the standard-user scenario passed in the CI `integration` job on `a20a1d0` (9 of 9 tests, Windows Server 2025 runner); a client edition of Windows has not run it |
