param(
    [Parameter(Mandatory = $true)]
    [string] $CoreDir,
    [string] $CoreTag = '',
    [string] $RepoUrl = 'https://github.com/Leadaxe/sing-box-lx.git',
    [string] $MinCoreVersion = '1.15.0-lx.1-rc.16'
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false

function Compare-SemVer {
    param(
        [Parameter(Mandatory = $true)]
        [string] $Left,
        [Parameter(Mandatory = $true)]
        [string] $Right
    )

    $l = $Left.Trim().TrimStart('v')
    $r = $Right.Trim().TrimStart('v')
    $l = ($l -split '\+', 2)[0]
    $r = ($r -split '\+', 2)[0]

    $lPre = ''
    $rPre = ''
    if ($l.Contains('-')) {
        $lPre = $l.Substring($l.IndexOf('-') + 1)
        $l = $l.Substring(0, $l.IndexOf('-'))
    }
    if ($r.Contains('-')) {
        $rPre = $r.Substring($r.IndexOf('-') + 1)
        $r = $r.Substring(0, $r.IndexOf('-'))
    }

    $lv = [version]$l
    $rv = [version]$r
    if ($lv -lt $rv) { return -1 }
    if ($lv -gt $rv) { return 1 }
    if (-not $lPre -and -not $rPre) { return 0 }
    if (-not $lPre) { return 1 }
    if (-not $rPre) { return -1 }

    $li = @($lPre -split '\.')
    $ri = @($rPre -split '\.')
    $count = [Math]::Max($li.Count, $ri.Count)
    for ($i = 0; $i -lt $count; $i++) {
        if ($i -ge $li.Count) { return -1 }
        if ($i -ge $ri.Count) { return 1 }
        $x = $li[$i]
        $y = $ri[$i]
        $xNum = $x -match '^\d+$'
        $yNum = $y -match '^\d+$'
        if ($xNum -and $yNum) {
            $xi = [long]$x
            $yi = [long]$y
            if ($xi -lt $yi) { return -1 }
            if ($xi -gt $yi) { return 1 }
        } elseif ($xNum) {
            return -1
        } elseif ($yNum) {
            return 1
        } else {
            $cmp = [string]::Compare($x, $y, [StringComparison]::Ordinal)
            if ($cmp -lt 0) { return -1 }
            if ($cmp -gt 0) { return 1 }
        }
    }
    return 0
}

$lines = & git ls-remote --tags --refs --sort=-v:refname $RepoUrl 'refs/tags/v*-lx*'
if ($LASTEXITCODE -ne 0 -or -not $lines) {
    throw 'Unable to list sing-box-lx tags'
}
$tags = @($lines | ForEach-Object { ($_ -replace '^.*refs/tags/', '').Trim() } | Where-Object { $_ })
if ($tags.Count -eq 0) {
    throw 'No v*-lx* tags found in sing-box-lx repository'
}
$latestTag = $tags[0]

$requested = $CoreTag.Trim()
if (-not $requested) {
    $coreRef = $latestTag
} else {
    if (-not $requested.StartsWith('v')) {
        $requested = "v$requested"
    }
    if ($requested -notmatch '^v\d+\.\d+\.\d+-lx') {
        throw "Core tag '$requested' is not a sing-box-lx tag (expected v*-lx*)"
    }
    if ($tags -notcontains $requested) {
        $recent = ($tags | Select-Object -First 8) -join ', '
        throw "Core tag '$requested' does not exist in $RepoUrl. Recent tags: $recent"
    }
    $coreRef = $requested
}

$tagVersion = $coreRef.TrimStart('v')
if ((Compare-SemVer $tagVersion $MinCoreVersion) -lt 0) {
    throw "Core tag '$coreRef' is lower than the GUI minimum core version '$MinCoreVersion'"
}
$isLatest = ($coreRef -eq $latestTag)

if (Test-Path -LiteralPath $CoreDir) {
    Remove-Item -LiteralPath $CoreDir -Recurse -Force
}
& git clone --branch $coreRef $RepoUrl $CoreDir
if ($LASTEXITCODE -ne 0) {
    throw "git clone failed for $coreRef"
}
& git -C $CoreDir submodule update --init --force submodules/wireguard-go submodules/sing-tun submodules/utls submodules/sing-wireguard submodules/sing-tailscale
if ($LASTEXITCODE -ne 0) {
    throw 'git submodule update failed'
}

$version = (& go -C $CoreDir run ./cmd/internal/read_tag | Select-Object -First 1).Trim()
if ($LASTEXITCODE -ne 0 -or -not $version -or $version -eq 'unknown') {
    throw 'Unable to determine core version'
}
if ((Compare-SemVer $version $MinCoreVersion) -lt 0) {
    throw "Core version '$version' is lower than the GUI minimum core version '$MinCoreVersion'"
}
if ("v$version" -ne $coreRef) {
    throw "Core version '$version' from read_tag does not match requested tag '$coreRef'"
}

if ($env:GITHUB_OUTPUT) {
    [System.IO.File]::AppendAllText($env:GITHUB_OUTPUT, "core_ref=$coreRef`n")
    [System.IO.File]::AppendAllText($env:GITHUB_OUTPUT, "version=$version`n")
    [System.IO.File]::AppendAllText($env:GITHUB_OUTPUT, "is_latest=$($isLatest.ToString().ToLowerInvariant())`n")
}
Write-Host "Using sing-box-lx ref: $coreRef"
Write-Host "Core version: $version"
Write-Host "Is latest upstream lx tag: $isLatest"
