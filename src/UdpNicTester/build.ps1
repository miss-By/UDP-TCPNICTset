# One-shot build + self-test + publish for UdpNicTester.
# Usage: powershell -ExecutionPolicy Bypass -File build.ps1
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$out = Join-Path $root 'publish'
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$log = Join-Path $root "build-$stamp.log"

function Write-Step($msg) {
    $line = "[$stamp] $msg"
    Write-Host $line
    Add-Content -Path $log -Value $line
}

Write-Step "Build start: $root"
Push-Location $root
try {
    Write-Step '1/3 Core self-test (incl. UDP loopback smoke)'
    dotnet run --project Tests/UdpNicTester.Tests.csproj -c Release
    if ($LASTEXITCODE -ne 0) { throw "Self-test failed, exit code $LASTEXITCODE" }

    Write-Step '2/3 Build WPF app'
    dotnet build App/UdpNicTester.csproj -c Release
    if ($LASTEXITCODE -ne 0) { throw "Build failed, exit code $LASTEXITCODE" }

    Write-Step "3/3 Publish to $out"
    dotnet publish App/UdpNicTester.csproj -c Release -o $out --no-restore
    if ($LASTEXITCODE -ne 0) { throw "Publish failed, exit code $LASTEXITCODE" }

    $exe = Join-Path $out 'UdpNicTester.exe'
    if (-not (Test-Path $exe)) { throw "Publish output not found: $exe" }
    $hash = (Get-FileHash -Algorithm SHA256 $exe).Hash
    Write-Step "Done: $exe"
    Write-Step "SHA256: $hash"
    Write-Step "Log: $log"
}
finally {
    Pop-Location
}
