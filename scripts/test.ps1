$ErrorActionPreference = "Stop"

$projectRoot = Split-Path -Parent $PSScriptRoot
dotnet run `
    --project (Join-Path $projectRoot "tests\MFYWork.Toolbox.SmokeTests\MFYWork.Toolbox.SmokeTests.csproj") `
    -c Release `
    --nologo
if ($LASTEXITCODE -ne 0) {
    throw "测试失败，退出码：$LASTEXITCODE"
}
