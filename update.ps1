# Builds the server into its own folder and points Claude Code at it.
# Works while Claude is open: running sessions keep their old copy until restarted.
#   .\update.ps1                  read-only (default)
#   .\update.ps1 -Mode study      also allows study_options, on separate copies
#   .\update.ps1 -Mode operate    also allows run_analysis and save_model_as
param([ValidateSet('read-only', 'study', 'operate')][string]$Mode = 'read-only')
$ErrorActionPreference = 'Stop'

$dotnet = Join-Path $env:ProgramFiles 'dotnet\dotnet.exe'
$project = Join-Path $PSScriptRoot 'src\EtabsMcp\EtabsMcp.csproj'
$version = ([xml](Get-Content $project)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
$releases = Join-Path $PSScriptRoot 'publish\releases'
$target = Join-Path $releases ('{0}-{1:yyyyMMdd-HHmmss}' -f $version, (Get-Date))

& $dotnet publish $project -c Release -o $target -v q --nologo
if ($LASTEXITCODE -ne 0) { throw 'The build failed. Claude still uses the previous version.' }
$exe = Join-Path $target 'etabs-mcp.exe'
if (-not (Test-Path $exe)) { throw "The build did not create $exe. Claude still uses the previous version." }

# Remove fails when nothing is registered yet, which is fine.
$ErrorActionPreference = 'Continue'
claude mcp remove etabs -s user | Out-Null
claude mcp add --scope user etabs '--' $exe --mode $Mode
if ($LASTEXITCODE -ne 0) { throw "Could not register the server. Run: claude mcp add --scope user etabs -- `"$exe`" --mode $Mode" }

# Keep the newest three releases, and any that is still running.
$running = @(Get-Process etabs-mcp -ErrorAction SilentlyContinue | ForEach-Object { Split-Path $_.Path })
Get-ChildItem $releases -Directory | Sort-Object CreationTime -Descending | Select-Object -Skip 3 |
    Where-Object { $running -notcontains $_.FullName } | Remove-Item -Recurse -Force

Write-Host "ETABS MCP $version is installed in $Mode mode. Restart Claude to use it."
