# Brings the original project's newest release into this fork, then builds and installs the result.
#   powershell -ExecutionPolicy Bypass -File fork\update.ps1 [-MergeOnly]
# If their changes clash with ours, the merge is undone and the installed PearUI stays as it is.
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
if ($LASTEXITCODE -eq 0) { Write-Host "Already includes $tag, their newest release." -ForegroundColor Green; return }

Write-Host "==> Merging $tag" -ForegroundColor Cyan
git merge --no-edit -m "Merge upstream $tag" $tag
if ($LASTEXITCODE -ne 0) {
    $files = (git diff --name-only --diff-filter=U) -join "`n  "
    git merge --abort
    throw "$tag changes the same lines we changed. Nothing was updated. Files to sort out:`n  $files"
}
if ($MergeOnly) { return }
& (Join-Path $PSScriptRoot 'install.ps1')
Write-Host 'Our GitHub copy is not updated yet. To do that: git push' -ForegroundColor Yellow
