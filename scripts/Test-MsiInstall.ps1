#Requires -Version 7.0
<#
.SYNOPSIS
    Installs a built FleetMate or TicketsMate MSI silently, proves the installed
    app starts, then uninstalls it.

.DESCRIPTION
    Meant for a disposable CI runner: it installs per machine, writes the
    machine registry keys the package owns, starts the app and removes it again.
    It checks that

      - the exe, its dlls, runtime config and PRI are in the install folder,
      - the per-machine Run entry starts the main exe with --inbox-agent, and
        that command, run from the install folder, starts the helper and its
        worker,
      - the helper also runs from a copy of the exe and PRI with its own name,
      - the link scheme (fleetmate: or ticketsmate:) opens the installed exe,
      - the installed exe runs the demo capture to completion, so the XAML and
        PRI it loads from the install folder are all there, and writes debug.log,
      - uninstalling removes the install folder, the Run entry and the scheme.

    It does not install over an older release, and it cannot show a link
    opened from a browser or a Run entry firing at sign-in.

.EXAMPLE
    ./scripts/Test-MsiInstall.ps1 -Msi release/FleetMate-x64-2026.01.02.0304.msi -Edition FleetMate
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string]$Msi,
    [Parameter(Mandatory)] [string]$Edition,
    [string]$OutDir = (Join-Path ([IO.Path]::GetTempPath()) "msi-install-$Edition"),
    [int]$CaptureTimeoutMinutes = 15
)

$ErrorActionPreference = 'Stop'
$Msi = (Resolve-Path -LiteralPath $Msi).Path
$OutDir = [IO.Path]::GetFullPath($OutDir)
New-Item -ItemType Directory -Force $OutDir | Out-Null

$exeName = if ($Edition -eq 'FleetMate') { 'fleetmate-gui.exe' } else { "$Edition.exe" }
$baseName = [IO.Path]::GetFileNameWithoutExtension($exeName)
$installDir = Join-Path $env:ProgramFiles $Edition
$scheme = $Edition.ToLowerInvariant()
$runKey = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run'
$runName = "$Edition Inbox"
$failures = [System.Collections.Generic.List[string]]::new()

function Invoke-Msiexec([string]$Verb, [string]$Log) {
    $p = Start-Process msiexec.exe -ArgumentList $Verb, "`"$Msi`"", '/qn', '/norestart', '/l*v', "`"$Log`"" -Wait -PassThru
    if ($p.ExitCode -notin 0, 3010) { throw "msiexec $Verb failed with $($p.ExitCode); see $Log" }
}

function Stop-App {
    Get-Process | Where-Object { $_.Path -and $_.Path.StartsWith($installDir, [StringComparison]::OrdinalIgnoreCase) } |
        Stop-Process -Force -ErrorAction SilentlyContinue
}

Write-Host "Installing $(Split-Path $Msi -Leaf)..." -ForegroundColor Cyan
Invoke-Msiexec '/i' (Join-Path $OutDir 'install.log')

try {
    $exe = Join-Path $installDir $exeName
    foreach ($name in $exeName, "$baseName.dll", "$baseName.runtimeconfig.json", "$baseName.deps.json", "$baseName.pri") {
        if (-not (Test-Path (Join-Path $installDir $name))) { $failures.Add("installed folder has no $name") }
    }
    $count = @(Get-ChildItem $installDir -Recurse -File).Count
    Write-Host "Installed $count files in $installDir"
    foreach ($leftover in "$Edition-inbox.exe", 'PresentationFramework.dll') {
        if (Test-Path (Join-Path $installDir $leftover)) { $failures.Add("installed folder has $leftover") }
    }

    $run = (Get-ItemProperty $runKey -Name $runName -ErrorAction SilentlyContinue).$runName
    Write-Host "Run entry: $run"
    if ($run -ne "`"$exe`" --inbox-agent") { $failures.Add("Run entry is '$run', expected the installed exe with --inbox-agent") }

    $link = (Get-ItemProperty "HKLM:\SOFTWARE\Classes\$scheme\shell\open\command" -ErrorAction SilentlyContinue).'(default)'
    Write-Host "Link command: $link"
    if ($link -ne "`"$exe`" `"%1`"") { $failures.Add("$scheme`: link command is '$link', expected the installed exe") }

    # The Run entry's own command line, run the way Windows runs it at sign-in
    # (from the install folder, no arguments of ours). The supervisor starts its
    # worker as a child of the same exe.
    Write-Host 'Starting the inbox helper from the Run entry...' -ForegroundColor Cyan
    $helper = Start-Process $exe -ArgumentList '--inbox-agent' -WorkingDirectory $installDir -PassThru
    $worker = $null
    foreach ($i in 1..30) {
        Start-Sleep -Seconds 1
        $worker = Get-CimInstance Win32_Process -Filter "Name = '$exeName'" |
            Where-Object { $_.CommandLine -match '--inbox-agent-worker' } | Select-Object -First 1
        if ($worker) { break }
    }
    if ($helper.HasExited) { $failures.Add("the inbox helper exited with $($helper.ExitCode)") }
    elseif (-not $worker) { $failures.Add('the inbox helper did not start its worker within 30 seconds') }
    else { Write-Host "Inbox helper pid $($helper.Id), worker pid $($worker.ProcessId)" }
    Stop-App

    # A deployment can keep the helper in a copy of the exe with a name of its
    # own, so a running helper never counts as the app being open and holds up an
    # update. The copy needs the app's PRI under its name too. The supervisor
    # must start its worker from that copy, and the worker must stay up.
    Write-Host 'Starting the inbox helper from a copy with its own name...' -ForegroundColor Cyan
    $copyBase = if ($Edition -eq 'FleetMate') { 'fleetmate-inbox' } else { "$Edition-inbox" }
    $copies = foreach ($extension in 'exe', 'pri') {
        $copy = Join-Path $installDir "$copyBase.$extension"
        Copy-Item -LiteralPath (Join-Path $installDir "$baseName.$extension") -Destination $copy
        $copy
    }
    $helper = Start-Process $copies[0] -ArgumentList '--inbox-agent' -WorkingDirectory $installDir -PassThru
    $worker = $null
    foreach ($i in 1..30) {
        Start-Sleep -Seconds 1
        $worker = Get-CimInstance Win32_Process -Filter "Name = '$copyBase.exe'" |
            Where-Object { $_.CommandLine -match '--inbox-agent-worker' } | Select-Object -First 1
        if ($worker) { break }
    }
    if ($helper.HasExited) { $failures.Add("the copied inbox helper exited with $($helper.ExitCode)") }
    elseif (-not $worker) { $failures.Add('the copied inbox helper did not start its worker from the copy within 30 seconds') }
    else {
        Start-Sleep -Seconds 20
        if (Get-Process -Id $worker.ProcessId -ErrorAction SilentlyContinue) { Write-Host "Copied inbox helper pid $($helper.Id), worker pid $($worker.ProcessId)" }
        else { $failures.Add('the copied inbox helper''s worker stopped within 20 seconds') }
    }
    Stop-App
    Start-Sleep -Seconds 2
    Remove-Item -LiteralPath $copies -Force

    # The installed app, in demo mode, runs the whole QA capture: every panel
    # renders from the files in the install folder.
    Write-Host 'Capturing the installed app in demo mode...' -ForegroundColor Cyan
    $capture = Join-Path $OutDir 'capture'
    New-Item -ItemType Directory -Force $capture | Out-Null
    $started = Get-Date
    $env:FLEETMATE_DEMO = '1'
    $app = Start-Process $exe -ArgumentList '--demo', '--theme', 'light', '--capture', "`"$capture`"" -WorkingDirectory $installDir -PassThru
    if (-not $app.WaitForExit($CaptureTimeoutMinutes * 60 * 1000)) {
        $app.Kill()
        $failures.Add("the installed app's capture did not finish in $CaptureTimeoutMinutes minutes")
    } elseif ($app.ExitCode -ne 0) {
        $failures.Add("the installed app's capture exited with $($app.ExitCode)")
    } elseif (-not (Test-Path (Join-Path $capture 'qa-light.md'))) {
        $failures.Add('the installed app wrote no qa-light.md')
    } else {
        Write-Host "Captured $(@(Get-ChildItem $capture -Filter *.png).Count) screenshots"
    }

    # Open and close it the way a person does: a crash on the way out only
    # shows in the exit code.
    Write-Host 'Opening and closing the installed app...' -ForegroundColor Cyan
    foreach ($round in 1..5) {
        $app = Start-Process $exe -ArgumentList '--demo' -WorkingDirectory $installDir -PassThru
        $null = $app.Handle
        foreach ($i in 1..60) {
            Start-Sleep -Milliseconds 500
            $app.Refresh()
            if ($app.HasExited -or $app.MainWindowHandle -ne 0) { break }
        }
        Start-Sleep -Seconds 3
        if ($app.HasExited) { $failures.Add("open and close, round $round`: the app exited by itself with $($app.ExitCode)"); continue }
        if (-not $app.CloseMainWindow()) { $failures.Add("open and close, round $round`: the app has no window to close") }
        if (-not $app.WaitForExit(30000)) {
            $app.Kill()
            $failures.Add("open and close, round $round`: the app was still running 30 seconds after its window closed")
        } elseif ($app.ExitCode -ne 0) {
            $failures.Add("open and close, round $round`: the app exited with $($app.ExitCode)")
        }
    }

    # The log rolls daily, so its file name carries the date: debug20260102.log.
    $log = Get-ChildItem $env:LOCALAPPDATA, $env:USERPROFILE -Recurse -Filter 'debug*.log' -ErrorAction SilentlyContinue |
        Where-Object { $_.LastWriteTime -ge $started.AddMinutes(-1) } | Select-Object -First 1
    if ($log) { Write-Host "Log: $($log.FullName)" } else { $failures.Add('the installed app wrote no debug.log') }
    if ($failures.Count -gt 0 -and $log) {
        Write-Host "Last lines of $($log.FullName):" -ForegroundColor Yellow
        (Get-Content $log.FullName -Tail 60 -ErrorAction SilentlyContinue) | ForEach-Object { Write-Host "  $_" }
    }
    if ($failures.Count -gt 0) {
        # Windows names the faulting module and code here when the app itself logged nothing.
        Get-WinEvent -FilterHashtable @{ LogName = 'Application'; StartTime = $started; ProviderName = 'Application Error', '.NET Runtime', 'Windows Error Reporting' } -ErrorAction SilentlyContinue |
            Select-Object -First 6 | ForEach-Object { Write-Host "== $($_.TimeCreated) $($_.ProviderName)"; Write-Host $_.Message }
    }
}
finally {
    Stop-App
    Write-Host 'Uninstalling...' -ForegroundColor Cyan
    Invoke-Msiexec '/x' (Join-Path $OutDir 'uninstall.log')
}

if (Test-Path $installDir) { $failures.Add("uninstall left $installDir behind") }
if ((Get-ItemProperty $runKey -Name $runName -ErrorAction SilentlyContinue)) { $failures.Add('uninstall left the Run entry behind') }
if (Test-Path "HKLM:\SOFTWARE\Classes\$scheme") { $failures.Add("uninstall left the $scheme`: scheme behind") }

if ($failures.Count -gt 0) {
    throw "$Edition install check failed`n  - $($failures -join "`n  - ")"
}
Write-Host "$Edition installs, starts, captures and uninstalls cleanly" -ForegroundColor Green
