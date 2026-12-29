# 번역 파일 검사: 소스의 L.T("...")와 XAML의 {l:T '...'}에서 한국어 키를 모아
# src\WinZstdFirst.App\Lang\*.json과 비교한다. 빠진 키와 더는 쓰지 않는 키를 알려준다.
# 실행: pwsh tools\check-lang.ps1          (키 목록만 보려면 -ListKeys)
param([switch]$ListKeys)

$root = Join-Path $PSScriptRoot '..\src'
$keys = [System.Collections.Generic.SortedSet[string]]::new([StringComparer]::Ordinal)

foreach ($file in Get-ChildItem $root -Recurse -Include *.cs -File | Where-Object FullName -NotMatch '\\(bin|obj)\\') {
    $text = [IO.File]::ReadAllText($file.FullName)
    foreach ($m in [regex]::Matches($text, 'L\.T\(\s*"((?:[^"\\]|\\.)*)"')) {
        # C# 문자열의 \" 와 \n 을 실제 문자로 바꾼다.
        [void]$keys.Add(($m.Groups[1].Value -replace '\\"', '"' -replace '\\n', "`n"))
    }
}
foreach ($file in Get-ChildItem $root -Recurse -Include *.axaml -File | Where-Object FullName -NotMatch '\\(bin|obj)\\') {
    $text = [IO.File]::ReadAllText($file.FullName)
    foreach ($m in [regex]::Matches($text, "\{l:T '([^']*)'\}")) { [void]$keys.Add($m.Groups[1].Value) }
}

if ($ListKeys) { $keys; return }

$failed = $false
foreach ($lang in Get-ChildItem (Join-Path $root 'WinZstdFirst.App\Lang') -Filter *.json) {
    $map = Get-Content $lang.FullName -Raw -Encoding UTF8 | ConvertFrom-Json -AsHashtable
    $missing = @($keys | Where-Object { -not $map.ContainsKey($_) })
    $unused = @($map.Keys | Where-Object { -not $keys.Contains($_) })
    # {0}, {1:N0} 같은 자리 표시가 원문과 번역문에서 같은 번호로 쓰였는지도 본다.
    $badArgs = @($keys | Where-Object { $map.ContainsKey($_) } | Where-Object {
        $a = [regex]::Matches($_, '\{(\d+)') | ForEach-Object { $_.Groups[1].Value } | Sort-Object -Unique
        $b = [regex]::Matches($map[$_], '\{(\d+)') | ForEach-Object { $_.Groups[1].Value } | Sort-Object -Unique
        ($a -join ',') -ne ($b -join ',')
    })
    "{0}: 키 {1}개 중 번역 {2}개, 빠짐 {3}개, 안 쓰는 키 {4}개, 자리 표시 불일치 {5}개" -f $lang.Name, $keys.Count, ($keys.Count - $missing.Count), $missing.Count, $unused.Count, $badArgs.Count
    $missing | ForEach-Object { "  [빠짐] $_" }
    $unused | ForEach-Object { "  [안 씀] $_" }
    $badArgs | ForEach-Object { "  [자리 표시] $_" }
    if ($missing.Count + $unused.Count + $badArgs.Count -gt 0) { $failed = $true }
}
if ($failed) { exit 1 }
