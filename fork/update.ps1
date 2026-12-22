# Brings the original project's newest release into this fork, then builds and installs the result.
#   powershell -ExecutionPolicy Bypass -File fork\update.ps1 [-MergeOnly]
# If their changes clash with ours, or the tests fail on the result, the merge is undone and the installed PearUI stays as it is.
param([switch]$MergeOnly)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root
$theirs = 'https://github.com/guruswarupa/PearUI.git'

if (git status --porcelain --untracked-files=no) { throw 'There are uncommitted changes here. Commit them first.' }
if ((git branch --show-current) -ne 'main') { throw 'Switch to the main branch first.' }
if ((git remote) -notcontains 'upstream') { git remote add upstream $theirs }

git fetch --quiet upstream --tags
if ($LASTEXITCODE -ne 0) { throw 'Could not reach the original project.' }
$tag = git tag --list 'v*' --merged upstream/main --sort=-v:refname | Where-Object { $_ -match '^v\d+\.\d+\.\d+$' } | Select-Object -First 1
if (-not $tag) { throw 'No release was found in the original project.' }

git merge-base --is-ancestor $tag HEAD
if ($LASTEXITCODE -eq 0) {
    # Also the case after a merge whose build or install then failed: the source is new, the installed app is not.
    Write-Host "The source already includes $tag, their newest release. If the installed PearUI is older, run fork\install.ps1." -ForegroundColor Green
    return
}

Write-Host "==> Merging $tag" -ForegroundColor Cyan
$before = git rev-parse HEAD
git merge --no-edit -m "Merge upstream $tag" $tag
if ($LASTEXITCODE -ne 0) {
    $files = (git diff --name-only --diff-filter=U) -join "`n  "
    git merge --abort
    throw "$tag changes the same lines we changed. Nothing was updated. Files to sort out:`n  $files"
}
if ($MergeOnly) { return }

Write-Host '==> Testing' -ForegroundColor Cyan
& (Join-Path $env:ProgramFiles 'dotnet\dotnet.exe') test (Join-Path $root 'tests\PearUI.Tests') -c Release --nologo
if ($LASTEXITCODE -ne 0) {
    # The merge moves to a branch of its own, so main stays at what is installed. --keep never touches files changed in the meantime.
    $branch = "update/$tag"
    git branch --force $branch HEAD
    if ($LASTEXITCODE -eq 0) { git reset --quiet --keep $before }
    if ($LASTEXITCODE -ne 0) { throw "The tests failed with $tag. The installed PearUI was not changed, but the merge is still on main. Do not run fork\install.ps1 before it is fixed." }
    throw "The tests failed with $tag (see above). The installed PearUI and main were not changed.`nThe merge is on the branch $branch. Fix it there (git switch $branch), run: dotnet test tests\PearUI.Tests`nThen: git switch main, git merge $branch, and fork\install.ps1"
}

& (Join-Path $PSScriptRoot 'install.ps1')
Write-Host 'Our GitHub copy is not updated yet. To do that: git push' -ForegroundColor Yellow
