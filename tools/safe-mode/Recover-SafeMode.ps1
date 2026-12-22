# ゲームが起動できなくなった場合の復旧用。MOD の読み込み全体を停止する(MOD・設定・購読は削除しない)。
# -Restore を付けると MOD の読み込みを再び許可する。
param([switch]$Restore)
$ErrorActionPreference = 'Stop'

if (Get-Process SlayTheSpire2 -ErrorAction SilentlyContinue) { throw 'Slay the Spire 2 を終了してから実行してください。' }

$root = Join-Path $env:APPDATA 'SlayTheSpire2'
$files = @(foreach ($kind in 'steam', 'default') {
    $parent = Join-Path $root $kind
    if (Test-Path -LiteralPath $parent) {
        Get-ChildItem -LiteralPath $parent -Directory | ForEach-Object { Join-Path $_.FullName 'settings.save' } |
            Where-Object { Test-Path -LiteralPath $_ }
    }
})
if (!$files.Count) { throw "設定ファイルが見つかりません: $root" }

$from = if ($Restore) { 'false' } else { 'true' }
$to = if ($Restore) { 'true' } else { 'false' }
$pattern = '("mods_enabled"\s*:\s*)' + $from + '\b'
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$changed = 0
foreach ($file in $files) {
    $text = [IO.File]::ReadAllText($file)
    if ($text -notmatch $pattern) { continue }
    Copy-Item -LiteralPath $file -Destination "$file.dps-recovery-$stamp"
    [IO.File]::WriteAllText($file, ($text -replace $pattern, ('${1}' + $to)))
    Write-Host "変更しました: $file"
    Write-Host "バックアップ: $file.dps-recovery-$stamp"
    $changed++
}
if (!$changed) { Write-Host '変更対象はありませんでした。' }
elseif ($Restore) { Write-Host 'MOD の読み込みを許可しました。' }
else { Write-Host 'MOD の読み込みを停止しました。戻すには -Restore を付けて実行するか、ゲーム内で MOD を有効にしてください。' }
