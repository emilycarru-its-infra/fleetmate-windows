<#
.SYNOPSIS
    The editions this source builds, read from Editions.props.
.DESCRIPTION
    Editions.props is the one list of edition names; MSBuild and the build
    scripts both read it. FleetMate comes first.
#>
$props = [xml](Get-Content -Raw (Join-Path $PSScriptRoot '..\Editions.props'))
$list = $props.Project.PropertyGroup.KnownEditions
$list -split ';' | Where-Object { $_ }
