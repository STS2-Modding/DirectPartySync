# Builds every layer on its own, then the MOD, packs the distribution and checks its structure.
#   powershell -File tools\package.ps1 [-Sts2Path <game folder>]
# Output: dist\DirectPartySync-<version>.zip, dist\dps-restore\ and dist\SHA256SUMS. Nothing is installed.
param([string]$Sts2Path)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$game = @(); if ($Sts2Path) { $game = @("-p:Sts2Path=$Sts2Path") }

function Invoke-Dotnet {
    & dotnet @args
    if ($LASTEXITCODE -ne 0) { throw "dotnet $args failed ($LASTEXITCODE)" }
}

foreach ($layer in 'Contracts', 'Domain', 'Application', 'Infrastructure', 'Presentation') {
    Invoke-Dotnet build "$root\src\DirectPartySync.$layer" -c Release -v q -nologo @game
}
Invoke-Dotnet build "$root\src\DirectPartySync.Mod" -c Release -v q -nologo @game

$dist = Join-Path $root 'dist'
if (Test-Path $dist) { Remove-Item -Recurse -Force $dist }
$stage = Join-Path $dist 'stage'
$folder = Join-Path $stage 'DirectPartySync'
New-Item -ItemType Directory -Force $folder | Out-Null
Copy-Item "$root\src\DirectPartySync.Mod\bin\Release\net9.0\DirectPartySync.dll", "$root\src\DirectPartySync.Mod\DirectPartySync.json",
    "$root\ThirdParty\Sts2SkinManager-LICENSE.txt", "$root\LICENSE" $folder
$version = (Get-Content "$folder\DirectPartySync.json" -Raw -Encoding UTF8 | ConvertFrom-Json).version
$zip = Join-Path $dist "DirectPartySync-$version.zip"
Invoke-Dotnet publish "$root\tools\dps-restore" -c Release -v q -nologo -o (Join-Path $dist 'dps-restore')
$tools = Join-Path $stage 'tools\dps-restore'
New-Item -ItemType Directory -Force $tools | Out-Null
Get-ChildItem (Join-Path $dist 'dps-restore') -File | Where-Object Extension -ne '.pdb' | Copy-Item -Destination $tools
Copy-Item "$root\tools\safe-mode" (Join-Path $stage 'tools\safe-mode') -Recurse
Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $zip
Remove-Item -Recurse -Force $stage

Get-ChildItem $dist -Recurse -File | ForEach-Object {
    "$((Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant())  $($_.FullName.Substring($dist.Length + 1).Replace('\', '/'))"
} | Set-Content (Join-Path $dist 'SHA256SUMS') -Encoding ascii

Invoke-Dotnet run -c Release --project "$root\tests\ArchitectureTests" -- $root "$root\src\DirectPartySync.Mod\bin\Release\net9.0\DirectPartySync.dll" $zip
Write-Output $zip
