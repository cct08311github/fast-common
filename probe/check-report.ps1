#Requires -Version 7.0
# Stops when the results that the window has written are not what try-window.ps1 leads to.
param([Parameter(Mandatory)][string]$Report)
$ErrorActionPreference = 'Stop'
# Each question, and what it has to say after the above: nobody has pressed the second or typed in the fifth.
$expected = [ordered]@{
    '1 隔離執行' = '^✓ '
    '2 系統管理員同意' = '^… 尚未測試$'
    '3 剪貼簿與擷取螢幕' = '^✓ .*也讀得到文字$'
    '4 遠端桌面全螢幕時的快速鍵' = '^… 平常有效（1 次）'
    '5 注音與倉頡' = '^… 尚未測試$'
}
if (-not (Test-Path -LiteralPath $Report)) { throw 'The window has not written its results.' }
$lines = @(Get-Content -LiteralPath $Report -Encoding utf8)
$lines
$wrong = foreach ($row in $expected.Keys) {
    $said = @($lines | Where-Object { $_.StartsWith("${row}：") })
    if ($said.Count -ne 1 -or $said[0].Substring($row.Length + 1) -notmatch $expected[$row]) { $row }
}
if ($wrong) { throw "Not as expected: $($wrong -join ', ')" }
