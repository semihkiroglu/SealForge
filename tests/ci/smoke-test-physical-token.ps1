<#
.SYNOPSIS
    Runs the SealForge physical-token smoke test on Windows
    (Docker Desktop + WSL 2 backend) in one command.

.DESCRIPTION
    Windows wrapper around tests/ci/smoke-test-physical-token.sh:

      1. Verifies usbipd-win is installed and the token is bound.
      2. Attaches the token to the Docker-integrated WSL 2 distribution
         (usbipd attach --wsl --busid <BUSID>).
      3. Runs the bash smoke test inside WSL 2.
      4. Optionally detaches the token afterwards (returns it to Windows).

    The script is vendor-neutral: it does not assume any token vendor.
    If -BusId is omitted it auto-selects the single "Not attached" USB
    device; if several devices are un-attached you must pass -BusId.

.PARAMETER BusId
    usbipd bus id of the token (e.g. "2-1"). Auto-detected when omitted
    and exactly one device is "Not attached".

.PARAMETER WslDistro
    WSL 2 distribution that has Docker Desktop integration. Default: Ubuntu.

.PARAMETER RepoPath
    Absolute path of the SealForge checkout inside the WSL distro.
    Default: ~/Projects/SealForge (bash tilde expansion).

.PARAMETER ScriptArgs
    Extra arguments forwarded to the bash script, e.g. "--keep-running".

.PARAMETER SkipAttach
    The token is already attached to WSL; skip the usbipd attach step.

.PARAMETER DetachAfter
    Detach the token from WSL after the test finishes.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File tests\ci\smoke-test-physical-token.ps1 -DetachAfter

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File tests\ci\smoke-test-physical-token.ps1 -BusId 2-1 -ScriptArgs "--keep-running"
#>
[CmdletBinding()]
param(
    [string]$BusId = "",
    [string]$WslDistro = "Ubuntu",
    [string]$RepoPath = "~/Projects/SealForge",
    [string]$ScriptArgs = "",
    [switch]$SkipAttach,
    [switch]$DetachAfter
)

$ErrorActionPreference = "Stop"

function Write-Step([string]$Message) {
    Write-Host ""
    Write-Host "== $Message ==" -ForegroundColor Cyan
}

function Write-Ok([string]$Message) {
    Write-Host "OK    $Message" -ForegroundColor Green
}

function Write-Fail([string]$Message) {
    Write-Host "FAIL  $Message" -ForegroundColor Red
}

function Write-Warn([string]$Message) {
    Write-Host "WARN  $Message" -ForegroundColor Yellow
}

# ── Step 1: usbipd-win present ─────────────────────────────────────────
Write-Step "Step 1: usbipd-win check"
$usbipd = Get-Command usbipd -ErrorAction SilentlyContinue
if (-not $usbipd) {
    Write-Fail "usbipd is not installed. Install it once from an elevated PowerShell:"
    Write-Host "    winget install --interactive --exact dorssel.usbipd-win" -ForegroundColor Yellow
    exit 1
}
Write-Ok "usbipd-win found"

$usbipdList = & usbipd list 2>&1
if ($LASTEXITCODE -ne 0) {
    Write-Fail "usbipd list failed. Is the usbipd service running?"
    $usbipdList | ForEach-Object { Write-Host "    $_" }
    exit 1
}

# ── Step 2: attach the token to WSL ────────────────────────────────────
if (-not $SkipAttach) {
    Write-Step "Step 2: attach token to WSL ($WslDistro)"

    if (-not $BusId) {
        # usbipd list rows look like: "2-1  096e:0880  SafeNet eToken  Not attached"
        $unattached = @($usbipdList | Where-Object { $_ -match 'Not attached' } |
            ForEach-Object { ($_ -split '\s+')[0] })
        if ($unattached.Count -eq 1) {
            $BusId = $unattached[0]
            Write-Warn "Auto-selected device $BusId (single 'Not attached' device)"
        }
        elseif ($unattached.Count -gt 1) {
            Write-Fail "Multiple un-attached USB devices; pass -BusId explicitly:"
            $usbipdList | ForEach-Object { Write-Host "    $_" }
            exit 1
        }
        else {
            Write-Fail "No 'Not attached' USB device found. Plug the token in; if it is"
            Write-Host "    bound to another machine or never bound, run once from an" -ForegroundColor Yellow
            Write-Host "    ELEVATED PowerShell:  usbipd bind --busid <BUSID>" -ForegroundColor Yellow
            $usbipdList | ForEach-Object { Write-Host "    $_" }
            exit 1
        }
    }

    Write-Host "Attaching $BusId to WSL..."
    & usbipd attach --wsl --busid $BusId 2>&1 | Out-Host
    if ($LASTEXITCODE -ne 0) {
        Write-Fail "usbipd attach failed. If the device is not bound yet, run once from an ELEVATED PowerShell:"
        Write-Host "    usbipd bind --busid $BusId" -ForegroundColor Yellow
        exit 1
    }
    Write-Ok "token $BusId attached to WSL"
}

# ── Step 3: run the bash smoke test inside WSL ─────────────────────────
Write-Step "Step 3: running smoke test in WSL ($WslDistro)"

$wslCommand = "cd $RepoPath && bash tests/ci/smoke-test-physical-token.sh $ScriptArgs"
Write-Host "wsl -d $WslDistro -- bash -lc '$wslCommand'"
& wsl -d $WslDistro -- bash -lc $wslCommand
$scriptExit = $LASTEXITCODE

# ── Step 4: detach (optional) ──────────────────────────────────────────
if ($DetachAfter -and -not $SkipAttach) {
    Write-Step "Step 4: detaching token"
    & usbipd detach --busid $BusId 2>&1 | Out-Null
    if ($LASTEXITCODE -eq 0) {
        Write-Ok "token $BusId returned to Windows"
    }
    else {
        Write-Warn "could not detach $BusId — run manually: usbipd detach --busid $BusId"
    }
}

if ($scriptExit -eq 0) {
    Write-Host ""
    Write-Host "Physical token smoke test: PASS." -ForegroundColor Green
}
else {
    Write-Host ""
    Write-Host "Physical token smoke test: FAIL (exit $scriptExit). See docs/physical-token-smoke-test.md." -ForegroundColor Red
}
exit $scriptExit
