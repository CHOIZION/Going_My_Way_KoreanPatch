param(
    [Parameter(Mandatory = $true)]
    [string]$OrigKoLocRes,
    [string]$TsvPath = (Join-Path (Split-Path -Parent $PSScriptRoot) "data\translations_ko.tsv"),
    [string]$OutLocRes = (Join-Path (Split-Path -Parent $PSScriptRoot) "patch\Game.locres")
)

$ErrorActionPreference = "Stop"
$RepoRoot = Split-Path -Parent $PSScriptRoot
Add-Type -Path (Join-Path $RepoRoot "src\LocResTool.cs")

New-Item -ItemType Directory -Force -Path (Split-Path -Parent $OutLocRes) | Out-Null
[LocResFile]::ApplyTsv($OrigKoLocRes, $TsvPath, $OutLocRes)
Write-Host "빌드 완료: $OutLocRes" -ForegroundColor Green
