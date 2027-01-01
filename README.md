# sing-box-lx for Windows

Unofficial Windows GUI build for the `sing-box-lx` core. This repository contains the Windows GUI source and lx compatibility patches; the core source is fetched from the upstream lx repository at build time and is not stored in this repository.

## Sources and license

- GUI upstream: <https://github.com/SagerNet/sing-box-for-windows>
- lx core upstream: <https://github.com/Leadaxe/sing-box-lx>
- License: GNU General Public License v3.0, see [LICENSE](LICENSE) and the full text in [COPYING](COPYING).

This is an unofficial modified build and is not affiliated with or endorsed by SagerNet. The GUI includes the lx compatibility changes (lx build tags, lx command API compatibility, and full outbound group fetching) on top of the upstream Windows GUI.

When distributing binaries built from this repository, the corresponding source for the GUI (this repository) and the lx core (the exact `sing-box-lx` tag shown in the release notes) is available at the links above. The build workflow adds these source links and license information to every GitHub Release.

## Automated builds

GitHub Actions workflow: [`.github/workflows/build.yml`](.github/workflows/build.yml)

- Runner: `windows-latest` (Windows is required for the WinUI/WindowsAppSDK NativeAOT GUI and NSIS installer).
- Core version: by default the workflow resolves the latest `v*-lx*` tag from `Leadaxe/sing-box-lx` and checks out that exact tag. A specific tag can be supplied with the `core_tag` workflow input; this input selects the core source, not the Release tag. Using a tag instead of a moving branch keeps the core source and displayed version reproducible.
- Version number: read from the checked-out core with `go run ./cmd/internal/read_tag`; the same version is passed to libbox (`constant.Version`) and to the GUI/Service (`Directory.Build.props` and `-p:Version`).
- Release: manual runs publish a GitHub Release by default (`publish_release` is checked). The Release tag is `v<core version>` (for example `v1.15.0-lx.1-rc.18`), the title includes the core version, and the notes list the exact lx core tag, core version, core/GUI source links and license. Uncheck `publish_release` to only upload workflow artifacts.
- Runner cleanup: GitHub-hosted runners are temporary; source checkouts and build files are discarded when the job finishes. Only uploaded artifacts and GitHub Release assets are kept.

### Triggering a build

1. **Manual build**: Actions → `Build Windows` → Run workflow.
   - `core_tag`: optional core tag, e.g. `v1.15.0-lx.1-rc.18`; leave empty to automatically use the latest `v*-lx*` tag. This is not the Release tag.
   - `publish_release`: checked by default to create/update a GitHub Release; uncheck to only upload workflow artifacts (14 days retention).
2. **Tag release**: push a tag matching `v*` in this repository. The workflow builds the latest lx core tag and publishes a GitHub Release for the pushed tag.

Release assets:

- `sing-box-lx-<version>-x64-setup.exe` — NSIS installer (installs the Windows service, shortcuts and uninstaller; requires administrator rights).
- `sing-box-lx-<version>-x64-portable.zip` — portable `SFW-win-x64` folder (self-contained; service installation still requires administrator rights).

Each Release body includes the lx core tag and version, the exact core source link (`https://github.com/Leadaxe/sing-box-lx/tree/<core-tag>`), the GUI source link, asset descriptions and the GPLv3 notice.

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
- User profiles/preferences live in `%APPDATA%\sing-box`; service data lives in `C:\ProgramData\sing-box-windows`.
- This build uses the same Windows service name (`sing-box-windows`), pipe name, data directories and single-instance identity as the official sing-box Windows GUI, so it cannot be installed or run side by side with the official installer. Choose one; back up `%APPDATA%\sing-box` and `C:\ProgramData\sing-box-windows` before switching.
