<#
.SYNOPSIS
    Builds and installs Project CCCAA7P to %LOCALAPPDATA%\ProjectCCCAA7P\ as a single-file x64 executable.
.DESCRIPTION
    1. Publishes Release win-x64 single-file ProjectCCCAA7P.exe into a temporary staging directory.
    2. Closes any running ProjectCCCAA7P instance (warns clearly if an elevated instance blocks stop).
    3. Copies the binary to %LOCALAPPDATA%\ProjectCCCAA7P\ProjectCCCAA7P.exe.
    4. Updates the \ProjectCCCAA7P logon Scheduled Task if it already exists (or when -EnableAutoStart is set).
    5. Removes temporary publish* folders from the repository root and launches the installed app.
#>
[CmdletBinding()]
param(
    [switch]$EnableAutoStart,
    [switch]$NoLaunch,
    [switch]$KeepPublishFolders
)

$ErrorActionPreference = 'Stop'

$repoRoot = $PSScriptRoot
$appProject = Join-Path $repoRoot 'src\App\App.csproj'
$installDir = Join-Path $env:LOCALAPPDATA 'ProjectCCCAA7P'
$targetExe = Join-Path $installDir 'ProjectCCCAA7P.exe'
$stagingDir = Join-Path $env:TEMP ("ProjectCCCAA7P-stage-" + [Guid]::NewGuid().ToString('N').Substring(0, 8))
$taskName = 'ProjectCCCAA7P'

if (-not (Test-Path $appProject)) {
    Write-Error "App project not found at '$appProject'. Run install.ps1 from the repository root."
    exit 1
}

function Invoke-Schtasks([string]$Arguments) {
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = 'schtasks.exe'
    $psi.Arguments = $Arguments
    $psi.UseShellExecute = $false
    $psi.CreateNoWindow = $true
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $p = [System.Diagnostics.Process]::Start($psi)
    $stderr = $p.StandardError.ReadToEnd().Trim()
    $p.WaitForExit(10000) | Out-Null
    return [PSCustomObject]@{ ExitCode = $p.ExitCode; Error = $stderr }
}

try {
    Write-Host "[1/5] Publishing single-file Release (win-x64)..." -ForegroundColor Cyan
    & dotnet publish $appProject -c Release -r win-x64 --self-contained false `
        -p:PublishSingleFile=true -p:DebugType=none -p:DebugSymbols=false `
        -o $stagingDir --nologo
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish failed with exit code $LASTEXITCODE."
    }

    $stagedExe = Join-Path $stagingDir 'ProjectCCCAA7P.exe'
    if (-not (Test-Path $stagedExe)) {
        throw "Expected binary not found at '$stagedExe'."
    }

    Write-Host "[2/5] Checking running ProjectCCCAA7P instances..." -ForegroundColor Cyan
    $running = @(Get-Process -Name 'ProjectCCCAA7P' -ErrorAction SilentlyContinue)
    if ($running.Count -gt 0) {
        # Request graceful shutdown first so OnExit reverts Fan to Auto+0% and unlocks Win Key.
        $signaled = $false
        try {
            $quitEv = [System.Threading.EventWaitHandle]::OpenExisting('Local\ProjectCCCAA7P_QuitEvent')
            $signaled = $quitEv.Set()
            $quitEv.Dispose()
        }
        catch {
            $signaled = $false
        }

        if ($signaled) {
            Write-Host "      Sent graceful quit signal; waiting for clean exit..." -ForegroundColor DarkGray
            $deadline = (Get-Date).AddSeconds(3)
            while ((Get-Date) -lt $deadline) {
                if (@(Get-Process -Name 'ProjectCCCAA7P' -ErrorAction SilentlyContinue).Count -eq 0) {
                    break
                }
                Start-Sleep -Milliseconds 150
            }
        }

        $remaining = @(Get-Process -Name 'ProjectCCCAA7P' -ErrorAction SilentlyContinue)
        foreach ($proc in $remaining) {
            try {
                Stop-Process -Id $proc.Id -Force -ErrorAction Stop
            }
            catch {
                Write-Host ""
                Write-Host "ERROR: Cannot stop running ProjectCCCAA7P (PID $($proc.Id)) — it is likely running as Administrator." -ForegroundColor Red
                Write-Host "Please right-click the ProjectCCCAA7P tray icon and choose 'Quit', or re-run .\install.ps1 from an Administrator PowerShell." -ForegroundColor Yellow
                exit 1
            }
        }
        if ($remaining.Count -gt 0) {
            Start-Sleep -Milliseconds 300
        }
    }

    Write-Host "[3/5] Installing to $targetExe..." -ForegroundColor Cyan
    New-Item -ItemType Directory -Path $installDir -Force | Out-Null
    Copy-Item -Path $stagedExe -Destination $targetExe -Force
    $sizeKb = [Math]::Round((Get-Item $targetExe).Length / 1KB, 1)
    Write-Host "      Installed ($sizeKb KB)." -ForegroundColor Green

    Write-Host "[4/5] Syncing Task Scheduler Auto-Start..." -ForegroundColor Cyan
    $queryRes = Invoke-Schtasks "/Query /TN `"$taskName`""
    $taskExists = ($queryRes.ExitCode -eq 0)

    if ($taskExists -or $EnableAutoStart) {
        $createArgs = "/Create /F /SC ONLOGON /TN `"$taskName`" /TR `"\`"$targetExe\`" --minimized`" /RL HIGHEST"
        $createRes = Invoke-Schtasks $createArgs
        if ($createRes.ExitCode -eq 0) {
            Write-Host "      Updated scheduled task '\$taskName' -> `"$targetExe`" --minimized" -ForegroundColor Green
        }
        else {
            Write-Host "      WARNING: Updating '\$taskName' with /RL HIGHEST requires Administrator privileges." -ForegroundColor Yellow
            Write-Host "      Toggle Auto-start off & on in Settings (triggers one-time UAC) or run .\install.ps1 as Admin." -ForegroundColor Yellow
        }
    }
    else {
        Write-Host "      No existing auto-start task found (pass -EnableAutoStart to create one)." -ForegroundColor DarkGray
    }

    Write-Host "[5/5] Cleaning temporary publish folders..." -ForegroundColor Cyan
    if (-not $KeepPublishFolders) {
        $legacyDirs = Get-ChildItem -Path $repoRoot -Directory -Filter 'publish*' -ErrorAction SilentlyContinue
        foreach ($dir in $legacyDirs) {
            try {
                Remove-Item -Path $dir.FullName -Recurse -Force -ErrorAction Stop
                Write-Host "      Removed $($dir.Name)\" -ForegroundColor DarkGray
            }
            catch {
                Write-Host "      Skipped locked folder '$($dir.Name)\' (close any app running from it and delete manually)." -ForegroundColor Yellow
            }
        }
    }

    if (-not $NoLaunch) {
        Write-Host "Launching $targetExe..." -ForegroundColor Green
        Start-Process -FilePath $targetExe
    }

    Write-Host "Done." -ForegroundColor Green
}
finally {
    if (Test-Path $stagingDir) {
        Remove-Item -Path $stagingDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}
