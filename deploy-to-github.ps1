# Deploy this project to GitHub.
# Prerequisites: gh CLI installed and authenticated (gh auth login).
# Usage: powershell -ExecutionPolicy Bypass -File deploy-to-github.ps1 [-RepoName NAME] [-DryRun]

param(
    [string]$RepoName = "-PLC-APP-STEP-7-MicroWIN-SMART-",
    [switch]$DryRun
)

$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot

function Require-Gh {
    if (-not (Get-Command gh -ErrorAction SilentlyContinue)) {
        throw "gh CLI not found. Install GitHub CLI first, then run: gh auth login"
    }
}

Require-Gh

if (-not $DryRun) {
    $auth = gh auth status 2>&1
    if ($LASTEXITCODE -ne 0) {
        throw "gh is not authenticated. Run: gh auth login"
    }
}

# Create the repository (public = open source). --source makes gh push the current branch.
if ($DryRun) {
    Write-Host "DRY RUN: would create public repo '$RepoName' and push 'main'"
} else {
    gh repo create $RepoName --public --source=. --push --remote=origin
    if ($LASTEXITCODE -ne 0) { throw "gh repo create failed" }
}

Write-Host "Done. Repository: https://github.com/$(gh api user --jq .login)/$RepoName"
