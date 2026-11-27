<#
  Builds Cinematic Music.
    .\build.ps1            -> Release build + tests, then runs the app
    .\build.ps1 -Publish   -> self-contained single-file exe in .\publish (no .NET install needed to run it)
#>
param([switch]$Publish, [switch]$NoRun)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

dotnet test tests/CinematicMusic.Core.Tests -c Release
if ($LASTEXITCODE -ne 0) { throw "Tests failed" }

if ($Publish) {
    dotnet publish src/CinematicMusic/CinematicMusic.csproj -c Release -r win-x64 --self-contained true `
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true `
        -o publish
    if ($LASTEXITCODE -ne 0) { throw "Publish failed" }
    Write-Host "`nPublished: $PSScriptRoot\publish\CinematicMusic.exe" -ForegroundColor Magenta
    if (-not $NoRun) { Start-Process "$PSScriptRoot\publish\CinematicMusic.exe" }
} else {
    dotnet build src/CinematicMusic/CinematicMusic.csproj -c Release
    if ($LASTEXITCODE -ne 0) { throw "Build failed" }
    if (-not $NoRun) { dotnet run --project src/CinematicMusic/CinematicMusic.csproj -c Release --no-build }
}
