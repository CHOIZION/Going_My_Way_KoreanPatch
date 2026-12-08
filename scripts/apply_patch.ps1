param(
    [string]$GameDir = "C:\Program Files (x86)\Steam\steamapps\common\Going my way"
)

$ErrorActionPreference = "Stop"
$RepoRoot = Split-Path -Parent $PSScriptRoot
$LocResPath = Join-Path $RepoRoot "patch\Game.locres"
$PatcherCs  = Join-Path $RepoRoot "src\PakInPlacePatcher.cs"

if (-not (Test-Path -LiteralPath $LocResPath)) {
    Write-Error "패치 파일(patch\Game.locres)을 찾을 수 없습니다: $LocResPath"
}

$PakPath = Join-Path $GameDir "Train\Content\Paks\Train-Windows.pak"
if (-not (Test-Path -LiteralPath $PakPath)) {
    Write-Host "기본 경로에서 게임을 찾지 못했습니다: $PakPath" -ForegroundColor Yellow
    $GameDir = Read-Host "Going my way 설치 폴더 경로를 입력하세요 (예: D:\SteamLibrary\steamapps\common\Going my way)"
    $PakPath = Join-Path $GameDir "Train\Content\Paks\Train-Windows.pak"
    if (-not (Test-Path -LiteralPath $PakPath)) {
        Write-Error "Train-Windows.pak을 찾을 수 없습니다: $PakPath"
    }
}

$BackupPath = "$PakPath.bak"
if (-not (Test-Path -LiteralPath $BackupPath)) {
    Write-Host "[1/3] 원본 Train-Windows.pak 백업 생성 중..."
    Copy-Item -LiteralPath $PakPath -Destination $BackupPath
} else {
    Write-Host "[1/3] 기존 원본 백업(Train-Windows.pak.bak)을 기준으로 패치합니다."
}

Write-Host "[2/3] Train-Windows.pak 내부 ko-KR/Game.locres 교체 중..."
Add-Type -Path $PatcherCs
$TempPak = "$PakPath.tmp"
[PakInPlacePatcher]::PatchSingleFile($BackupPath, $LocResPath, $TempPak, "Train/Content/Localization/Game/ko-KR/Game.locres")

Write-Host "[3/3] 패치 파일 적용 중..."
Move-Item -Force -LiteralPath $TempPak -Destination $PakPath

Write-Host ""
Write-Host "패치 적용 완료! 게임을 실행해 메인 메뉴가 '이어하기 / 종료'로 바뀌었는지 확인하세요." -ForegroundColor Green
Write-Host "원본으로 복구하려면 Train-Windows.pak.bak 파일의 확장자(.bak)를 제거해 덮어쓰거나 Steam 무결성 검사를 실행하세요."
