$ErrorActionPreference = "Stop"

$projectRoot = Split-Path -Parent $PSScriptRoot
$outputRoot = Join-Path $projectRoot "artifacts\app"
$readerOutput = Join-Path $outputRoot "tools\one-line-reader\bin"
$readerManifestSource = Join-Path $projectRoot "tools\OneLineReader\tool.json"
$readerManifestTarget = Join-Path $outputRoot "tools\one-line-reader\tool.json"

New-Item -ItemType Directory -Path $outputRoot -Force | Out-Null
New-Item -ItemType Directory -Path $readerOutput -Force | Out-Null

dotnet publish (Join-Path $projectRoot "src\MFYWork.Toolbox\MFYWork.Toolbox.csproj") `
    -c Release `
    -o $outputRoot `
    --nologo
if ($LASTEXITCODE -ne 0) {
    throw "主界面发布失败，退出码：$LASTEXITCODE"
}

dotnet publish (Join-Path $projectRoot "tools\OneLineReader\src\MFYWork.Tools.OneLineReader\MFYWork.Tools.OneLineReader.csproj") `
    -c Release `
    -o $readerOutput `
    --nologo
if ($LASTEXITCODE -ne 0) {
    throw "一行阅读器发布失败，退出码：$LASTEXITCODE"
}

Copy-Item -LiteralPath $readerManifestSource -Destination $readerManifestTarget -Force

$toolbox = Get-Item -LiteralPath (Join-Path $outputRoot "MFYWork.Toolbox.exe")
$reader = Get-Item -LiteralPath (Join-Path $readerOutput "MFYWork.Tools.OneLineReader.exe")
Write-Host ("构建完成：{0}" -f $toolbox.FullName)
Write-Host ("阅读器：{0}" -f $reader.FullName)
