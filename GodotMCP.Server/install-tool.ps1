# install-tool.ps1 - Build, pack, and update the Godot MCP Server .NET global tool
#
# Usage: Run this script from anywhere (repo root or GodotMCP.Server/).
#
# Steps performed:
#   1. Uninstall any existing global GodotMCP.Server tool
#   2. Build the solution in Release mode
#   3. Pack the server project (creates .nupkg in GodotMCP.Server/nupkg/)
#   4. Update/install the global tool from the nupkg directory
#
# Equivalent manual commands:
#   dotnet tool uninstall --global GodotMCP.Server
#   dotnet build GD_MCP-Server.sln --configuration Release
#   dotnet pack GodotMCP.Server/GodotMCP.Server.csproj -c Release -o GodotMCP.Server/nupkg
#   dotnet tool update --global --add-source GodotMCP.Server/nupkg GodotMCP.Server
#
# To test with MCP Inspector (Node 22 LTS required; Node 25 crashes with V8 snapshot errors):
#   nvm use 22.21.1
#   npx --yes @modelcontextprotocol/inspector@0.16.2 godot-mcp
# Then open the printed URL that includes MCP_PROXY_AUTH_TOKEN.

# Script lives in GodotMCP.Server/; repo root is one level up.
$serverProjectDir = if ($PSScriptRoot) { $PSScriptRoot } else { Split-Path -Parent $MyInvocation.MyCommand.Definition }
$repoRoot = Split-Path -Parent $serverProjectDir
$solutionPath = Join-Path $repoRoot "GD_MCP-Server.sln"
$serverCsproj = Join-Path $serverProjectDir "GodotMCP.Server.csproj"
$nupkgPath = Join-Path $serverProjectDir "nupkg"

# Read <Version> from the server csproj so reinstall targets the packed package.
$packageVersion = ([xml](Get-Content $serverCsproj)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
if (-not $packageVersion) {
    Write-Error "Could not read <Version> from $serverCsproj"
    exit 1
}

Set-Location $repoRoot

# A running godot-mcp / Inspector session locks the global tool store and blocks reinstall.
Get-Process -Name "godot-mcp" -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 500

Write-Host "Uninstalling any existing GodotMCP.Server tool..." -ForegroundColor Yellow
dotnet tool uninstall --global GodotMCP.Server 2>$null
Remove-Item -Force (Join-Path $env:USERPROFILE ".dotnet\tools\godot-mcp.exe") -ErrorAction SilentlyContinue
Remove-Item -Recurse -Force (Join-Path $env:USERPROFILE ".dotnet\tools\.store\godotmcp.server") -ErrorAction SilentlyContinue

Write-Host "Building solution in Release mode..." -ForegroundColor Cyan
dotnet build $solutionPath --configuration Release
if ($LASTEXITCODE -ne 0) {
    Write-Error "Build failed."
    exit 1
}

if (-not (Test-Path $nupkgPath)) {
    New-Item -ItemType Directory -Path $nupkgPath | Out-Null
}

Write-Host "Packing GodotMCP.Server $packageVersion (output -> $nupkgPath)..." -ForegroundColor Cyan
dotnet pack $serverCsproj -c Release -o $nupkgPath
if ($LASTEXITCODE -ne 0) {
    Write-Error "Pack failed."
    exit 1
}

Write-Host "Installing global tool GodotMCP.Server $packageVersion from $nupkgPath..." -ForegroundColor Green
# Same package version will not replace via `update`; force a clean install of the freshly packed nupkg.
dotnet tool install --global --add-source $nupkgPath GodotMCP.Server --version $packageVersion
if ($LASTEXITCODE -ne 0) {
    Write-Host "Install with explicit version failed; trying without version..." -ForegroundColor Yellow
    dotnet tool install --global --add-source $nupkgPath GodotMCP.Server
}

if ($LASTEXITCODE -eq 0) {
    Write-Host ""
    Write-Host "Installation successful!" -ForegroundColor Green
    Write-Host "You can now run the server from anywhere using: " -NoNewline
    Write-Host "godot-mcp" -ForegroundColor Cyan
    Write-Host ""
    Write-Host "To test with MCP Inspector (Node 22 LTS required):" -ForegroundColor Magenta
    Write-Host "  nvm use 22.21.1"
    Write-Host "  npx --yes @modelcontextprotocol/inspector@0.16.2 godot-mcp"
    Write-Host "Open the printed URL that includes MCP_PROXY_AUTH_TOKEN." -ForegroundColor DarkGray
    Write-Host "Avoid Node 25 - it triggers the V8 startup snapshot FATAL error." -ForegroundColor DarkYellow
} else {
    Write-Error "Installation failed. Stop any running godot-mcp / Inspector process and retry."
    exit 1
}
