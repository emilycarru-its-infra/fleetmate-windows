<#
.SYNOPSIS
    The editions this source builds, read from Editions.props.
.DESCRIPTION
    Editions.props is the one list of edition names; MSBuild and the build
    scripts both read it. FleetMate comes first.
.PARAMETER Installed
    Only the editions that ship an installer (InstalledEditions).
#>
param([switch]$Installed)
$props = [xml](Get-Content -Raw (Join-Path $PSScriptRoot '..\Editions.props'))
$list = if ($Installed) { $props.Project.PropertyGroup.InstalledEditions } else { $props.Project.PropertyGroup.KnownEditions }
$list -split ';' | Where-Object { $_ }
