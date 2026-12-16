<#
.SYNOPSIS
    Builds, signs and publishes an ArchSmarter Charrette release.

.DESCRIPTION
    Run from this working copy, in a normal (not administrator) PowerShell
    window, with the code signing token plugged in and Revit closed.

    The version comes from ArchSmarterCharrette\Properties\AssemblyInfo.cs,
    the file that sets the add-in DLL's version, so the DLL, the installer and
    the tag always match. The video tool's <Version> in its .csproj must agree.
    To release a new version, bump both, merge to main, then run this script.

      1. Checks the working copy is on an up-to-date, clean main.
      2. Builds the video tool and every Revit version with Build-Release.ps1,
         which also stages BuildOutput\. The installer reads files from both
         the bin\Release folders and BuildOutput\.
      3. Sets the version in the .aip project and builds it with Advanced
         Installer, which signs the .msi with the token.
      4. Checks the .msi has a valid signature.
      5. Tags the commit, pushes the tag and creates the GitHub Release with
         the .msi attached. If the release already exists (for example one
         made by hand on GitHub), the .msi is added to it instead.

.PARAMETER SkipBuild
    Skip step 2 and reuse the files already built. Use this to retry after a
    signing failure without rebuilding.

.PARAMETER NoPublish
    Stop after step 4: build and sign the installer, but don't tag or publish.

.PARAMETER CheckOnly
    Run step 1 only and say what would be released. Builds, signs and
    changes nothing.

.EXAMPLE
    .\release.ps1

.EXAMPLE
    .\release.ps1 -CheckOnly

.EXAMPLE
    .\release.ps1 -SkipBuild
#>

[CmdletBinding()]
param(
    [switch]$SkipBuild,

    [switch]$NoPublish,

    [switch]$CheckOnly
)

$ErrorActionPreference = 'Stop'

# --- Settings ---------------------------------------------------------------

# Folder that holds the .aip project. The signed .msi lands in its Releases
# subfolder, named from the .aip's PackageFileName setting.
$AipDir  = 'G:\My Drive\_Projects\AI Experiments\Charrette'
$AipFile = Join-Path $AipDir 'Charrette_Installer.aip'
$MsiName = 'ArchSmarter_Charrette_v{0}.msi'

# The .aip reads the built files from this working copy by absolute path, so
# the release must run from here.
$ExpectedRepo = 'C:\Users\micha\source\repos\ArchSmarterCharrette'

$Repo = 'kilkellym/ArchSmarterCharrette'

# --- Helpers ----------------------------------------------------------------

function Step([string]$text) {
    Write-Host ''
    Write-Host "=== $text ===" -ForegroundColor Cyan
}

# Runs a native command with its output hidden and returns its exit code.
# Windows PowerShell turns redirected stderr into errors, so relax that here.
function Test-Quiet([scriptblock]$command) {
    $old = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try { & $command *> $null } finally { $ErrorActionPreference = $old }
    return $LASTEXITCODE
}

function Fail([string]$text) {
    Write-Host ''
    Write-Host "ERROR: $text" -ForegroundColor Red
    exit 1
}

# 1.1 -> 1.1.0.0, so versions written with 2, 3 or 4 parts compare equal.
function Get-FullVersion([string]$text) {
    $v = [version]$text
    return [version]::new($v.Major, $v.Minor, [Math]::Max($v.Build, 0), [Math]::Max($v.Revision, 0))
}

# --- 1. Checks --------------------------------------------------------------

Step 'Checking'

Set-Location $PSScriptRoot
if ($PSScriptRoot.TrimEnd('\') -ne $ExpectedRepo.TrimEnd('\')) {
    Fail "Run this from $ExpectedRepo. The installer reads the built files from there."
}

$ai = Get-ChildItem "${env:ProgramFiles(x86)}\Caphyon\Advanced Installer*\bin\x86\AdvancedInstaller.com" -ErrorAction SilentlyContinue |
      Sort-Object FullName -Descending | Select-Object -First 1
if (-not $ai) { Fail 'AdvancedInstaller.com not found under Program Files (x86)\Caphyon.' }
Write-Host "Advanced Installer: $($ai.FullName)"

if (-not (Test-Path $AipFile)) { Fail "Installer project not found: $AipFile" }

# Version, from the file that sets the add-in DLL's version.
$infoFile = Join-Path $PSScriptRoot 'ArchSmarterCharrette\Properties\AssemblyInfo.cs'
$info = Get-Content $infoFile -Raw
$asmVersion  = [regex]::Match($info, '(?m)^\[assembly: AssemblyVersion\("([\d.]+)"\)\]').Groups[1].Value
$fileVersion = [regex]::Match($info, '(?m)^\[assembly: AssemblyFileVersion\("([\d.]+)"\)\]').Groups[1].Value
if (-not $asmVersion) { Fail "No AssemblyVersion found in $infoFile." }
if ($asmVersion -ne $fileVersion) {
    Fail "AssemblyVersion ($asmVersion) and AssemblyFileVersion ($fileVersion) differ in $infoFile. Make them the same."
}
if ($asmVersion -notmatch '^\d+\.\d+\.\d+\.\d+$') { Fail "Version '$asmVersion' in $infoFile should look like 1.1.0.0." }
$Version = $asmVersion

# The video tool ships in the same installer, so its version must agree.
$videoProj = Join-Path $PSScriptRoot 'ArchSmarterCharrette.VideoTool\ArchSmarterCharrette.VideoTool.csproj'
$videoVersion = [regex]::Match((Get-Content $videoProj -Raw), '<Version>([\d.]+)</Version>').Groups[1].Value
if (-not $videoVersion) { Fail "No <Version> found in $videoProj." }
if ((Get-FullVersion $videoVersion) -ne (Get-FullVersion $Version)) {
    Fail "The video tool is version $videoVersion but the add-in is $Version. Make them the same."
}

# MSI product versions use three parts, and the .msi and tag are named from
# them: 1.1.0.0 -> 1.1.0, installer ArchSmarter_Charrette_v1.1.0.msi, tag v1.1.0.
$v = [version]$Version
if ($v.Revision -ne 0) { Fail "Version $Version has a fourth part. MSI versions use three: bump the third part instead." }
$MsiVersion = "$($v.Major).$($v.Minor).$($v.Build)"
$tag = "v$MsiVersion"
$MsiPath = Join-Path $AipDir ("Releases\" + ($MsiName -f $MsiVersion))
Write-Host "Version: $Version (from AssemblyInfo.cs; video tool $videoVersion)"

if (-not $NoPublish) {
    if (-not (Get-Command gh -ErrorAction SilentlyContinue)) {
        Fail 'The GitHub CLI (gh) is not installed. Install it with: winget install GitHub.cli   then run: gh auth login'
    }
    if ((Test-Quiet { gh auth status }) -ne 0) { Fail 'The GitHub CLI is not signed in. Run: gh auth login' }
}

# The Release build's post-build step copies the DLL into Revit's Addins
# folder, which fails while Revit has it open.
if (-not $SkipBuild -and (Get-Process Revit -ErrorAction SilentlyContinue)) {
    Fail 'Revit is running. Close it first: the build copies the add-in into its Addins folder.'
}

$branch = git rev-parse --abbrev-ref HEAD
if ($branch -ne 'main') { Fail "On branch '$branch'. Run: git checkout main" }

if (git status --porcelain) { Fail 'The working copy has uncommitted changes. Commit or discard them first.' }

# Not --quiet: when a tag is rejected, git's own message says which one.
git fetch --tags origin main
if ($LASTEXITCODE -ne 0) {
    Fail ("git fetch failed; git's reason is above. If it says a tag 'would clobber existing tag', " +
          "a local tag differs from GitHub's. Check which is right, then take GitHub's with: git fetch --tags --force origin")
}
$head = git rev-parse HEAD
if ($head -ne (git rev-parse origin/main)) { Fail 'main is not in step with GitHub. Run: git pull' }

# Tag checks. A tag that already points at this commit is allowed, so a
# failed release can be retried, or a release made by hand on GitHub can be
# given its installer.
$tagCommit = git rev-parse -q --verify "refs/tags/$tag^{commit}"
if ($tagCommit -and $tagCommit -ne $head) {
    Fail "Tag $tag already exists on a different commit. Pick a higher version."
}
if (-not $tagCommit) {
    $latest = git tag --list 'v*' |
              Where-Object { $_ -match '^v\d+\.\d+\.\d+(\.\d+)?$' } |
              ForEach-Object { Get-FullVersion $_.Substring(1) } |
              Sort-Object -Descending | Select-Object -First 1
    if ($latest -and (Get-FullVersion $Version) -le $latest) {
        Fail "Version $Version is not higher than the last release ($latest). Bump it in $infoFile and merge to main first."
    }
}

$releaseExists = $false
if (-not $NoPublish) {
    $releaseExists = (Test-Quiet { gh release view $tag --repo $Repo }) -eq 0
}

Write-Host "Releasing $tag from $($head.Substring(0, 7))" -ForegroundColor Green
if ($tagCommit)     { Write-Host "Tag $tag already points at this commit; it will be reused." }
if ($releaseExists) { Write-Host "The $tag release already exists on GitHub; the installer will be added to it." }

if ($CheckOnly) {
    Step 'Done (-CheckOnly): all checks passed, nothing built or published'
    Write-Host "Installer: $MsiPath"
    exit 0
}

# --- 2. Build ---------------------------------------------------------------

if ($SkipBuild) {
    Step 'Skipping the build (-SkipBuild)'
} else {
    Step 'Building the video tool and all Revit versions'
    try {
        & (Join-Path $PSScriptRoot 'Build-Release.ps1')
    } catch {
        Fail "The build failed: $($_.Exception.Message) The errors are above."
    }
}

# --- 3. Installer -----------------------------------------------------------

Step 'Building and signing the installer'
$start = Get-Date

& $ai.FullName /edit "$AipFile" /SetVersion $MsiVersion
if ($LASTEXITCODE -ne 0) { Fail 'Setting the installer version failed.' }

& $ai.FullName /build "$AipFile"
if ($LASTEXITCODE -ne 0) { Fail "Building the installer failed. If it's a signing error, check the token, then retry with: .\release.ps1 -SkipBuild" }

# --- 4. Signature -----------------------------------------------------------

Step 'Checking the signature'

$msi = Get-Item $MsiPath -ErrorAction SilentlyContinue
if (-not $msi -or $msi.LastWriteTime -lt $start) {
    Fail "Expected a new installer at $MsiPath, but there isn't one."
}

$sig = Get-AuthenticodeSignature $msi.FullName
if ($sig.Status -ne 'Valid') { Fail "$($msi.Name) is not validly signed ($($sig.Status))." }
Write-Host "Signed: $($msi.FullName)" -ForegroundColor Green

if ($NoPublish) {
    Step 'Done (-NoPublish): installer built and signed, nothing published'
    exit 0
}

# --- 5. Publish -------------------------------------------------------------

Step "Publishing $tag"

if (-not $tagCommit) {
    git tag $tag
    if ($LASTEXITCODE -ne 0) { Fail "Creating tag $tag failed." }
}
git push --quiet origin $tag
if ($LASTEXITCODE -ne 0) { Fail "Pushing tag $tag failed." }

if ($releaseExists) {
    # Release exists from an earlier attempt or was made by hand: add or
    # replace its installer.
    gh release upload $tag $msi.FullName --clobber --repo $Repo
    if ($LASTEXITCODE -ne 0) { Fail 'Uploading the installer failed.' }
} else {
    gh release create $tag $msi.FullName --title "Charrette $tag" --generate-notes --verify-tag --repo $Repo
    if ($LASTEXITCODE -ne 0) { Fail 'Creating the GitHub Release failed.' }
}

$url = gh release view $tag --repo $Repo --json url --jq .url
Step "Released $tag"
Write-Host $url -ForegroundColor Green
