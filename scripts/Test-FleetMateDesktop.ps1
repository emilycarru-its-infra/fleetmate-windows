param(
    [switch]$SkipBuild,
    [switch]$SkipUnitTests,
    [string]$HeadlessExe
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
Push-Location $repo
try {
    if (-not $SkipBuild) {
        & dotnet build FleetMate.WinUI\FleetMate.WinUI.csproj -c Debug -p:Platform=x64 -p:SignDevBuild=false
        if ($LASTEXITCODE) { throw "Desktop app build failed ($LASTEXITCODE)" }
    }

    if (-not $SkipUnitTests) {
        & dotnet test FleetMate.Tests\FleetMate.Tests.csproj -c Debug --no-restore --verbosity minimal
        if ($LASTEXITCODE) { throw "Unit tests failed ($LASTEXITCODE)" }
    }

    # The desktop app is the WinUI project; its exe is fleetmate-gui.exe.
    $guiExe = Get-ChildItem 'FleetMate.WinUI\bin' -Recurse -Filter fleetmate-gui.exe |
        Where-Object { $_.FullName -match '\\Debug\\' -and $_.DirectoryName -match 'win-x64' } |
        Sort-Object LastWriteTime -Descending | Select-Object -First 1
    if (-not $guiExe) { throw 'The built fleetmate-gui.exe was not found under FleetMate.WinUI\bin' }

    Add-Type -AssemblyName UIAutomationClient
    Add-Type -AssemblyName UIAutomationTypes
    $env:FLEETMATE_DEMO = '1'
    $gui = Start-Process $guiExe.FullName -WorkingDirectory $guiExe.DirectoryName -PassThru
    try {
        Start-Sleep -Seconds 8
        $root = [System.Windows.Automation.AutomationElement]::RootElement.FindFirst(
            [System.Windows.Automation.TreeScope]::Children,
            [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ProcessIdProperty, $gui.Id))
        if ($null -eq $root) { throw 'FleetMate window was not exposed to UI Automation' }
        $settings = $null
        foreach ($id in 'TabSettings', 'ToolbarSettingsButton') {
            $settings = $root.FindFirst(
                [System.Windows.Automation.TreeScope]::Descendants,
                [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::AutomationIdProperty, $id))
            if ($settings) { break }
        }
        if ($null -eq $settings) { throw 'Settings navigation control was not found' }
        Write-Host '{"guiWindow":"ok","settings":"present"}'
    }
    finally {
        if ($gui -and -not $gui.HasExited) { Stop-Process -Id $gui.Id }
    }

    & dotnet FleetMate.CLI\bin\Debug\net10.0-windows\win-x64\fleetmate.dll login --check --desktop --strict --defer-browser --json
    $serviceExit = $LASTEXITCODE
    if ($HeadlessExe) {
        & $HeadlessExe --headless-tdx-sso | Out-Host
    }
    else {
        & $guiExe.FullName --headless-tdx-sso | Out-Host
    }
    $tdxExit = $LASTEXITCODE
    if ($serviceExit -or $tdxExit) {
        throw "Desktop smoke failed (services=$serviceExit, TeamDynamix=$tdxExit)"
    }
}
finally {
    Pop-Location
}
