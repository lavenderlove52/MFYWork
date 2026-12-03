$ErrorActionPreference = "Stop"
$buildScript = Join-Path $PSScriptRoot "scripts\build.ps1"
& $buildScript
