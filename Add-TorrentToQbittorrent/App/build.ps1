<#
.SYNOPSIS
    Builds Add-TorrentToQbittorrent.exe (native WinForms app) from AddTorrentApp.cs.
.DESCRIPTION
    Uses the C# compiler that ships with .NET Framework 4.x (part of Windows),
    so no SDK or Visual Studio is required. The executable is written to the
    parent folder, next to qBittorrentConfig.json.
.EXAMPLE
    .\App\build.ps1
#>

$ErrorActionPreference = 'Stop'

$frameworkDir = Join-Path -Path $env:WINDIR -ChildPath 'Microsoft.NET\Framework64\v4.0.30319'
if (-not (Test-Path -LiteralPath $frameworkDir)) {
    $frameworkDir = Join-Path -Path $env:WINDIR -ChildPath 'Microsoft.NET\Framework\v4.0.30319'
}
$csc = Join-Path -Path $frameworkDir -ChildPath 'csc.exe'
if (-not (Test-Path -LiteralPath $csc)) {
    Write-Error "csc.exe not found in '$frameworkDir'. .NET Framework 4.x is required."
    exit 1
}

$source = Join-Path -Path $PSScriptRoot -ChildPath 'AddTorrentApp.cs'
$output = Join-Path -Path (Split-Path -Path $PSScriptRoot -Parent) -ChildPath 'Add-TorrentToQbittorrent.exe'
$icon = Join-Path -Path $PSScriptRoot -ChildPath 'app.ico'

$cscArgs = @(
    '/nologo', '/target:winexe', '/optimize+', '/platform:anycpu',
    "/out:$output",
    '/r:System.dll', '/r:System.Core.dll', '/r:System.Drawing.dll', '/r:System.Windows.Forms.dll',
    "/r:$(Join-Path -Path $frameworkDir -ChildPath 'System.Net.Http.dll')",
    "/r:$(Join-Path -Path $frameworkDir -ChildPath 'System.Web.Extensions.dll')"
)
if (Test-Path -LiteralPath $icon) { $cscArgs += "/win32icon:$icon" }
$cscArgs += $source

& $csc $cscArgs
if ($LASTEXITCODE -ne 0) {
    Write-Error "Build failed (exit code $LASTEXITCODE)."
    exit 1
}
Write-Host "Built: $output" -ForegroundColor Green
