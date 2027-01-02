# sing-box-lx for Windows

Unofficial Windows GUI build for the `sing-box-lx` core. This repository contains the Windows GUI source and lx compatibility patches; the core source is fetched from the upstream lx repository at build time and is not stored in this repository.

## Sources and license

- GUI upstream: <https://github.com/SagerNet/sing-box-for-windows>
- lx core upstream: <https://github.com/Leadaxe/sing-box-lx>
- License: GNU General Public License v3.0, see [LICENSE](LICENSE) and the full text in [COPYING](COPYING).

This is an unofficial modified build and is not affiliated with or endorsed by SagerNet. The GUI includes the lx compatibility changes (lx build tags, lx command API compatibility, and full outbound group fetching) on top of the upstream Windows GUI.

When distributing binaries built from this repository, the corresponding source for the GUI (this repository) and the lx core (the exact `sing-box-lx` tag shown in the release notes) is available at the links above. The build workflow adds these source links and license information to every GitHub Release.

## Upstream GUI baseline

- Upstream repository: <https://github.com/SagerNet/sing-box-for-windows>
- Baseline commit: [`bae63cbe335095fefdf79a4da96aa3389f5b09d4`](https://github.com/SagerNet/sing-box-for-windows/commit/bae63cbe335095fefdf79a4da96aa3389f5b09d4) (`2026-12-31`, `Bump version 1.15.0-beta.8`)
- Upstream app version at that commit: `1.15.0-beta.8`
- Baseline branch: `dev`

The built GUI/Service version is taken from the lx core tag (for example `1.15.0-lx.1-rc.18`), not from the upstream GUI version. The lx compatibility patches and build changes are layered on top of the baseline commit above. When rebasing onto a newer upstream commit, update this section, `MinCoreVersion` in `.github/scripts/resolve-core.ps1`, and `GUI_UPSTREAM_BASE` in `.github/workflows/build.yml`.

## Automated builds

GitHub Actions workflow: [`.github/workflows/build.yml`](.github/workflows/build.yml)

- Runner: `windows-latest` (Windows is required for the WinUI/WindowsAppSDK NativeAOT GUI and NSIS installer).
- Core version: by default the workflow resolves the latest `v*-lx*` tag from `Leadaxe/sing-box-lx` and checks out that exact tag. A specific tag can be supplied with the `core_tag` workflow input; this input selects the core source, not the Release tag. Selected tags must exist, match `v*-lx*`, and be at least the GUI minimum core version (`1.15.0-lx.1-rc.16`, the first lx tag with the `VPNAuthURL` VPN API required by the current GUI). Using a tag instead of a moving branch keeps the core source and displayed version reproducible.
- Version number: read from the checked-out core with `go run ./cmd/internal/read_tag`; the same version is passed to libbox (`constant.Version`) and to the GUI/Service (`Directory.Build.props` and `-p:Version`).
- Release: manual runs publish a GitHub Release by default (`publish_release` is checked). The Release tag is `v<core version>` (for example `v1.15.0-lx.1-rc.18`), the title includes the core version, and the notes list the exact lx core tag, core version, upstream GUI baseline, GUI commit, core/GUI source links and license. Uncheck `publish_release` to only upload workflow artifacts.
- Runner cleanup: GitHub-hosted runners are temporary; source checkouts and build files are discarded when the job finishes. Only uploaded artifacts and GitHub Release assets are kept.
- In-app updates: the GUI checks `juerson/sing-box-lx-for-sfw` Releases and downloads the matching `SFW-<version>-x64-setup.exe` asset. Update version comparison handles the lx `-lx.<line>-rc.<number>` format, so older builds detect newer `rc` releases. Unsigned builds cannot use the service-side Authenticode update path; the GUI falls back to launching the downloaded installer with UAC. Keep the repository name stable, or update the API URL in `SFW/Updates/UpdateInfo.cs` and the Settings links if the repository is renamed (GitHub redirects old repository URLs, but a new release should still carry the new URL).

### Triggering a build

1. **Manual build**: Actions → `Build Windows` → Run workflow.
   - `core_tag`: optional. Leave empty to automatically use the latest `v*-lx*` tag; enter a tag such as `v1.15.0-lx.1-rc.17` (or `1.15.0-lx.1-rc.17`) to rebuild that exact version. A non-empty value must exist in `Leadaxe/sing-box-lx`, match `v*-lx*`, and pass the minimum version check; otherwise the run fails before building. This is not the Release tag.
   - `publish_release`: checked by default to create/update a GitHub Release; uncheck to only upload workflow artifacts (14 days retention).
2. **Tag release**: push a tag matching `v*` in this repository. The workflow builds the latest lx core tag and publishes a GitHub Release for the pushed tag.

Release assets:

- `SFW-<version>-x64-setup.exe` — NSIS installer (installs the Windows service, shortcuts and uninstaller; requires administrator rights).
- `SFW-<version>-x64-portable.zip` — portable `SFW-win-x64` folder (self-contained; service installation still requires administrator rights).

Each Release body includes the lx core tag and version, the exact core source link (`https://github.com/Leadaxe/sing-box-lx/tree/<core-tag>`), the upstream GUI baseline, the GUI commit and source link, asset descriptions and the GPLv3 notice.

### Specified core validation and release ordering

Core tag validation is handled by [`.github/scripts/resolve-core.ps1`](.github/scripts/resolve-core.ps1):

- The selected `core_tag` must exist in `Leadaxe/sing-box-lx` and match `v*-lx*`; branches, missing tags and non-lx tags are rejected before building.
- The core version must be at least the GUI minimum core version. The current minimum is `1.15.0-lx.1-rc.16`; `v1.15.0-lx.1-rc.15` and older are rejected because the current GUI uses the `VPNAuthURL` API introduced in rc.16. When rebasing the GUI onto a newer upstream version, update `MinCoreVersion` in `resolve-core.ps1` and this section.
- The tag version and the version read by `go run ./cmd/internal/read_tag` must match; otherwise the build stops before compiling.

Release ordering rules:

- The Release tag is always `v<core version>` (the same as the upstream lx tag, for example `v1.15.0-lx.1-rc.17`). There is no separate build sequence number, so building tags out of order does not renumber existing Releases. GitHub lists Releases by publish time, so a newly published older version can appear above newer ones in the list, but its tag still reflects its actual core version and it is not marked Latest.
- Missing intermediate versions are not backfilled automatically; if a skipped version is built later, it gets its own Release under its own version tag and leaves other Releases untouched.
- A build is marked **Latest** only when the selected tag equals the latest upstream `v*-lx*` tag. Rebuilding an older tag creates its Release with `--latest=false` (or leaves an existing Release's Latest flag unchanged), so it will not displace the newest Release.
- Rebuilding a version that already has a Release updates that Release in place (assets replaced with `--clobber`, title and notes refreshed); it does not create a duplicate Release or fail.

### Re-running a build

Re-running `Build Windows` for a core version that has already been built is safe and idempotent:

- If the Release tag already exists, the workflow updates that Release: `gh release upload --clobber` replaces the two assets, and `gh release edit` refreshes the title and notes. It does not create a duplicate Release and does not fail because the Release already exists.
- If the Release tag does not exist yet, the workflow creates it.
- If `Leadaxe/sing-box-lx` has a newer `v*-lx*` tag, the new core version gets a new Release tag and assets; older Releases remain unchanged.
- If `publish_release` is unchecked, the run only updates/creates the Actions artifact and does not touch any Release.
- Release creation and asset upload are separate steps: the release is created first, then the two assets are uploaded with `--clobber`, so an interrupted upload can be repaired by re-running. Transient GitHub API 5xx failures are retried up to 3 times, and stale draft releases left by an interrupted publish for the same tag are deleted before retrying.
- Every workflow run still creates its own Actions artifact entry (14-day retention), even when the Release is updated in place.

## Local build

Requirements on `PATH`:

- Go 1.27.x (or a version satisfying the lx core `go.mod`)
- .NET SDK 11.0.x
- Zig 0.17.1
- Visual Studio C++ build tools / Windows SDK (for NativeAOT)
- NSIS (`makensis`) only when building the installer

Put the lx core at the sibling path `../sing-box-lx` (the `ffi.json` package path is `../sing-box-lx/experimental/libbox`), then run:

```powershell
.\build-ci.ps1 -CoreDir ..\sing-box-lx -Architecture x64
```

The helper script builds libbox with `go tool sing-ffi`, copies the Windows native assets, and calls `Build.ps1`. It does not require `make`. The output is `build\SFW-win-x64` and `build\version.txt`.

For the installer, build `Installer/Support/InstallerSupport.csproj` and run `makensis` with `Installer/SFW.nsi` (see the workflow for the exact arguments).

## Windows notes

- `SFW-win-x64` is self-contained: the target PC does not need Go, Zig, .NET SDK, Visual Studio or VC++ redistributables.
- Installing/starting the Windows service requires administrator rights.
- The Windows service internal name is `sing-box-windows`, its Services display name is `sing-box for Windows`, and its process is `SFW.Service.exe` (file description `sing-box Service`). Stop it from Services or with `Stop-Service sing-box-windows` in an elevated PowerShell; ending it from Task Manager may be restarted by service recovery.
- User profiles/preferences live in `%APPDATA%\sing-box`; service data lives in `C:\ProgramData\sing-box-windows`.
- This build uses the same Windows service name (`sing-box-windows`), pipe name, data directories and single-instance identity as the official sing-box Windows GUI, so it cannot be installed or run side by side with the official installer. Choose one; back up `%APPDATA%\sing-box` and `C:\ProgramData\sing-box-windows` before switching.
