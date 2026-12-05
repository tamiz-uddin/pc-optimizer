# Publishes PC Optimizer (Release, self-contained) and builds the MSI.
# Output: artifacts\installer\PCOptimizer-4.1.0-x64.msi
# Add -NativeAot to build with Native AOT (needs Visual Studio's "Desktop development with C++" workload).
param([switch]$NativeAot)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$publish = Join-Path $root 'artifacts\publish'
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { $env:Path = "C:\Program Files\dotnet;" + $env:Path }

if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }
$aot = if ($NativeAot) { 'true' } else { 'false' }
dotnet publish (Join-Path $root 'src\PCOptimizer.App\PCOptimizer.App.csproj') -c Release -o $publish -p:NativeAot=$aot
if ($LASTEXITCODE -ne 0) { throw 'Publish failed.' }

dotnet build (Join-Path $root 'installer\PCOptimizer.Installer.wixproj') -c Release -p:PublishDir="$publish\"
if ($LASTEXITCODE -ne 0) { throw 'Installer build failed.' }

Get-ChildItem (Join-Path $root 'artifacts\installer') -Filter *.msi | Select-Object FullName, @{n='MB';e={[math]::Round($_.Length / 1MB, 1)}}
