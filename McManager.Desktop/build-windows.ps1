# Builds the McManager installer on Windows: service (win-x64) + UI + Tauri app.
# Run from this folder (win run does this). Output: src-tauri\target\release\bundle\nsis\McManager_*_x64-setup.exe
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
Write-Host '== service'
dotnet publish "$root\McManager.Host\McManager.Host.csproj" -c Release -r win-x64 -o "$PSScriptRoot\src-tauri\host-publish" | Out-Host
Copy-Item "$PSScriptRoot\src-tauri\host-publish\mcmanager-host.exe" "$PSScriptRoot\src-tauri\host\mcmanager-host.exe" -Force
Write-Host '== server manager (agent)'
dotnet publish "$root\McManager.Agent\McManager.Agent.csproj" -c Release -r win-x64 --self-contained -o "$PSScriptRoot\src-tauri\agent-publish" | Out-Host
Copy-Item "$PSScriptRoot\src-tauri\agent-publish\mcmanager-agent.exe" "$PSScriptRoot\src-tauri\host\mcmanager-agent.exe" -Force
Write-Host '== ui'
Push-Location "$root\McManager.UI"
# Reinstall when the package list changed since the last install (a new dependency would otherwise be missing).
$stale = -not (Test-Path node_modules\.package-lock.json) -or ((Get-Item package-lock.json).LastWriteTime -gt (Get-Item node_modules\.package-lock.json).LastWriteTime)
if ($stale) { npm ci --no-audit --no-fund | Out-Host }
npm run build | Out-Host
Pop-Location
Write-Host '== app'
if (-not (Test-Path node_modules)) { npm install --no-audit --no-fund | Out-Host }
if (-not (Test-Path src-tauri\icons\icon.ico)) { npx tauri icon src-tauri\icons\source.png -o src-tauri\icons | Out-Host }
npx tauri build --bundles nsis | Out-Host
Get-ChildItem src-tauri\target\release\bundle\nsis\*.exe | ForEach-Object { Write-Host "BUILT $($_.FullName) $($_.Length)" }
