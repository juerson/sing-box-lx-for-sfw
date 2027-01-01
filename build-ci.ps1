param(
    [string] $CoreDir = (Join-Path (Split-Path $PSScriptRoot -Parent) 'sing-box-lx'),
    [string] $Version,
    [ValidateSet('x64', 'arm64')]
    [string] $Architecture = 'x64'
)

$ErrorActionPreference = 'Stop'
$guiDir = $PSScriptRoot
$env:CC = 'zig cc -target x86_64-windows-gnu'

foreach ($tool in @('go', 'dotnet', 'zig')) {
    if (-not (Get-Command $tool -ErrorAction SilentlyContinue)) {
        throw "Missing build tool: $tool. Add it to PATH first."
    }
}

if (-not (Test-Path -LiteralPath $CoreDir)) {
    throw "Core repository not found: $CoreDir"
}
$CoreDir = (Resolve-Path -LiteralPath $CoreDir).Path

if (-not $Version) {
    $goVersion = & go -C $CoreDir run ./cmd/internal/read_tag 2>$null
    if ($LASTEXITCODE -eq 0 -and $goVersion) {
        $Version = ($goVersion | Select-Object -First 1).Trim()
    }
    if (-not $Version -or $Version -eq 'unknown') {
        $gitVersion = & git -C $CoreDir describe --tags --match 'v*' --exact-match 2>$null
        if ($LASTEXITCODE -eq 0 -and $gitVersion) {
            $Version = $gitVersion.Trim().TrimStart('v')
        }
    }
}
if (-not $Version) {
    throw 'Unable to determine core version.'
}

function Get-GoListPath([string] $coreDir, [string[]] $goArgs, [string] $label) {
    $output = & go -C $coreDir @goArgs
    $code = $LASTEXITCODE
    if ($code -ne 0) { throw "Failed to locate $label (go list exit $code)" }
    $value = $output | Select-Object -First 1
    if (-not $value) { throw "Failed to locate $label (go list returned no path)" }
    return "$value".Trim()
}

function Copy-NativeAssets([string] $coreDir, [string] $guiDir) {
    $wintun = Get-GoListPath $coreDir @('list', '-f', '{{.Module.Dir}}', 'github.com/sagernet/sing-tun') 'sing-tun module'
    $usbip = Get-GoListPath $coreDir @('list', '-f', '{{.Module.Dir}}', 'github.com/sagernet/sing-usbip/driverassets') 'sing-usbip driver assets'

    foreach ($entry in @(@('amd64', 'win-x64'), @('arm64', 'win-arm64'))) {
        $arch = $entry[0]
        $rid = $entry[1]
        $dst = Join-Path $guiDir "build/native/$rid"
        $licenses = Join-Path $dst 'licenses'
        New-Item -ItemType Directory -Force -Path $dst, $licenses | Out-Null

        $cronet = Get-GoListPath $coreDir @('list', '-tags', 'with_purego', '-f', '{{.Dir}}', "github.com/sagernet/cronet-go/lib/windows_$arch") "cronet assets for $arch"
        Copy-Item -LiteralPath (Join-Path $cronet 'libcronet.dll') -Destination $dst -Force
        Copy-Item -LiteralPath (Join-Path $cronet 'LICENSE') -Destination (Join-Path $licenses 'cronet.txt') -Force

        Copy-Item -LiteralPath (Join-Path $wintun "internal/wintun/$arch/wintun.dll") -Destination $dst -Force
        Copy-Item -LiteralPath (Join-Path $wintun 'internal/wintun/LICENSE.txt') -Destination (Join-Path $licenses 'wintun.txt') -Force

        foreach ($driver in @('vboxusb', 'usbipvhci')) {
            $src = Join-Path $usbip "internal/$driver/assets/$arch"
            Get-ChildItem -LiteralPath $src -File |
                Where-Object { $_.Extension.ToLowerInvariant() -in '.sys', '.inf', '.cat' } |
                Copy-Item -Destination $dst -Force
        }
        Get-ChildItem -LiteralPath (Join-Path $usbip "internal/vboxusb/assets/$arch") -File |
            Where-Object { $_.Name -like '*.license' } |
            Copy-Item -Destination $licenses -Force
        Copy-Item -LiteralPath (Join-Path $usbip 'internal/usbipvhci/assets/LICENSE.txt') -Destination (Join-Path $licenses 'usbip-win2.txt') -Force
    }

    Copy-Item -LiteralPath (Join-Path $coreDir 'common/windivert/assets/WinDivert64.sys') -Destination (Join-Path $guiDir 'build/native/win-x64') -Force
    Copy-Item -LiteralPath (Join-Path $coreDir 'common/windivert/assets/LICENSE.txt') -Destination (Join-Path $guiDir 'build/native/win-x64/licenses/WinDivert.txt') -Force
}

Write-Host "==> Core version: $Version"
Write-Host '==> Building libbox'
$buildDir = Join-Path $guiDir 'build'
$ffiPath = Join-Path $guiDir 'ffi.json'
Push-Location $CoreDir
try {
    & go tool sing-ffi build $ffiPath --platform windows --set "VERSION=$Version" --set "OUT=$buildDir"
    if ($LASTEXITCODE -ne 0) { throw 'sing-ffi build failed' }
} finally {
    Pop-Location
}

Write-Host '==> Copying native assets'
Copy-NativeAssets $CoreDir $guiDir

Write-Host "==> Publishing SFW $Version"
& powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $guiDir 'Build.ps1') -Architecture $Architecture -Version $Version -CorePath $CoreDir
if ($LASTEXITCODE -ne 0) { throw 'SFW build failed' }

New-Item -ItemType Directory -Force -Path $buildDir | Out-Null
Set-Content -LiteralPath (Join-Path $buildDir 'version.txt') -Value $Version -NoNewline -Encoding ascii
$output = Join-Path $guiDir "build/SFW-win-$Architecture"
Write-Host "==> Done: $output"
& (Join-Path $output 'SFW.Service.exe') version
