# Builds the widget and its installer.
#   .\build.ps1                 -> version from the .csproj
#   .\build.ps1 -Version 1.2.0  -> override (CI passes the git tag)
# Output: dist\CBConditions-Setup-<version>.exe
param([string]$Version)
$ErrorActionPreference = 'Stop'

$root = $PSScriptRoot
$proj = Join-Path $root 'src\CBConditions\CBConditions.csproj'

if (-not $Version) {
    $Version = ([xml](Get-Content $proj)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
}
Write-Host "Building CB Conditions v$Version" -ForegroundColor Cyan

$publish = Join-Path $root 'publish'
if (Test-Path $publish) { Remove-Item -Recurse -Force $publish }
dotnet publish $proj -c Release -o $publish "-p:Version=$Version"
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed" }

function Find-Iscc {
    @(
        "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
        "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
        "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
    ) | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
}

$iscc = Find-Iscc
if (-not $iscc) {
    if ($env:CI) {
        choco install innosetup -y --no-progress | Out-Host
        $iscc = Find-Iscc
    }
    if (-not $iscc) { throw "Inno Setup 6 not found. Install it with: winget install JRSoftware.InnoSetup" }
}

& $iscc "/DMyAppVersion=$Version" (Join-Path $root 'installer\CBConditions.iss')
if ($LASTEXITCODE -ne 0) { throw "Inno Setup failed" }

Get-ChildItem (Join-Path $root 'dist') -Filter "*$Version*.exe" | ForEach-Object {
    Write-Host ("Installer: {0} ({1:N1} MB)" -f $_.FullName, ($_.Length / 1MB)) -ForegroundColor Green
}
