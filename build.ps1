#Requires -Version 7.0
<#
.SYNOPSIS
    Builds FleetMate (CLI + GUI) with enterprise code signing.

.PARAMETER Sign
    Sign binaries with enterprise certificate (required to run on WDAC-enforced systems)

.PARAMETER Thumbprint
    Override certificate thumbprint (auto-detected from cert store if not specified)

.PARAMETER Clean
    Clean build artifacts before building

.PARAMETER Publish
    Create single-file self-contained executables

.PARAMETER GUI
    Build the desktop app (the WinUI 3 project FleetMate.WinUI) in addition to
    the CLI: both editions, FleetMate as fleetmate-gui.exe and TicketsMate as
    TicketsMate.exe, each a publish folder under publish\winui\<Edition>

.PARAMETER GUIOnly
    Build and sign only the desktop app

.PARAMETER CLIOnly
    Build and sign only the CLI project  

.PARAMETER PkgOnly
    Create .pkg package from existing binaries (skip build)

.PARAMETER BuildVersion
    Stamp this YYYY.MM.DD.HHMM version instead of the current Pacific time.
    The release workflow passes the tag, so every artifact carries it.

.PARAMETER WinUI
    The same as -GUI, kept for scripts that already pass it

.PARAMETER WinUIOnly
    The same as -GUIOnly, kept for scripts that already pass it

.PARAMETER AllArchitectures
    Publish the desktop app for win-x64 and win-arm64 in one run, into
    publish\winui\<arch>\<Edition>. Without it, one architecture (-GuiRuntime,
    else the host's) goes into publish\winui\<Edition>.

.PARAMETER Launch
    After building and signing, launch the desktop app (FleetMate edition)

.EXAMPLE
    .\build.ps1 -Sign -GUI
    # Build CLI + GUI with auto-detected enterprise cert

.EXAMPLE
    .\build.ps1 -Sign -GUIOnly -Launch
    # Build, sign, and launch just the GUI

.EXAMPLE
    .\build.ps1 -Sign -Thumbprint "ABCDEF..."
    # Build with specific certificate thumbprint
#>

[CmdletBinding()]
param(
    [switch]$Sign,
    [string]$Thumbprint,
    [switch]$Clean,
    [switch]$Publish,
    [switch]$GUI,
    [switch]$GUIOnly,
    [switch]$WinUI,
    [switch]$WinUIOnly,
    [switch]$CLIOnly,
    [switch]$PkgOnly,
    [switch]$Msi,
    [switch]$MsiOnly,
    [switch]$NoSign,
    [switch]$Launch,
    # Runtime identifier for the desktop app publish. Defaults to the host's
    # architecture; set explicitly to cross-build (e.g. win-arm64 from an x64
    # box for the ARM fleet).
    [ValidateSet('win-x64', 'win-arm64')]
    [string]$GuiRuntime,
    # Publish the desktop app for both architectures in one run, as the MSI
    # staging path does. Each lands in publish\winui\<arch>\<Edition>.
    # Without it the app is published for one architecture (-GuiRuntime,
    # else the host's) into publish\winui\<Edition>.
    [switch]$AllArchitectures,
    [ValidatePattern('^\d{4}\.\d{2}\.\d{2}\.\d{4}$')]
    [string]$BuildVersion
)

$ErrorActionPreference = 'Stop'
$RootDir = $PSScriptRoot

# Enterprise certificate configuration — matches CN used by Cimian build scripts
$EnterpriseCertCN = $env:ENTERPRISE_CERT_CN ?? 'Enterprise Code Signing Certificate'
# Fallback subject substring search
$EnterpriseCertSubject = $env:CIMIAN_CERT_SUBJECT ?? 'ExampleOrgU'

function Write-BuildLog {
    param([string]$Message, [ValidateSet("INFO","WARNING","ERROR","SUCCESS")][string]$Level = "INFO")
    $color = switch ($Level) { "INFO" { "Cyan" } "WARNING" { "Yellow" } "ERROR" { "Red" } "SUCCESS" { "Green" } }
    Write-Host "[$Level] " -NoNewline -ForegroundColor $color
    Write-Host $Message
}

function Get-SigningCertThumbprint {
    param([string]$OverrideThumbprint = $null)

    # Explicit thumbprint from param or environment variable
    $explicit = $OverrideThumbprint
    if (-not $explicit -and $env:CERT_THUMBPRINT) { $explicit = $env:CERT_THUMBPRINT }
    if ($explicit) {
        foreach ($store in @('CurrentUser', 'LocalMachine')) {
            $cert = Get-ChildItem "Cert:\$store\My\$explicit" -ErrorAction SilentlyContinue
            if ($cert -and $cert.HasPrivateKey) {
                return @{ Thumbprint = $explicit; Store = $store }
            }
        }
        throw "Certificate with thumbprint '$explicit' not found in cert stores."
    }

    # Auto-detect by CN (matches Cimian enterprise cert pattern)
    foreach ($store in @('CurrentUser', 'LocalMachine')) {
        $cert = Get-ChildItem "Cert:\$store\My" -ErrorAction SilentlyContinue |
            Where-Object { $_.HasPrivateKey -and ($_.Subject -like "*$EnterpriseCertCN*" -or $_.Subject -like "*$EnterpriseCertSubject*") } |
            Sort-Object NotAfter -Descending |
            Select-Object -First 1
        if ($cert) { return @{ Thumbprint = $cert.Thumbprint; Store = $store } }
    }
    return $null
}

function Get-SignToolPath {
    # Check PATH — prefer arm64 or x64 variant
    $c = Get-Command signtool.exe -ErrorAction SilentlyContinue
    if ($c) { return $c.Source }

    # Search Windows SDK — prefer arm64 on ARM64 systems, fall back to x64
    $programFilesx86 = [Environment]::GetFolderPath('ProgramFilesX86')
    $searchRoot = Join-Path $programFilesx86 "Windows Kits\10\bin"

    if (Test-Path $searchRoot) {
        # On ARM64, prefer arm64 signtool; on x64, prefer x64
        $arch = if ([System.Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture -eq 'Arm64') { 'arm64' } else { 'x64' }
        $candidates = Get-ChildItem -Path $searchRoot -Recurse -Filter "signtool.exe" -ErrorAction SilentlyContinue |
            Sort-Object @{ Expression = { if ($_.FullName -match "\\$arch\\") { 0 } else { 1 } }; Ascending = $true },
                        @{ Expression = { $_.Directory.Parent.Name }; Descending = $true }
        if ($candidates.Count -gt 0) { return $candidates[0].FullName }
    }
    return $null
}

function Invoke-SignArtifact {
    param([string]$Path, [string]$Thumbprint, [string]$Store = "CurrentUser", [int]$MaxAttempts = 4)

    if (-not (Test-Path -LiteralPath $Path)) { throw "File not found: $Path" }

    $signToolExe = Get-SignToolPath
    if (-not $signToolExe) { throw "signtool.exe not found. Install Windows 10/11 SDK with Signing Tools." }

    Write-BuildLog "  signtool: $signToolExe" "INFO"

    # CurrentUser store: just /s My; LocalMachine store: add /sm
    $storeParam = if ($Store -eq 'LocalMachine') { @('/s', 'My', '/sm') } else { @('/s', 'My') }

    $tsas = @(
        'http://timestamp.digicert.com',
        'http://timestamp.sectigo.com',
        'http://timestamp.entrust.net/TSS/RFC3161sha2TS'
    )

    $attempt = 0
    while ($attempt -lt $MaxAttempts) {
        $attempt++
        foreach ($tsa in $tsas) {
            $signArgs = @('sign') + $storeParam + @(
                '/sha1', $Thumbprint,
                '/fd', 'SHA256',
                '/td', 'SHA256',
                '/tr', $tsa,
                '/v',
                $Path
            )
            Write-BuildLog "Signing [$tsa] (attempt $attempt): $(Split-Path $Path -Leaf)"
            # Pipe to Out-Host so signtool's /v output (cert details) goes to the
            # host, not the success stream — otherwise it pollutes the return value
            # of any function that calls this (e.g. Build-MsiPackage).
            & $signToolExe @signArgs | Out-Host
            if ($LASTEXITCODE -eq 0) {
                Write-BuildLog "Signed: $(Split-Path $Path -Leaf)" "SUCCESS"
                return
            }
            Write-BuildLog "Attempt $attempt failed (exit $LASTEXITCODE)" "WARNING"
            Start-Sleep -Seconds (2 * $attempt)
        }
    }
    throw "Signing failed after $MaxAttempts attempts: $Path"
}

function Get-WinUIFirstPartyBinaries {
    # The binaries in a WinUI publish folder that this project builds: the
    # edition's exe and dll (fleetmate-gui.* or <Edition>.*), FleetMate.Core,
    # and any satellite assembly of those. Microsoft's files in the folder (.NET,
    # the Windows App SDK) arrive signed and third-party libraries keep their
    # publishers' signatures or lack of them, so none of those are re-signed.
    param([Parameter(Mandatory)][string]$Directory)

    $names = @('FleetMate', 'fleetmate-gui') + @(& "$RootDir\scripts\Get-Editions.ps1") | Select-Object -Unique
    $pattern = '^(' + (($names | ForEach-Object { [regex]::Escape($_) }) -join '|') + ')\.'
    Get-ChildItem -Path $Directory -Recurse -File |
        Where-Object { $_.Extension -in '.exe', '.dll' -and $_.Name -match $pattern } |
        Sort-Object FullName |
        ForEach-Object FullName
}

function Publish-DesktopApp {
    # Publishes the WinUI 3 desktop app for one edition and architecture into
    # $OutDir, stamped with the calendar version: the exact version as
    # InformationalVersion (what the About page shows) and a numeric form for
    # AssemblyVersion and FileVersion. The publish is a folder, not a single
    # file: the exe sits beside its dlls, runtime config, PRI and the Windows
    # App SDK. FleetMate publishes fleetmate-gui.exe; every other edition
    # publishes <Edition>.exe.
    param(
        [Parameter(Mandatory)][string]$Edition,
        [Parameter(Mandatory)][ValidateSet('win-x64', 'win-arm64')][string]$Rid,
        [Parameter(Mandatory)][string]$OutDir,
        [Parameter(Mandatory)][string]$FileVersion
    )

    $platform = if ($Rid -eq 'win-arm64') { 'ARM64' } else { 'x64' }
    $asmVer = (($FileVersion -split '\.') | ForEach-Object { [int]$_ }) -join '.'
    # Pipe to Out-Host so dotnet's stdout does not pollute a caller's return value.
    & dotnet publish "$RootDir\FleetMate.WinUI\FleetMate.WinUI.csproj" `
        --configuration Release `
        --runtime $Rid `
        --self-contained true `
        -p:Platform=$platform `
        -p:Edition=$Edition `
        -p:SignDevBuild=false `
        -p:Version=$asmVer `
        -p:InformationalVersion=$FileVersion `
        -p:IncludeSourceRevisionInInformationalVersion=false `
        --output $OutDir | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "$Edition desktop app publish failed ($Rid)" }

    $exeName = if ($Edition -eq 'FleetMate') { 'fleetmate-gui.exe' } else { "$Edition.exe" }
    $exe = Join-Path $OutDir $exeName
    if (-not (Test-Path $exe)) { throw "Published desktop app exe not found: $exe" }
    return $exe
}

function Get-PacificNow {
    # Version stamps are read by people here, not by the build agent: hosted
    # agents run in UTC, so an afternoon build was landing with the next
    # evening's clock time (a 13:35 build stamped .2035). Resolve to Pacific so
    # the version matches the wall clock of whoever cut it. DST is handled by
    # the zone, so this is PST or PDT as appropriate.
    #
    # The zone id differs by platform and PowerShell edition — Windows
    # PowerShell 5.1 knows only the Windows id, while .NET on Linux (and .NET 6+
    # on Windows) also accepts the IANA id — so try both.
    foreach ($id in @('Pacific Standard Time', 'America/Los_Angeles')) {
        try {
            $tz = [System.TimeZoneInfo]::FindSystemTimeZoneById($id)
            return [System.TimeZoneInfo]::ConvertTimeFromUtc([DateTime]::UtcNow, $tz)
        }
        catch {
            # try the next id
        }
    }

    # Never block a build over a timezone lookup; stamp local time and say so.
    Write-BuildLog "Pacific time zone not found on this host; stamping local time instead" "WARNING"
    return Get-Date
}

function Get-BuildVersion {
    $now = if ($BuildVersion) {
        [datetime]::ParseExact($BuildVersion, 'yyyy.MM.dd.HHmm', [System.Globalization.CultureInfo]::InvariantCulture)
    } else {
        Get-PacificNow
    }
    # Authoritative binary/release/pkgsinfo version: YYYY.MM.DD.HHMM. This is
    # what appears in artifact filenames and what cimiimport derives the Cimian
    # package version from.
    $fullVersion = $now.ToString("yyyy.MM.dd.HHmm")
    $semanticVersion = $now.ToString("yyyy.M.d")
    # MSI ProductVersion fields are capped (major/minor <= 255, build <= 65535),
    # so the 4-digit-year calendar version is illegal there. Mirror the exact
    # scheme CimianTools uses internally: yy.M.(day*100+hour) — e.g. calendar
    # 2026.06.24.05xx -> MSI 26.6.2405. The filename/pkgsinfo still carry Full.
    $msiVersion = "{0}.{1}.{2}" -f ($now.Year - 2000), $now.Month, ($now.Day * 100 + $now.Hour)

    return @{
        Full = $fullVersion
        Semantic = $semanticVersion
        Msi = $msiVersion
    }
}

function Build-PkgPackage {
    param(
        [hashtable]$Version,
        [switch]$Sign,
        [string]$Thumbprint
    )
    
    Write-BuildLog "Creating .pkg package..." "INFO"
    
    $publishDir = Join-Path $RootDir "publish"
    $fleetmatePath = Join-Path $publishDir "fleetmate.dll"
    
    # Check if published binaries exist
    if (-not (Test-Path $publishDir)) {
        Write-BuildLog "Publish directory not found: $publishDir" "WARNING"
        Write-BuildLog "Run with -Publish first to create binaries" "INFO"
        return $null
    }
    
    if (-not (Test-Path $fleetmatePath)) {
        Write-BuildLog "fleetmate.dll not found: $fleetmatePath" "WARNING"
        return $null
    }
    
    # Create temporary .pkg build directory
    $pkgTempDir = Join-Path $RootDir "build\pkg_temp"
    if (Test-Path $pkgTempDir) { Remove-Item $pkgTempDir -Recurse -Force }
    New-Item -ItemType Directory -Path $pkgTempDir -Force | Out-Null
    
    # Create payload directory and copy all published files
    $payloadDir = Join-Path $pkgTempDir "payload"
    New-Item -ItemType Directory -Path $payloadDir -Force | Out-Null
    
    Write-BuildLog "Copying FleetMate binaries to .pkg payload..." "INFO"
    Copy-Item "$publishDir\*" $payloadDir -Recurse -Force
    
    # Create scripts directory and copy install scripts if they exist
    $scriptsDir = Join-Path $pkgTempDir "scripts"
    New-Item -ItemType Directory -Path $scriptsDir -Force | Out-Null
    
    $releaseVersion = $Version.Full
    $semanticVersion = $Version.Semantic
    
    # Copy or create postinstall script
    $postinstallTemplatePath = Join-Path $RootDir "scripts\postinstall.ps1"
    $postinstallPath = Join-Path $scriptsDir "postinstall.ps1"
    if (Test-Path $postinstallTemplatePath) {
        $postinstallTemplate = Get-Content $postinstallTemplatePath -Raw
        $postinstallContent = $postinstallTemplate -replace '\{\{VERSION\}\}', $semanticVersion
        $postinstallContent | Set-Content $postinstallPath -Encoding UTF8
        Write-BuildLog "Created postinstall.ps1 script" "INFO"
    } else {
        # Create default postinstall script
        $defaultPostinstall = @'
# FleetMate Postinstall Script
# Version: {{VERSION}}
Write-Host "FleetMate {{VERSION}} installed successfully"
'@
        $defaultPostinstall -replace '\{\{VERSION\}\}', $semanticVersion | Set-Content $postinstallPath -Encoding UTF8
        Write-BuildLog "Created default postinstall.ps1 script" "INFO"
    }
    
    # Copy or create preinstall script
    $preinstallTemplatePath = Join-Path $RootDir "scripts\preinstall.ps1"
    $preinstallPath = Join-Path $scriptsDir "preinstall.ps1"
    if (Test-Path $preinstallTemplatePath) {
        $preinstallTemplate = Get-Content $preinstallTemplatePath -Raw
        $preinstallContent = $preinstallTemplate -replace '\{\{VERSION\}\}', $semanticVersion
        $preinstallContent | Set-Content $preinstallPath -Encoding UTF8
        Write-BuildLog "Created preinstall.ps1 script" "INFO"
    }
    
    # Create build-info.yaml
    $buildInfoPath = Join-Path $pkgTempDir "build-info.yaml"
    $buildInfoContent = @"
name: FleetMate
display_name: FleetMate CLI
version: $releaseVersion
description: Enterprise IT asset management and automation CLI
installer_type: copy_from_dmg
installs:
  - path: C:\Program Files\FleetMate
    type: application
"@
    $buildInfoContent | Set-Content $buildInfoPath -Encoding UTF8
    Write-BuildLog "Created build-info.yaml with version $releaseVersion" "INFO"
    
    # Check for cimipkg in PATH or in CimianTools
    $cimipkgPath = $null
    $cimipkgCmd = Get-Command cimipkg.exe -ErrorAction SilentlyContinue
    if ($cimipkgCmd) {
        $cimipkgPath = $cimipkgCmd.Source
    } else {
        # Try to find in CimianTools release directory
        $cimianToolsPath = Join-Path (Split-Path (Split-Path $RootDir)) "packages\CimianTools\release"
        $possiblePaths = @(
            (Join-Path $cimianToolsPath "x64\cimipkg.exe"),
            (Join-Path $cimianToolsPath "arm64\cimipkg.exe")
        )
        foreach ($path in $possiblePaths) {
            if (Test-Path $path) {
                $cimipkgPath = $path
                break
            }
        }
    }
    
    if (-not $cimipkgPath) {
        Write-BuildLog "cimipkg.exe not found in PATH or CimianTools" "ERROR"
        Write-BuildLog "Build cimipkg from packages\CimianTools or add to PATH" "INFO"
        Remove-Item $pkgTempDir -Recurse -Force -ErrorAction SilentlyContinue
        return $null
    }
    
    Write-BuildLog "Using cimipkg: $cimipkgPath" "INFO"
    
    # Build the .pkg package using cimipkg
    try {
        $cimipkgArgs = @("--verbose", $pkgTempDir)
        
        Write-BuildLog "Running cimipkg to create .pkg package..." "INFO"
        $process = Start-Process -FilePath $cimipkgPath -ArgumentList $cimipkgArgs -Wait -NoNewWindow -PassThru
        
        if ($process.ExitCode -eq 0) {
            Write-BuildLog ".pkg package created successfully" "SUCCESS"
            
            # Look for the created .pkg file in the build subdirectory
            $buildDir = Join-Path $pkgTempDir "build"
            if (Test-Path $buildDir) {
                $createdPkgFiles = Get-ChildItem -Path $buildDir -Filter "*.pkg"
                foreach ($pkgFile in $createdPkgFiles) {
                    $pkgSize = $pkgFile.Length
                    Write-BuildLog ".pkg package: $($pkgFile.Name) ($([math]::Round($pkgSize / 1MB, 2)) MB)" "INFO"
                    
                    # Move to release directory with versioned naming
                    $releaseDir = Join-Path $RootDir "release"
                    if (-not (Test-Path $releaseDir)) {
                        New-Item -ItemType Directory -Path $releaseDir -Force | Out-Null
                    }
                    $targetPath = Join-Path $releaseDir "FleetMate-$releaseVersion.pkg"
                    Copy-Item $pkgFile.FullName $targetPath -Force
                    Write-BuildLog "Package saved to: $targetPath" "SUCCESS"
                    
                    return $targetPath
                }
            } else {
                Write-BuildLog "Build directory not found after cimipkg execution: $buildDir" "WARNING"
            }
        } else {
            Write-BuildLog "Failed to create .pkg package (exit code: $($process.ExitCode))" "ERROR"
        }
    }
    catch {
        Write-BuildLog "Error creating .pkg package: $_" "ERROR"
    }
    finally {
        # Clean up temporary directory
        Remove-Item $pkgTempDir -Recurse -Force -ErrorAction SilentlyContinue
    }
    
    return $null
}

function Build-MsiPackage {
    param(
        [hashtable]$Version,
        [switch]$Sign,
        [string]$Thumbprint,
        [string]$Store = "CurrentUser",
        [string[]]$Arches = @('x64', 'arm64')
    )

    $msiVer = $Version.Msi        # MSI-safe internal ProductVersion (yy.M.ddHH)
    $fileVer = $Version.Full      # calendar version for filename + pkgsinfo
    Write-BuildLog "Creating MSI package(s) v$fileVer (MSI ProductVersion $msiVer)..." "INFO"

    $wixproj = Join-Path $RootDir "FleetMate.Installer\FleetMate.Installer.wixproj"
    if (-not (Test-Path $wixproj)) { throw "WiX project not found: $wixproj" }
    $ticketsWixproj = Join-Path $RootDir "TicketsMate.Installer\TicketsMate.Installer.wixproj"
    if (-not (Test-Path $ticketsWixproj)) { throw "WiX project not found: $ticketsWixproj" }

    $releaseDir = Join-Path $RootDir "release"
    New-Item -ItemType Directory -Path $releaseDir -Force | Out-Null

    $results = @()
    foreach ($arch in $Arches) {
        $rid = "win-$arch"
        $staging = Join-Path $RootDir "publish\msi-staging\$arch"

        # Publish the self-contained single-file CLI (one exe = whole payload).
        # Inject the calendar version so `fleetmate --version` reports YYYY.MM.DD.HHMM.
        # AssemblyVersion/FileVersion need numeric fields (<=65535), so derive a
        # numeric form; InformationalVersion is a free string (the exact calendar
        # version) and IncludeSourceRevision... off drops the +githash suffix.
        $asmVer = (($fileVer -split '\.') | ForEach-Object { [int]$_ }) -join '.'
        Write-BuildLog "Publishing CLI ($rid) into MSI staging (v$fileVer)..." "INFO"
        # Pipe to Out-Host so dotnet's stdout does not pollute this function's
        # return value (which must be only the MSI paths).
        & dotnet publish "$RootDir\FleetMate.CLI\FleetMate.CLI.csproj" `
            --configuration Release `
            --runtime $rid `
            --self-contained true `
            -p:PublishSingleFile=true `
            -p:EnableCompressionInSingleFile=true `
            -p:Version=$asmVer `
            -p:InformationalVersion=$fileVer `
            -p:IncludeSourceRevisionInInformationalVersion=false `
            --output $staging | Out-Host
        if ($LASTEXITCODE -ne 0) { throw "CLI publish failed ($rid)" }

        $exe = Join-Path $staging "fleetmate.exe"
        if (-not (Test-Path $exe)) { throw "Published CLI exe not found: $exe" }

        # Publish the WinUI desktop app beside it, as a folder: the MSI packages
        # the whole folder, with fleetmate-gui.exe at its top.
        $guiStaging = Join-Path $staging "gui"
        Write-BuildLog "Publishing desktop app ($rid) into MSI staging (v$fileVer)..." "INFO"
        $guiExe = Publish-DesktopApp -Edition FleetMate -Rid $rid -OutDir $guiStaging -FileVersion $fileVer

        # Sign the payload exes and our own dlls BEFORE they are embedded in the
        # MSI cab; Microsoft's and third parties' files keep their own signatures.
        if ($Sign -and $Thumbprint) {
            Invoke-SignArtifact -Path $exe -Thumbprint $Thumbprint -Store $Store
            foreach ($path in (Get-WinUIFirstPartyBinaries -Directory $guiStaging)) {
                Invoke-SignArtifact -Path $path -Thumbprint $Thumbprint -Store $Store
            }
        }

        Write-BuildLog "Building MSI ($arch)..." "INFO"
        & dotnet build $wixproj `
            --configuration Release `
            -p:Platform=$arch `
            -p:ProductVersion=$msiVer `
            -p:CalendarVersion=$fileVer `
            -p:BinDir=$staging `
            -p:GuiDir=$guiStaging | Out-Host
        if ($LASTEXITCODE -ne 0) { throw "MSI build failed ($arch)" }

        $msi = Join-Path $RootDir "FleetMate.Installer\bin\$arch\Release\FleetMate-$arch.msi"
        if (-not (Test-Path $msi)) { throw "MSI not found after build: $msi" }

        # Sign the MSI itself.
        if ($Sign -and $Thumbprint) {
            Invoke-SignArtifact -Path $msi -Thumbprint $Thumbprint -Store $Store
        }

        # Versioned name the pipeline/cimiimport fetches, using the full calendar
        # version: FleetMate-<arch>-YYYY.MM.DD.HHMM.msi (matches CimianTools).
        $dest = Join-Path $releaseDir "FleetMate-$arch-$fileVer.msi"
        Copy-Item $msi $dest -Force
        Write-BuildLog "MSI saved to: $dest" "SUCCESS"
        $results += $dest

        # TicketsMate: the same GUI built as the Tickets-only edition, in an
        # MSI of its own so it installs beside FleetMate.
        $ticketsStaging = Join-Path $RootDir "publish\msi-staging-ticketsmate\$arch"
        Write-BuildLog "Publishing TicketsMate ($rid) into MSI staging (v$fileVer)..." "INFO"
        $ticketsExe = Publish-DesktopApp -Edition TicketsMate -Rid $rid -OutDir $ticketsStaging -FileVersion $fileVer
        if ($Sign -and $Thumbprint) {
            foreach ($path in (Get-WinUIFirstPartyBinaries -Directory $ticketsStaging)) {
                Invoke-SignArtifact -Path $path -Thumbprint $Thumbprint -Store $Store
            }
        }

        Write-BuildLog "Building TicketsMate MSI ($arch)..." "INFO"
        & dotnet build $ticketsWixproj `
            --configuration Release `
            -p:Platform=$arch `
            -p:ProductVersion=$msiVer `
            -p:CalendarVersion=$fileVer `
            -p:BinDir=$ticketsStaging | Out-Host
        if ($LASTEXITCODE -ne 0) { throw "TicketsMate MSI build failed ($arch)" }

        $ticketsMsi = Join-Path $RootDir "TicketsMate.Installer\bin\$arch\Release\TicketsMate-$arch.msi"
        if (-not (Test-Path $ticketsMsi)) { throw "TicketsMate MSI not found after build: $ticketsMsi" }
        if ($Sign -and $Thumbprint) {
            Invoke-SignArtifact -Path $ticketsMsi -Thumbprint $Thumbprint -Store $Store
        }

        $ticketsDest = Join-Path $releaseDir "TicketsMate-$arch-$fileVer.msi"
        Copy-Item $ticketsMsi $ticketsDest -Force
        Write-BuildLog "MSI saved to: $ticketsDest" "SUCCESS"
        $results += $ticketsDest
    }

    return $results
}

# Main execution
try {
    Write-Host "`n=== FleetMate Build ===" -ForegroundColor Cyan

    # Determine what to build. The desktop app is the WinUI project; -WinUI and
    # -WinUIOnly are the older names for -GUI and -GUIOnly.
    $buildCLI = -not $GUIOnly -and -not $WinUIOnly
    $buildGUI  = $GUI -or $GUIOnly -or $WinUI -or $WinUIOnly

    # Default with no flags: build + sign everything (CLI + GUI)
    if (-not $buildCLI -and -not $buildGUI) {
        $buildCLI = $true
        $buildGUI = $true
    }
    # Default to a signed build for local dev, but never in CI: -NoSign (used by
    # release.yml) keeps the build unsigned — the internal pipeline signs later.
    if (-not $Sign -and -not $NoSign -and -not $PkgOnly -and -not $MsiOnly) {
        Write-BuildLog "No -Sign flag specified — defaulting to signed build" "INFO"
        $Sign = $true
    }

    # Clean if requested
    if ($Clean) {
        Write-BuildLog "Cleaning build artifacts..."
        foreach ($proj in @('FleetMate.CLI', 'FleetMate.GUI', 'FleetMate.WinUI', 'FleetMate.Core')) {
            Remove-Item -Path "$RootDir\$proj\bin" -Recurse -Force -ErrorAction SilentlyContinue
            Remove-Item -Path "$RootDir\$proj\obj" -Recurse -Force -ErrorAction SilentlyContinue
        }
    }

    # Resolve signing cert
    $certInfo = $null
    if ($Sign) {
        $certInfo = Get-SigningCertThumbprint -OverrideThumbprint $Thumbprint
        if (-not $certInfo) {
            throw "No enterprise signing certificate found. Install the enterprise cert or pass -Thumbprint."
        }
        Write-BuildLog "Signing with certificate: $($certInfo.Thumbprint) (Store: $($certInfo.Store))" "SUCCESS"
    }

    # --- Build CLI ---
    if ($buildCLI -and -not $PkgOnly -and -not $MsiOnly) {
        Write-BuildLog "Building FleetMate CLI..."
        if ($Publish) {
            # Publish for the host architecture unless asked otherwise: the
            # single-file CLI only runs on the architecture it was published
            # for, and the fleet package is x64.
            $cliRid = if ($GuiRuntime) {
                $GuiRuntime
            } elseif ([System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture -eq 'Arm64') {
                'win-arm64'
            } else {
                'win-x64'
            }
            Write-BuildLog "  runtime: $cliRid" "INFO"
            & dotnet publish "$RootDir\FleetMate.CLI\FleetMate.CLI.csproj" `
                --configuration Release `
                --runtime $cliRid `
                --self-contained true `
                -p:PublishSingleFile=true `
                -p:EnableCompressionInSingleFile=true `
                --output "$RootDir\publish\cli"
        } else {
            foreach ($rid in @('win-x64', 'win-arm64')) {
                & dotnet build "$RootDir\FleetMate.CLI\FleetMate.CLI.csproj" --configuration Release -r $rid
                if ($LASTEXITCODE -ne 0) { throw "CLI build failed ($rid)" }
            }
        }
        Write-BuildLog "CLI build completed" "SUCCESS"

        if ($Sign -and $certInfo) {
            if ($Publish) {
                $cliExe = "$RootDir\publish\cli\fleetmate.exe"
                if (Test-Path $cliExe) {
                    Invoke-SignArtifact -Path $cliExe -Thumbprint $certInfo.Thumbprint -Store $certInfo.Store
                } else {
                    Write-BuildLog "CLI exe not found at: $cliExe" "WARNING"
                }
            } else {
                foreach ($rid in @('win-x64', 'win-arm64')) {
                    $cliExe = "$RootDir\FleetMate.CLI\bin\Release\net10.0-windows\$rid\fleetmate.exe"
                    if (Test-Path $cliExe) {
                        Invoke-SignArtifact -Path $cliExe -Thumbprint $certInfo.Thumbprint -Store $certInfo.Store
                    } else {
                        Write-BuildLog "CLI exe not found at: $cliExe" "WARNING"
                    }
                }
            }
        }
    }

    # --- Build the desktop app (WinUI 3) ---
    if ($buildGUI -and -not $PkgOnly -and -not $MsiOnly) {
        # Unpackaged and self-contained (.NET and the Windows App SDK), so it is a
        # folder of files rather than a single exe. Both editions, as the MSIs
        # carry both: publish\winui\<Edition>\fleetmate-gui.exe (FleetMate) and
        # publish\winui\<Edition>\TicketsMate.exe. Follows the host architecture
        # unless told otherwise (-GuiRuntime), or builds both with -AllArchitectures.
        $guiRids = if ($AllArchitectures) {
            @('win-x64', 'win-arm64')
        } elseif ($GuiRuntime) {
            @($GuiRuntime)
        } elseif ([System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture -eq 'Arm64') {
            @('win-arm64')
        } else {
            @('win-x64')
        }

        $guiFileVer = (Get-BuildVersion).Full
        Write-BuildLog "Desktop app version: $guiFileVer"

        foreach ($guiRid in $guiRids) {
            foreach ($edition in @(& "$RootDir\scripts\Get-Editions.ps1" -Installed)) {
                Write-BuildLog "Building $edition desktop app ($guiRid)..."
                $guiOutDir = if ($AllArchitectures) {
                    "$RootDir\publish\winui\$($guiRid -replace '^win-', '')\$edition"
                } else {
                    "$RootDir\publish\winui\$edition"
                }
                [void](Publish-DesktopApp -Edition $edition -Rid $guiRid -OutDir $guiOutDir -FileVersion $guiFileVer)

                if ($Sign -and $certInfo) {
                    foreach ($path in (Get-WinUIFirstPartyBinaries -Directory $guiOutDir)) {
                        Invoke-SignArtifact -Path $path -Thumbprint $certInfo.Thumbprint -Store $certInfo.Store
                    }
                }
            }
        }
        Write-BuildLog "Desktop app build completed" "SUCCESS"
    }

    # --- Summary ---
    Write-Host "`n=== Build Complete ===" -ForegroundColor Green

    # --- Launch GUI after build ---
    if ($Launch) {
        if (-not $buildGUI) {
            Write-BuildLog "Cannot launch: the desktop app was not built (add -GUI or -GUIOnly)" "WARNING"
        } else {
            $guiExe = if ($AllArchitectures) {
                $launchRid = if ([System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture -eq 'Arm64') { 'arm64' } else { 'x64' }
                "$RootDir\publish\winui\$launchRid\FleetMate\fleetmate-gui.exe"
            } else {
                "$RootDir\publish\winui\FleetMate\fleetmate-gui.exe"
            }
            if (Test-Path $guiExe) {
                Write-BuildLog "Launching: $guiExe" "INFO"
                Start-Process $guiExe
            } else {
                Write-BuildLog "Desktop app exe not found: $guiExe" "ERROR"
            }
        }
    }

    # Create .pkg if requested
    if ($PkgOnly) {
        $version = Get-BuildVersion
        $pkgPath = Build-PkgPackage -Version $version -Sign:$Sign -Thumbprint $certInfo.Thumbprint
        if ($pkgPath) {
            Write-Host "`n=== Package Created ===" -ForegroundColor Green
            Write-Host "  $(Split-Path $pkgPath -Leaf)" -ForegroundColor Cyan
        }
    }

    # Create MSI(s) if requested
    if ($Msi -or $MsiOnly) {
        $version = Get-BuildVersion
        $msiPaths = Build-MsiPackage -Version $version -Sign:$Sign -Thumbprint $certInfo.Thumbprint -Store ($certInfo.Store ?? 'CurrentUser')
        if ($msiPaths) {
            Write-Host "`n=== MSI(s) Created ===" -ForegroundColor Green
            foreach ($p in $msiPaths) { Write-Host "  $(Split-Path $p -Leaf)" -ForegroundColor Cyan }
        }
    }

} catch {
    Write-BuildLog "Build failed: $_" "ERROR"
    exit 1
}
