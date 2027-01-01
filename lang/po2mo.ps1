# po2mo.ps1 - 将 .po 翻译文件编译为 GNU .mo（无需 msgfmt，PowerShell 5.1+）
#
# 用法：
#   powershell -ExecutionPolicy Bypass -File lang\po2mo.ps1            # 批量编译 lang\po\*.po
#   powershell -ExecutionPolicy Bypass -File lang\po2mo.ps1 -PoFile x.po -MoFile y.mo
#
# 输出为 GNU gettext .mo（little-endian）：magic/revision/计数/表偏移
# + 原文表 + 译文表 + GNU 哈希表 + 字符串数据。
# 带 msgctxt 的条目键名编码为 ctx\x04msgid（与 msgfmt 一致）。
# 空译文条目跳过（运行时回退原文）；头条目保留。

param([string]$PoFile = "", [string]$MoFile = "")

$ErrorActionPreference = "Stop"

function Unescape-PoString([string]$s) {
    $sb = New-Object System.Text.StringBuilder
    [int]$i = 0
    while ($i -lt $s.Length) {
        $c = $s[$i]
        if ($c -eq '\' -and $i + 1 -lt $s.Length) {
            $n = $s[$i + 1]
            switch ($n) {
                'n' { [void]$sb.Append("`n"); $i += 2 }
                't' { [void]$sb.Append("`t"); $i += 2 }
                'r' { [void]$sb.Append("`r"); $i += 2 }
                '"' { [void]$sb.Append('"'); $i += 2 }
                '\' { [void]$sb.Append('\'); $i += 2 }
                'u' {
                    if ($i + 5 -lt $s.Length) {
                        [void]$sb.Append([char][Convert]::ToInt32($s.Substring($i + 2, 4), 16))
                        $i += 6
                    } else { $i += 2 }
                }
                default { [void]$sb.Append($n); $i += 2 }
            }
        } else {
            [void]$sb.Append($c)
            $i++
        }
    }
    return $sb.ToString()
}

# 提取一行（或续行拼接结果）中所有引号段并反转义
function Parse-Quoted([string]$text) {
    $result = ""
    $rx = [regex]'"((?:[^"\\]|\\.)*)"'
    foreach ($m in $rx.Matches($text)) {
        $result += Unescape-PoString $m.Groups[1].Value
    }
    return $result
}

function Convert-PoToMo([string]$poPath, [string]$moPath) {
    $lines = [System.IO.File]::ReadAllLines($poPath, [System.Text.Encoding]::UTF8)

    $entries = New-Object System.Collections.ArrayList

    # 当前条目状态
    [string]$ctx = $null
    [string]$msgId = $null
    [System.Collections.ArrayList]$msgStrs = $null
    [bool]$hasId = $false

    # 待结算字段：null / "msgctxt" / "msgid" / "msgstr"
    [string]$field = $null
    [string]$buf = ""

    function Commit-Field {
        param($f, $b, [ref]$c, [ref]$i, [ref]$s)
        if ($f -eq "msgctxt") { $c.Value = Parse-Quoted $b }
        elseif ($f -eq "msgid") { $i.Value = Parse-Quoted $b }
        elseif ($f -eq "msgstr") {
            if ($null -eq $s.Value) { $s.Value = New-Object System.Collections.ArrayList }
            [void]$s.Value.Add((Parse-Quoted $b))
        }
    }

    function Flush-Entry {
        param($c, $i, $s, $hasId, $entries)
        if ($hasId -and $null -ne $s -and $s.Count -gt 0) {
            $translation = $s -join "`0"
            if ($translation -ne "" -or $i -eq "") {
                # 注意：[string]$ctx 的 $null 赋值会变成 ""，空上下文不加 \x04 前缀
                $key = if ($c -and $c.Length -gt 0) { $c + [char]4 + $i } else { $i }
                [void]$entries.Add(@($key, $translation))
            }
        }
    }

    foreach ($raw in $lines) {
        $t = $raw.Trim()

        if ($t -eq "") {
            if ($field) { Commit-Field $field $buf ([ref]$ctx) ([ref]$msgId) ([ref]$msgStrs); $field = $null; $buf = "" }
            Flush-Entry $ctx $msgId $msgStrs $hasId $entries
            $ctx = $null; $msgId = $null; $msgStrs = $null; $hasId = $false
            continue
        }

        if ($t.StartsWith("#")) { continue }

        if ($t -match '^(msgctxt|msgid_plural|msgid|msgstr)(\s*\[\d+\])?\s*(.*)$') {
            $kind = $Matches[1]
            $rest = $Matches[3]

            if ($kind -eq "msgctxt" -or $kind -eq "msgid") {
                # msgctxt / msgid 标志潜在的新条目开始：
                # 1) 结算挂起字段（若为 msgctxt 则写入 $ctx，归属新条目）
                # 2) flush 前一ede条目（此时 $ctx 仍属前一条目）
                $pendingWasCtx = ($field -eq "msgctxt")
                if ($field) { Commit-Field $field $buf ([ref]$ctx) ([ref]$msgId) ([ref]$msgStrs) }
                if ($hasId) {
                    Flush-Entry $ctx $msgId $msgStrs $hasId $entries
                }

                if ($kind -eq "msgctxt") {
                    $field = "msgctxt"; $buf = $rest
                }
                else {
                    $field = "msgid"; $buf = $rest
                    $msgId = $null; $msgStrs = $null; $hasId = $true
                    # 挂起字段不是 msgctxt 时，$ctx 属刚 flush 的旧条目，须清空
                    if (-not $pendingWasCtx) { $ctx = $null }
                }
            }
            elseif ($kind -eq "msgid_plural") {
                if ($field) { Commit-Field $field $buf ([ref]$ctx) ([ref]$msgId) ([ref]$msgStrs) }
                $field = $null
            }
            elseif ($kind -eq "msgstr") {
                if ($field) { Commit-Field $field $buf ([ref]$ctx) ([ref]$msgId) ([ref]$msgStrs) }
                $field = "msgstr"; $buf = $rest
            }

            continue
        }

        # 续行（以引号开头的字符串延续）
        if ($field -and $t.StartsWith('"')) {
            $buf += " " + $t
            continue
        }
    }

    if ($field) { Commit-Field $field $buf ([ref]$ctx) ([ref]$msgId) ([ref]$msgStrs); $field = $null }
    Flush-Entry $ctx $msgId $msgStrs $hasId $entries

    # 重复键检测：NGettext 用 Dictionary.Add 装载译文，重复键会直接抛异常。
    # 保留最后一次出现（与 gettext 后定义覆盖行为一致），并打印警告。
    $seen = @{}
    $deduped = New-Object System.Collections.ArrayList
    for ($ei = $entries.Count - 1; $ei -ge 0; $ei--) {
        $k = $entries[$ei][0]
        if (-not $seen.ContainsKey($k)) {
            $seen[$k] = $ei
            [void]$deduped.Add($entries[$ei])
        }
        else {
            $disp = $k.Replace([string][char]4, '<EOT>').Replace([string][char]0, '<NUL>')
            Write-Host ("po2mo: duplicate msgid key removed: {0}" -f $disp)
        }
    }
    # 恢复原始出现顺序（上面逆序遍历，现在反转回正序）
    $deduped.Reverse()
    $entries = $deduped

    # 按原文序排序（GNU 约定；BMP 字符串序与 UTF-8 字节序一致）
    $sorted = @($entries | Sort-Object { $_[0] })

    $count = $sorted.Count
    $origTableOffset = 28
    $transTableOffset = $origTableOffset + $count * 8
    $hashTableOffset = $transTableOffset + $count * 8

    # GNU 哈希表：大小 = ≥ 4/3 * n 的最小素数；存 index+1（0 = 空）；
    # 初始索引 h % size，线性探测步长 (h >> 5) | 1（与 msgfmt 的 .mo 约定一致，
    # 经 V0.4.1 msgfmt 产物反推验证：band 约定 22/182 命中，mod 约定 181/182）。
    # 注意：NGettext 按字典装载译文、不查哈希表，此表仅为格式兼容性。
    function Next-Prime([int]$n) {
        while ($true) {
            $isPrime = $n -gt 1 -and ($n % 2 -ne 0)
            if ($isPrime) {
                $d = 3
                while ($d * $d -le $n) {
                    if ($n % $d -eq 0) { $isPrime = $false; break }
                    $d += 2
                }
            }
            if ($isPrime) { return $n }
            $n++
        }
    }

    [int]$hashSize = Next-Prime ([int]($count * 4 / 3) + 1)
    $hashTable = New-Object int[] $hashSize

    for ($i = 0; $i -lt $count; $i++) {
        $keyBytes = [System.Text.Encoding]::UTF8.GetBytes($sorted[$i][0])

        [uint64]$h = 0

        foreach ($byte in $keyBytes) {
            # GNU hash：h = c + (h<<6) + (h<<16) - h，按 2^32 回绕
            $h = ([uint64]$byte + ([uint64]$h -shl 6) + ([uint64]$h -shl 16) - [uint64]$h) % 4294967296
        }

        [uint32]$h32 = [uint32]$h
        $idx = [int]($h32 % $hashSize)
        $step = [int](($h32 -shr 5) -bor 1)

        # 步长必须与表大小（素数）互素，否则探测绕回原点死循环：
        # step % hashSize == 0 时加 2（hashSize 为奇素数，step+2 仍为奇数且互素）
        if ($step % $hashSize -eq 0) { $step += 2 }

        $guard = 0
        while ($hashTable[$idx] -ne 0) {
            $idx = ($idx + $step) % $hashSize
            if (++$guard -gt $hashSize) { throw "hash insert overflow for key: $($sorted[$i][0])" }
        }

        $hashTable[$idx] = $i + 1
    }

    $data = New-Object System.Collections.Generic.List[byte]
    $origOffsets = New-Object int[] $count
    $transOffsets = New-Object int[] $count
    $origLengths = New-Object int[] $count
    $transLengths = New-Object int[] $count

    [int]$pos = $hashTableOffset + $hashSize * 4

    for ($i = 0; $i -lt $count; $i++) {
        $keyBytes = [System.Text.Encoding]::UTF8.GetBytes($sorted[$i][0])
        $valBytes = [System.Text.Encoding]::UTF8.GetBytes($sorted[$i][1] + "`0")

        $origOffsets[$i] = $pos
        $origLengths[$i] = $keyBytes.Length
        $data.AddRange($keyBytes)
        $pos += $keyBytes.Length

        $transOffsets[$i] = $pos
        $transLengths[$i] = $valBytes.Length
        $data.AddRange($valBytes)
        $pos += $valBytes.Length
    }

    $writer = New-Object System.IO.BinaryWriter([System.IO.File]::Create($moPath))

    try {
        $writer.Write([uint32]2500072158)  # 0x950412DE（GNU gettext 魔数）
        $writer.Write([uint32]0)
        $writer.Write([uint32]$count)
        $writer.Write([uint32]$origTableOffset)
        $writer.Write([uint32]$transTableOffset)
        $writer.Write([uint32]$hashSize)
        $writer.Write([uint32]$hashTableOffset)

        for ($i = 0; $i -lt $count; $i++) {
            $writer.Write([uint32]$origLengths[$i])
            $writer.Write([uint32]$origOffsets[$i])
        }

        for ($i = 0; $i -lt $count; $i++) {
            $writer.Write([uint32]$transLengths[$i])
            $writer.Write([uint32]$transOffsets[$i])
        }

        foreach ($v in $hashTable) {
            $writer.Write([uint32]$v)
        }

        $writer.Write($data.ToArray())
    }
    finally {
        $writer.Dispose()
    }

    return $count
}

if ($PoFile -and $MoFile) {
    $n = Convert-PoToMo $PoFile $MoFile
    Write-Host "po2mo: $PoFile -> $MoFile ($n entries)"
    exit 0
}

$scriptRoot = $PSScriptRoot
$poDir = Join-Path $scriptRoot "po"
$outDir = Join-Path $scriptRoot "../packaging/config/Locale"

foreach ($po in Get-ChildItem $poDir -Filter *.po) {
    $moPath = Join-Path $outDir "$($po.BaseName)/LC_MESSAGES/mpvnet.mo"
    $dir = Split-Path $moPath -Parent
    if (-not (Test-Path $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }

    $n = Convert-PoToMo $po.FullName $moPath
    Write-Host "po2mo: $($po.Name) -> $moPath ($n entries)"
}