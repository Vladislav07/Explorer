[CmdletBinding()]
param(
    [ValidateSet('Release', 'Debug')]
    [string]$Configuration = 'Release',

    # Optional target package root. Default: <RepoRoot>\artifacts\package\SolidPilot
    # Must pass strict path safety and ownership-marker checks before any cleanup occurs.
    [string]$PackageRoot = ''
)

$ErrorActionPreference = 'Stop'
$ConfirmPreference = 'None'

# ---------------------------------------------------------------------------
# Constants and tiny helpers (no secrets, no registry writes, no COM, no CM)
# ---------------------------------------------------------------------------

$script:MarkerFileName = '.solidpilot-package.marker'
$script:MarkerContent = 'SolidPilot P-4.2 deployment package owned output - safe to recreate'
$script:Utf8NoBom = New-Object System.Text.UTF8Encoding($false)

# Fallback reference list; script ALWAYS parses RequiredPublishFiles from BridgeProcessController.cs
# and refuses to proceed if parsed list differs from this expectation (documents sync requirement explicitly).
$script:ExpectedBridgeRequiredFiles = @(
    'SolidPilot.Pil.Bridge.exe',
    'SolidPilot.Pil.Bridge.dll',
    'SolidPilot.Pil.Bridge.runtimeconfig.json',
    'SolidPilot.Pil.Bridge.deps.json',
    'SolidPilot.Contracts.dll'
)

$script:RequiredHostPublishFiles = @(
    'SolidPilot.ApplicationHost.exe',
    'SolidPilot.ApplicationHost.dll',
    'SolidPilot.ApplicationHost.deps.json',
    'SolidPilot.ApplicationHost.runtimeconfig.json'
)

function Write-Step([string]$message) {
    Write-Output ('[' + (Get-Date).ToUniversalTime().ToString('HH:mm:ss.fff') + ' UTC] ' + $message)
}

function Get-Sha256Hex([string]$path) {
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
        throw "SHA-256 requested for missing file: $path"
    }
    $h = Get-FileHash -LiteralPath $path -Algorithm SHA256
    return $h.Hash.ToLowerInvariant()
}

function Get-RelativeFilesMap([string]$rootDir) {
    $map = @{}
    $rootFull = [IO.Path]::GetFullPath($rootDir).TrimEnd('\') + '\'
    $files = Get-ChildItem -LiteralPath $rootDir -Recurse -File -Force
    foreach ($f in $files) {
        $rel = $f.FullName.Substring($rootFull.Length).Replace('\', '/')
        $map[$rel] = $f.FullName
    }
    return $map
}

function Copy-RelativeMap([hashtable]$filesMap, [string]$dstRoot) {
    foreach ($rel in ($filesMap.Keys | Sort-Object)) {
        $src = $filesMap[$rel]
        $dst = Join-Path $dstRoot ($rel.Replace('/', '\'))
        $parent = Split-Path -Parent $dst
        if (-not (Test-Path -LiteralPath $parent)) {
            New-Item -ItemType Directory -Path $parent -Force | Out-Null
        }
        [IO.File]::Copy($src, $dst, $true)
    }
}

function Find-VsMsBuild {
    $vsWhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    if (Test-Path -LiteralPath $vsWhere) {
        $found = & $vsWhere -latest -products '*' -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Bin\MSBuild.exe' 2>$null
        if ($LASTEXITCODE -eq 0 -and $found) {
            foreach ($p in @($found)) {
                if ($p -and (Test-Path -LiteralPath $p)) { return [string]$p }
            }
        }
    }
    $fallback = 'C:\Program Files\Microsoft Visual Studio\18\Community\MSBuild\Current\Bin\MSBuild.exe'
    if (Test-Path -LiteralPath $fallback) { return $fallback }
    throw 'Visual Studio MSBuild.exe not found (required only to build WPF net48 SolidPilot.UI.exe).'
}

function Get-OwnershipMarkerPath([string]$targetFull) {
    # Marker is stored NEXT TO the owned folder in its parent directory so package root contains only deliverables.
    $parent = Split-Path -Parent $targetFull
    $leaf = Split-Path -Leaf $targetFull
    return (Join-Path $parent ('.' + $leaf + $script:MarkerFileName))
}

function Test-ReparsePointAttribute([string]$path) {
    # [IO.File]::GetAttributes reads attributes of the path item ITSELF without traversing into directory targets
    # (returns 'Directory, ReparsePoint' for junctions). Non-existent path -> false (link target missing does not matter
    # here: File.GetAttributes throws FileNotFoundException ONLY when path item itself is absent; unexpected IO/access
    # failures fail closed with throw so cleanup never proceeds under uncertainty).
    try {
        $attrs = [IO.File]::GetAttributes($path)
        return (($attrs -band [IO.FileAttributes]::ReparsePoint) -ne 0)
    }
    catch [IO.FileNotFoundException] { return $false }
    catch [IO.DirectoryNotFoundException] { return $false }
    catch {
        throw "Reparse-point safety check failed reading attributes of '$path': $($_.Exception.Message)"
    }
}

function Assert-PackageRootReparseSafe([string]$targetFull, [string]$allowedRoot) {
    # Refuses (throws) on ANY reparse point among:
    # 1) PackageRoot itself (if existing);
    # 2) existing path components of PackageRoot from allowedRoot (inclusive) down to PackageRoot (inclusive);
    # 3) parent directory containing the ownership marker;
    # 4) ownership marker itself, if it already exists.
    # Never follows a reparse point to perform cleanup; pure fail-before-touch check.
    $full = [IO.Path]::GetFullPath($targetFull).TrimEnd('\')
    $root = [IO.Path]::GetFullPath($allowedRoot).TrimEnd('\')
    if (-not $full.StartsWith(($root + '\'), [StringComparison]::OrdinalIgnoreCase)) {
        throw "Reparse-point check precondition failed: target is not inside allowed root ($root): $full"
    }

    $rel = $full.Substring($root.Length).TrimStart('\')
    $segments = $rel.Split([char[]]@('\'), [StringSplitOptions]::RemoveEmptyEntries)
    $current = $root
    $pathsToCheck = New-Object System.Collections.Generic.List[string]
    $pathsToCheck.Add($current)
    foreach ($seg in $segments) {
        $current = Join-Path $current $seg
        $pathsToCheck.Add($current)
    }

    foreach ($p in $pathsToCheck) {
        if (Test-ReparsePointAttribute $p) {
            throw "REFUSING PackageRoot reparse point (junction/symlink) at path component '$p'. No cleanup or file writes performed."
        }
    }

    $markerPath = Get-OwnershipMarkerPath $full
    $markerParent = [IO.Path]::GetFullPath((Split-Path -Parent $markerPath)).TrimEnd('\')
    if (Test-ReparsePointAttribute $markerParent) {
        throw "REFUSING PackageRoot: ownership-marker parent directory is a reparse point: $markerParent. No cleanup or file writes performed."
    }

    if (Test-ReparsePointAttribute $markerPath) {
        throw "REFUSING PackageRoot: existing ownership marker is a reparse point (symlink): $markerPath. No overwrite or cleanup performed."
    }
}

function Assert-SafePackagePath([string]$targetPath, [string]$repoRoot, [string]$tempRoot) {
    if ([string]::IsNullOrWhiteSpace($targetPath)) { throw 'PackageRoot is empty.' }
    $full = [IO.Path]::GetFullPath($targetPath).TrimEnd('\')
    $repoFull = [IO.Path]::GetFullPath($repoRoot).TrimEnd('\')
    $tempFull = [IO.Path]::GetFullPath($tempRoot).TrimEnd('\')
    $artifactsFull = Join-Path $repoFull 'artifacts'

    # Never allow drive roots or very short paths
    if ($full.Length -lt 8 -or $full -eq [IO.Path]::GetPathRoot($full).TrimEnd('\')) {
        throw "Unsafe PackageRoot (root/short path refused): $full"
    }

    # Never allow reserved top-level and build-output directories
    $forbiddenExact = @(
        $repoFull,
        $artifactsFull,
        (Join-Path $artifactsFull 'package'),
        (Join-Path $repoFull 'src'),
        (Join-Path $repoFull 'integrations'),
        (Join-Path $repoFull '.git'),
        $tempFull,
        [IO.Path]::GetFullPath($env:USERPROFILE).TrimEnd('\'),
        [IO.Path]::GetFullPath($env:LOCALAPPDATA).TrimEnd('\'),
        [IO.Path]::GetFullPath($env:LOCALAPPDATA + '\SolidPilot').TrimEnd('\')
    )
    foreach ($bad in $forbiddenExact) {
        if ([string]::Equals($full, [IO.Path]::GetFullPath($bad).TrimEnd('\'), [StringComparison]::OrdinalIgnoreCase)) {
            throw "Refusing PackageRoot equal to protected directory: $full"
        }
    }

    $lower = $full.ToLowerInvariant()
    foreach ($seg in @('\src\', '\bin\', '\obj\', '\.git\', '\packages\')) {
        if ($lower.Contains($seg) -or $lower.EndsWith($seg.TrimEnd('\'))) {
            throw "Refusing PackageRoot inside or equal to source/build directory ($seg): $full"
        }
    }

    # Allowed ONLY strictly inside <RepoRoot>\artifacts\ OR strictly inside %TEMP% (for isolated tests)
    $underArtifacts = $full.StartsWith(($artifactsFull + '\'), [StringComparison]::OrdinalIgnoreCase)
    $underTemp = $full.StartsWith(($tempFull + '\'), [StringComparison]::OrdinalIgnoreCase)
    if (-not ($underArtifacts -or $underTemp)) {
        throw "Refusing PackageRoot outside allowed roots (<RepoRoot>\artifacts or %TEMP%): $full"
    }

    $leaf = Split-Path -Leaf $full
    if (@('artifacts', 'package', '_staging', 'publish', 'bin', 'obj', 'src') -contains $leaf.ToLowerInvariant()) {
        throw "Refusing reserved leaf folder name for PackageRoot: $full"
    }

    # Early reparse-point refusal BEFORE any publish/copy/cleanup work in main workflow.
    if ($underArtifacts) { $allowedRoot = $artifactsFull } else { $allowedRoot = $tempFull }
    Assert-PackageRootReparseSafe $full $allowedRoot

    return $full
}

function Reset-OwnedPackageDirectory([string]$targetFull) {
    $targetFull = [IO.Path]::GetFullPath($targetFull).TrimEnd('\')
    # Immediate pre-destructive re-verification (also guards against reparse points appearing after early check):
    # checks target itself, parent dir holding the marker and the marker file itself before ANY removal/write.
    Assert-PackageRootReparseSafe $targetFull (Split-Path -Parent $targetFull)

    $markerPath = Get-OwnershipMarkerPath $targetFull
    if (Test-Path -LiteralPath $targetFull) {
        $item = Get-Item -LiteralPath $targetFull -Force
        if (-not $item.PSIsContainer) {
            throw "PackageRoot exists and is a FILE (refusing to touch): $targetFull"
        }
        $children = @(Get-ChildItem -LiteralPath $targetFull -Force)
        if ($children.Count -gt 0) {
            if (-not (Test-Path -LiteralPath $markerPath -PathType Leaf)) {
                throw "REFUSING TO CLEAN non-empty PackageRoot without ownership marker ($markerPath). No files were deleted: $targetFull"
            }
            $raw = (Get-Content -LiteralPath $markerPath -Raw).Trim()
            if ($raw -ne $script:MarkerContent) {
                throw "REFUSING TO CLEAN PackageRoot with mismatched ownership marker. No files were deleted: $targetFull"
            }
            Write-Step "Ownership marker verified; cleaning ONLY contents of owned package folder: $targetFull"
            foreach ($child in $children) {
                Remove-Item -LiteralPath $child.FullName -Recurse -Force -ErrorAction Stop
            }
        } else {
            Write-Step "Existing PackageRoot is empty; using it without deletion: $targetFull"
        }
    } else {
        New-Item -ItemType Directory -Path $targetFull -Force | Out-Null
        Write-Step "Created new PackageRoot directory: $targetFull"
    }

    $parent = Split-Path -Parent $markerPath
    if (-not (Test-Path -LiteralPath $parent)) {
        New-Item -ItemType Directory -Path $parent -Force | Out-Null
    }
    [IO.File]::WriteAllText($markerPath, ($script:MarkerContent + "`n"), $script:Utf8NoBom)
}

function Get-HostRequiredFilesFromSource([string]$controllerCsPath) {
    if (-not (Test-Path -LiteralPath $controllerCsPath -PathType Leaf)) {
        throw "BridgeProcessController.cs not found: $controllerCsPath"
    }
    $src = Get-Content -LiteralPath $controllerCsPath -Raw
    $m = [regex]::Match($src, 'RequiredPublishFiles\s*=\s*(?:new\s*\[\s*\]\s*)?\{(?<body>[^}]*)\}')
    if (-not $m.Success) {
        throw "Could not parse RequiredPublishFiles array from BridgeProcessController.cs."
    }
    $matches = [regex]::Matches($m.Groups['body'].Value, '"([^"]+)"')
    $parsed = @()
    foreach ($mm in $matches) { $parsed += $mm.Groups[1].Value }

    if ($parsed.Count -ne 5) {
        throw "Parsed RequiredPublishFiles count is $($parsed.Count), expected 5. Refusing until packaging expectations are reviewed."
    }
    $expected = $script:ExpectedBridgeRequiredFiles
    for ($i = 0; $i -lt 5; $i++) {
        if ($parsed[$i] -ne $expected[$i]) {
            throw "RequiredPublishFiles mismatch at index ${i}: source='$($parsed[$i])' vs script expected='$($expected[$i])'. Update script list in sync with Host."
        }
    }
    return ,$parsed
}

# ---------------------------------------------------------------------------
# Main workflow (fail-fast, explicit exit codes)
# ---------------------------------------------------------------------------

$runStage = $null
$exitCode = 0
try {
    $repoRoot = Split-Path -Parent $PSScriptRoot
    if (-not (Test-Path -LiteralPath (Join-Path $repoRoot 'SolidPilot.sln'))) {
        throw "Script is not located in <RepoRoot>\scripts\: SolidPilot.sln not found above $PSScriptRoot"
    }

    if ([string]::IsNullOrWhiteSpace($PackageRoot)) {
        $PackageRoot = Join-Path $repoRoot 'artifacts\package\SolidPilot'
    }
    $targetFull = Assert-SafePackagePath $PackageRoot $repoRoot $env:TEMP

    $hostProj = Join-Path $repoRoot 'src\SolidPilot.ApplicationHost\SolidPilot.ApplicationHost.csproj'
    $bridgeProj = Join-Path $repoRoot 'integrations\solidworks\bridge\SolidPilot.Pil.Bridge.csproj'
    $uiProj = Join-Path $repoRoot 'src\SolidPilot.UI\SolidPilot.UI.csproj'
    $controllerCs = Join-Path $repoRoot 'src\SolidPilot.ApplicationHost\Integration\BridgeProcessController.cs'
    foreach ($p in @($hostProj, $bridgeProj, $uiProj, $controllerCs)) {
        if (-not (Test-Path -LiteralPath $p -PathType Leaf)) { throw "Required project/source file missing: $p" }
    }

    $dotnet = (Get-Command dotnet -ErrorAction Stop).Source
    $msbuild = Find-VsMsBuild

    Write-Step '=== P-4.2 Deployment Package staging start ==='
    Write-Step "RepoRoot: $repoRoot"
    Write-Step "PackageRoot: $targetFull"
    Write-Step "Configuration: $Configuration"
    $sdkVer = (& $dotnet --version 2>&1 | Out-String).Trim()
    $msbVer = (& $msbuild -version -nologo 2>&1 | Out-String).Trim()
    Write-Step "dotnet SDK: $sdkVer | dotnet path: $dotnet"
    Write-Step "VS MSBuild: $msbVer"

    # Step 1: Host publish via dotnet publish into isolated per-run staging (never Host bin, never shared publish)
    $stagingBase = Join-Path $repoRoot 'artifacts\package\_staging'
    if (-not (Test-Path -LiteralPath $stagingBase)) {
        New-Item -ItemType Directory -Path $stagingBase -Force | Out-Null
    }
    $runStage = Join-Path $stagingBase ([Guid]::NewGuid().ToString('N'))
    $hostPub = Join-Path $runStage 'host-publish'
    $bridgePub = Join-Path $runStage 'bridge-publish'
    New-Item -ItemType Directory -Path $hostPub -Force | Out-Null
    New-Item -ItemType Directory -Path $bridgePub -Force | Out-Null

    Write-Step '--- Stage 1/6: dotnet publish ApplicationHost (framework-dependent net10.0) ---'
    & $dotnet publish $hostProj -c $Configuration --ignore-failed-sources --disable-build-servers -o $hostPub
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish ApplicationHost failed with exit code $LASTEXITCODE" }
    foreach ($name in $script:RequiredHostPublishFiles) {
        if (-not (Test-Path -LiteralPath (Join-Path $hostPub $name) -PathType Leaf)) {
            throw "Host publish output missing expected file: $name"
        }
    }
    Write-Step 'Host publish succeeded (exit code 0).'

    # Step 2: Bridge publish via standard dotnet publish (framework-dependent, NO -r, NO self-contained)
    Write-Step '--- Stage 2/6: dotnet publish Bridge G-5 (framework-dependent net10.0) ---'
    & $dotnet publish $bridgeProj -c $Configuration --ignore-failed-sources --disable-build-servers -o $bridgePub
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish Bridge failed with exit code $LASTEXITCODE" }

    $bridgeRtPath = Join-Path $bridgePub 'SolidPilot.Pil.Bridge.runtimeconfig.json'
    if (-not (Test-Path -LiteralPath $bridgeRtPath -PathType Leaf)) { throw 'Bridge runtimeconfig.json missing after publish' }
    $bridgeRt = Get-Content -LiteralPath $bridgeRtPath -Raw | ConvertFrom-Json
    $bridgeTfm = [string]$bridgeRt.runtimeOptions.tfm
    Write-Step "Bridge runtimeconfig tfm: $bridgeTfm"
    if ($bridgeTfm -notmatch 'net10\.0') { throw "Unexpected Bridge runtimeconfig target framework: $bridgeTfm" }
    foreach ($selfContainedFile in @('hostfxr.dll', 'hostpolicy.dll', 'coreclr.dll')) {
        if (Test-Path -LiteralPath (Join-Path $bridgePub $selfContainedFile)) {
            throw "Self-contained runtime file found in Bridge publish ($selfContainedFile) -- Bridge must stay framework-dependent."
        }
    }

    # Step 3: Build WPF UI Release (solidpilot.ui.exe at package root per task structure)
    Write-Step '--- Stage 3/6: VS MSBuild SolidPilot.UI.csproj (net48 WPF Release build for SolidPilot.UI.exe) ---'
    & $msbuild $uiProj '/t:Build' "/p:Configuration=$Configuration" '/m:1' '/nologo' '/v:minimal'
    if ($LASTEXITCODE -ne 0) { throw "MSBuild UI build failed with exit code $LASTEXITCODE" }
    $uiBinDir = Join-Path (Split-Path -Parent $uiProj) "bin\$Configuration"
    $uiExe = Join-Path $uiBinDir 'SolidPilot.UI.exe'
    if (-not (Test-Path -LiteralPath $uiExe -PathType Leaf)) { throw "Built SolidPilot.UI.exe not found: $uiExe" }

    # Step 4: Safe cleanup of ONLY owned package directory and staging copy of outputs
    Write-Step '--- Stage 4/6: Safe package staging copy ---'
    Reset-OwnedPackageDirectory $targetFull

    $hostMap = Get-RelativeFilesMap $hostPub
    Copy-RelativeMap $hostMap $targetFull
    Write-Step "Copied Host publish output files: $($hostMap.Count)"

    $pkgBridgeDir = Join-Path $targetFull 'integrations\solidworks\bridge'
    New-Item -ItemType Directory -Path $pkgBridgeDir -Force | Out-Null
    $bridgeMap = Get-RelativeFilesMap $bridgePub
    Copy-RelativeMap $bridgeMap $pkgBridgeDir
    Write-Step "Copied full Bridge publish output files: $($bridgeMap.Count) -> $pkgBridgeDir"

    # Merge UI Release output into package root; never overwrite a Host file if hashes differ (Fail-Closed).
    $uiCopied = 0
    $uiSkippedIdentical = 0
    foreach ($f in @(Get-ChildItem -LiteralPath $uiBinDir -File -Force | Where-Object { $_.Name -ne '.solidpilot-package.marker' })) {
        $dst = Join-Path $targetFull $f.Name
        if (Test-Path -LiteralPath $dst -PathType Leaf) {
            $h1 = Get-Sha256Hex $f.FullName
            $h2 = Get-Sha256Hex $dst
            if ($h1 -eq $h2) {
                $uiSkippedIdentical++
                Write-Step "UI file '$($f.Name)' identical to Host-staged copy (SHA-256 match) -- kept single copy."
                continue
            }
            throw "UI file '$($f.Name)' SHA-256 differs from staged Host file ($h1 vs $h2) -- refusing to overwrite Host output in flat package root."
        }
        [IO.File]::Copy($f.FullName, $dst, $false)
        $uiCopied++
    }
    Write-Step "UI files copied to package root: $uiCopied (identical shared files skipped: $uiSkippedIdentical)"

    # Step 5: Mandatory package checks (section 4.3)
    Write-Step '--- Stage 5/6: Package verification ---'

    # (2) Five required Bridge files from Host RequiredPublishFiles source of truth:
    $requiredFive = Get-HostRequiredFilesFromSource $controllerCs
    foreach ($name in $requiredFive) {
        $p = Join-Path $pkgBridgeDir $name
        if (-not (Test-Path -LiteralPath $p -PathType Leaf)) {
            throw "Package check failed: required Bridge file missing at staged path: $p"
        }
        Write-Step "Required Bridge file present: $name (size=$((Get-Item -LiteralPath $p).Length) bytes)"
    }

    # (3) + (5) Full Bridge output completeness and SHA-256 per-file integrity comparison:
    $stagedBridgeMap = Get-RelativeFilesMap $pkgBridgeDir
    $missingInPkg = @($bridgeMap.Keys | Where-Object { -not $stagedBridgeMap.ContainsKey($_) })
    $extraInPkg = @($stagedBridgeMap.Keys | Where-Object { -not $bridgeMap.ContainsKey($_) })
    if ($missingInPkg.Count -gt 0 -or $extraInPkg.Count -gt 0) {
        foreach ($mItem in $missingInPkg) { Write-Error ("Missing in staged Bridge: " + $mItem) -ErrorAction Continue }
        foreach ($eItem in $extraInPkg) { Write-Error ("Extra in staged Bridge: " + $eItem) -ErrorAction Continue }
        throw "Bridge publish file-set mismatch between source publish and staged package."
    }

    $mismatches = New-Object System.Collections.Generic.List[string]
    $manifestLines = New-Object System.Collections.Generic.List[string]
    $sortedRelPaths = @($bridgeMap.Keys | Sort-Object { $_ } )
    # Deterministic ordinal sort of relative paths:
    [Array]::Sort($sortedRelPaths, [StringComparer]::Ordinal)

    foreach ($rel in $sortedRelPaths) {
        $srcFile = $bridgeMap[$rel]
        $dstFile = $stagedBridgeMap[$rel]
        $sHash = Get-Sha256Hex $srcFile
        $dHash = Get-Sha256Hex $dstFile
        if ($sHash -ne $dHash) {
            $mismatches.Add("$rel : source=$sHash staged=$dHash")
            [Console]::Error.WriteLine("SHA-256 MISMATCH: $rel source=$sHash staged=$dHash")
        }
        $pkgRel = "integrations/solidworks/bridge/$rel"
        $manifestLines.Add("$dHash  $pkgRel")
    }

    if ($mismatches.Count -gt 0) {
        throw "SHA-256 comparison failed for $($mismatches.Count) Bridge file(s); package preparation FAILED."
    }
    Write-Step "SHA-256 verified equal for ALL $($sortedRelPaths.Count) Bridge files (0 mismatches; file-set match: 0 missing, 0 extra)."

    # (4) Relative layout verification (Host exe dir -> integrations/solidworks/bridge)
    $hostExeInPkg = Join-Path $targetFull 'SolidPilot.ApplicationHost.exe'
    $uiExeInPkg = Join-Path $targetFull 'SolidPilot.UI.exe'
    if (-not (Test-Path -LiteralPath $hostExeInPkg -PathType Leaf)) { throw "Package root lacks SolidPilot.ApplicationHost.exe" }
    if (-not (Test-Path -LiteralPath $uiExeInPkg -PathType Leaf)) { throw "Package root lacks SolidPilot.UI.exe" }
    $hostDirInPkg = [IO.Path]::GetFullPath((Split-Path -Parent $hostExeInPkg))
    $expectedBridgeExeFromHost = [IO.Path]::GetFullPath((Join-Path $hostDirInPkg 'integrations\solidworks\bridge\SolidPilot.Pil.Bridge.exe'))
    $actualBridgeExeInPkg = [IO.Path]::GetFullPath((Join-Path $pkgBridgeDir 'SolidPilot.Pil.Bridge.exe'))
    if (-not [string]::Equals($expectedBridgeExeFromHost, $actualBridgeExeInPkg, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Relative Bridge path mismatch from Host directory: expected=$expectedBridgeExeFromHost actual=$actualBridgeExeInPkg"
    }
    $pkgPrefix = $targetFull + '\'
    if (-not $actualBridgeExeInPkg.StartsWith($pkgPrefix, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Bridge path escaped PackageRoot."
    }
    Write-Step "Relative layout verified: HostDir=$hostDirInPkg -> BridgeExe=$actualBridgeExeInPkg"

    # Manifest (sorted relative paths + SHA-256, UTF-8 without BOM, LF newlines -> repeatable byte content)
    $manifestPath = Join-Path $targetFull 'bridge-publish-manifest.sha256'
    $manifestBody = ($manifestLines -join "`n") + "`n"
    [IO.File]::WriteAllText($manifestPath, $manifestBody, $script:Utf8NoBom)
    $manifestHash = Get-Sha256Hex $manifestPath
    Write-Step "Manifest written: $manifestPath (SHA-256=$manifestHash)"

    Write-Step '--- Stage 6/6: Summary ---'
    $allPkgFiles = @(Get-ChildItem -LiteralPath $targetFull -Recurse -File -Force)
    Write-Step "Package files total (incl. manifest): $($allPkgFiles.Count); Bridge publish files: $($bridgeMap.Count); Host publish files: $($hostMap.Count)"
    Write-Step "Package root path: $targetFull"
    Write-Step '=== P-4.2 Deployment Package staging COMPLETED SUCCESSFULLY (exit code 0) ==='
    $exitCode = 0
}
catch {
    [Console]::Error.WriteLine('P-4.2 PACKAGE ERROR: ' + $_.Exception.Message)
    if ($_.ScriptStackTrace) { [Console]::Error.WriteLine($_.ScriptStackTrace) }
    $exitCode = 1
}
finally {
    # Clean ONLY this run's unique GUID staging directory; never touch _staging root or any shared folder.
    if ($runStage) {
        try {
            $stagingBaseCheck = [IO.Path]::GetFullPath((Join-Path (Split-Path -Parent $PSScriptRoot) 'artifacts\package\_staging')).TrimEnd('\') + '\'
            $runStageFull = [IO.Path]::GetFullPath($runStage)
            if ($runStageFull.StartsWith($stagingBaseCheck, [StringComparison]::OrdinalIgnoreCase) -and
                (Test-Path -LiteralPath $runStageFull)) {
                Remove-Item -LiteralPath $runStageFull -Recurse -Force -ErrorAction SilentlyContinue
            }
        } catch { }
    }
}

exit $exitCode
