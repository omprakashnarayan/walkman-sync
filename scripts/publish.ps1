param(
    [string]$Configuration = "Release",
    [string]$Runtime = "win-x64"
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$artifacts = Join-Path $root "artifacts"

dotnet publish (Join-Path $root "src/WalkmanSync.App/WalkmanSync.App.csproj") `
    -c $Configuration -r $Runtime --self-contained true `
    -p:PublishSingleFile=true `
    -o (Join-Path $artifacts "windows-app")

dotnet publish (Join-Path $root "src/WalkmanSync.Cli/WalkmanSync.Cli.csproj") `
    -c $Configuration -r $Runtime --self-contained true `
    -p:PublishSingleFile=true `
    -o (Join-Path $artifacts "windows-cli")

dotnet publish (Join-Path $root "src/WalkmanSync.Bridge/WalkmanSync.Bridge.csproj") `
    -c $Configuration `
    -o (Join-Path $artifacts "bridge")
