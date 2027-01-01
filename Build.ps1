param(
    [ValidateSet('x64', 'arm64')]
    [string] $Architecture = [System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString().ToLowerInvariant(),
    [ValidateSet('Debug', 'Release')]
    [string] $Configuration = 'Release',
    [string] $Version,
    [string] $CorePath
)

$ErrorActionPreference = 'Stop'
$rid = "win-$Architecture"
$output = Join-Path $PSScriptRoot "build/SFW-$rid"
$service = Join-Path $PSScriptRoot "build/Service-$rid"
$package = Join-Path $PSScriptRoot 'build/nuget/SagerNet.Libbox.0.0.0-local.nupkg'
if (!(Test-Path $package) -or !(Test-Path "$PSScriptRoot/build/native/$rid/libcronet.dll")) {
    throw 'Run build-sfw.ps1 to prepare the Windows native libraries.'
}
$cache = Join-Path $PSScriptRoot 'build/packages/sagernet.libbox/0.0.0-local'
if (Test-Path $cache) {
    Remove-Item -LiteralPath $cache -Recurse -Force
}

$propsPath = Join-Path $PSScriptRoot 'Directory.Build.props'
if (-not $CorePath) {
    if ($env:SING_BOX) {
        $CorePath = $env:SING_BOX
    } else {
        $CorePath = Join-Path $PSScriptRoot '..\sing-box-lx'
    }
}
if (-not $Version) {
    $resolvedCore = Resolve-Path -LiteralPath $CorePath -ErrorAction SilentlyContinue
    if ($resolvedCore) {
        $coreDir = $resolvedCore.Path
        $go = Get-Command go -ErrorAction SilentlyContinue
        if ($go) {
            try {
                $goVersion = & $go.Source -C $coreDir run ./cmd/internal/read_tag 2>$null
                if ($LASTEXITCODE -eq 0 -and $goVersion) {
                    $Version = ($goVersion | Select-Object -First 1).Trim()
                }
            } catch { }
        }
        if (-not $Version -or $Version -eq 'unknown') {
            $git = Get-Command git -ErrorAction SilentlyContinue
            if ($git) {
                try {
                    $gitVersion = & $git.Source -C $coreDir describe --tags --match 'v*' --exact-match 2>$null
                    if ($LASTEXITCODE -eq 0 -and $gitVersion) {
                        $Version = $gitVersion.Trim().TrimStart('v')
                    }
                } catch { }
            }
        }
    }
    if (-not $Version) {
        $Version = [regex]::Match([System.IO.File]::ReadAllText($propsPath), '<Version>(.*?)</Version>').Groups[1].Value
    }
}
if (-not $Version) {
    throw 'Unable to determine version. Pass -Version or make the core repository available.'
}
$propsContent = [System.IO.File]::ReadAllText($propsPath)
$updatedProps = [regex]::Replace($propsContent, '<Version>.*?</Version>', "<Version>$Version</Version>")
if ($updatedProps -ne $propsContent) {
    [System.IO.File]::WriteAllText($propsPath, $updatedProps, (New-Object System.Text.UTF8Encoding($false)))
}
Write-Host "Building SFW $Version ($Architecture, $Configuration)"

$properties = @("-p:Version=$Version")

dotnet publish "$PSScriptRoot/Service/Service.csproj" -c Release -r $rid -o $service @properties
if ($LASTEXITCODE) { exit $LASTEXITCODE }
dotnet publish "$PSScriptRoot/SFW/SFW.csproj" -c $Configuration -r $rid -o $output -p:RestoreForce=true "-p:PublishAot=$($Configuration -eq 'Release')" @properties
if ($LASTEXITCODE) { exit $LASTEXITCODE }
Copy-Item "$service/SFW.Service.exe" $output -Force
Join-Path $output 'SFW.exe'
