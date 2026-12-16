<#
.SYNOPSIS
    Puts this computer's new Learning records (stops, runs, lessons) on main, without touching this checkout's branch.

.DESCRIPTION
    AgentHub writes Learning/ records into this clone as untracked files (Learning/README.md). This script:
    1. lists the new and changed files under Learning/, leaving out stops still open (no resume time yet: AgentHub
       will still write to them; they go next time);
    2. makes a separate worktree from origin/main in C:\data\agenthub\learning-share\<time>, copies them in, commits
       on a new branch, pushes, opens a pull request into main, waits for its checks and merges it;
    3. once merged, removes the local copies (the next pull brings them back from main) and, when this checkout is
       on main and the pull can fast-forward, pulls.
    Nothing is deleted locally unless the merge went through. A failed check leaves the pull request open.

    GitHub sign-in: the account that owns the repository when gh is signed in to it (gh auth token --user <owner>),
    otherwise gh's active account.

.PARAMETER WhatIf
    Only list what would be shared.
#>
[CmdletBinding()]
param([switch]$WhatIf)

# Continue, not Stop: Windows PowerShell 5.1 turns a native command's stderr into errors; exit codes are checked instead.
$ErrorActionPreference = 'Continue'
$repo = Split-Path $PSScriptRoot -Parent
$merged = $false

function Invoke-Git {
    param([string]$Dir, [Parameter(ValueFromRemainingArguments)][string[]]$GitArgs)
    $output = & git -C $Dir @GitArgs 2>&1
    if ($LASTEXITCODE -ne 0) { throw "git $($GitArgs -join ' ') failed: $output" }
    $output
}

# ---- What to share ----
$untracked = @(Invoke-Git $repo ls-files --others --exclude-standard -- Learning)
$changed = @(Invoke-Git $repo diff --name-only HEAD -- Learning)
$files = @($untracked + $changed | Where-Object { $_ } | Sort-Object -Unique | Where-Object {
    $text = Get-Content -LiteralPath (Join-Path $repo $_) -Raw -ErrorAction SilentlyContinue
    # a stop with no resume time is still being written by AgentHub
    -not ($_ -like 'Learning/stops/*' -and $text -match '(?m)^resumed:\s*$')
})
if ($files.Count -eq 0) { Write-Output 'Nothing to share: no new or changed Learning records.'; exit 0 }
Write-Output "To share ($($files.Count)):"
$files | ForEach-Object { Write-Output "  $_" }
if ($WhatIf) { exit 0 }

# ---- GitHub account ----
$remote = (Invoke-Git $repo remote get-url origin | Select-Object -First 1)
$owner = if ($remote -match 'github\.com[/:]([^/]+)/') { $Matches[1] } else { $null }
$token = $null
if ($owner) { $token = (& gh auth token --user $owner 2>$null); if ($LASTEXITCODE -ne 0) { $token = $null } }
if ($token) { $env:GH_TOKEN = $token }
$gitAuth = if ($token) { @('-c', 'credential.helper=', '-c', "credential.helper=!f() { echo username=x-access-token; echo password=$token; }; f") } else { @() }

# ---- A worktree off main, the files copied in ----
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$branch = "learning/share-$stamp"
$work = Join-Path 'C:\data\agenthub\learning-share' $stamp
Invoke-Git $repo fetch -q origin main | Out-Null
Invoke-Git $repo worktree add -q -b $branch $work origin/main | Out-Null
try {
    foreach ($f in $files) {
        $target = Join-Path $work $f
        New-Item -ItemType Directory -Force -Path (Split-Path $target -Parent) | Out-Null
        Copy-Item -LiteralPath (Join-Path $repo $f) -Destination $target -Force
    }
    Invoke-Git $work add -- Learning | Out-Null
    if (-not (Invoke-Git $work status --porcelain -- Learning)) { Write-Output 'Already on main: nothing new.'; $merged = $true }
    else {
        Invoke-Git $work commit -q -m "docs(learning): add $($files.Count) run records" | Out-Null
        & git -C $work @gitAuth push -q -u origin $branch 2>&1 | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "push of $branch failed" }
        Push-Location $work
        try {
            # gh prints hints after the link; keep the link only
            $created = & gh pr create --base main --head $branch --title "docs(learning): add $($files.Count) run records" --body "Learning records shared by scripts/Share-Learning.ps1." 2>$null
            if ($LASTEXITCODE -ne 0) { throw 'gh pr create failed' }
            $url = $created | Where-Object { $_ -match '^https://' } | Select-Object -First 1
            Write-Output "Pull request: $url"
            Start-Sleep -Seconds 15  # checks appear a little after the pull request
            & gh pr checks $url --watch | Out-Null
            if ($LASTEXITCODE -ne 0) { throw "checks failed on $url; left open, local files kept" }
            & gh pr merge $url --merge | Out-Null
            if ($LASTEXITCODE -ne 0) { throw "merge of $url refused; local files kept" }
            $merged = $true
        }
        finally { Pop-Location }
    }
}
finally {
    & git -C $repo worktree remove --force $work 2>$null | Out-Null
    & git -C $repo branch -D $branch 2>$null | Out-Null
}

# ---- Merged: the local copies give way to main's ----
if ($merged) {
    foreach ($f in $files) {
        if ($untracked -contains $f) { Remove-Item -LiteralPath (Join-Path $repo $f) -Force }
        else { Invoke-Git $repo checkout -q -- $f | Out-Null }
    }
    $current = (Invoke-Git $repo rev-parse --abbrev-ref HEAD | Select-Object -First 1)
    if ($current -eq 'main') {
        & git -C $repo pull -q --ff-only 2>&1 | Out-Null
        if ($LASTEXITCODE -eq 0) { Write-Output 'SHARED: merged to main and pulled into this checkout.' }
        else { Write-Output 'SHARED: merged to main. This checkout could not fast-forward: pull when ready.' }
    }
    else { Write-Output "SHARED: merged to main. This checkout is on '$current': the records come back with the next merge of main." }
}
