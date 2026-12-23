# Stratégie locale de l'image : Registry.pol et listes de scripts complétés, gpt.ini à jour, pour que gpedit.msc et Windows la lisent.
$root = [System.IO.Path]::Combine($NtlMount, 'Windows', 'System32', 'GroupPolicy')
$header = [byte[]](0x50, 0x52, 0x65, 0x67, 1, 0, 0, 0)
$ini = [System.IO.Path]::Combine($root, 'gpt.ini')
$version = 0
$extensions = @{ Machine = ''; User = '' }
if ([System.IO.File]::Exists($ini)) {
    foreach ($line in [System.IO.File]::ReadAllLines($ini)) {
        if ($line -match '^\s*Version\s*=\s*(\d+)') { $version = [long]$Matches[1] }
        if ($line -match '^\s*gPC(Machine|User)ExtensionNames\s*=\s*(.*?)\s*$') { $extensions[$Matches[1]] = $Matches[2] }
    }
}
$changed = $false

function Register-NtlikeExtension {
    # Windows attend les extensions dans l'ordre de leurs identifiants.
    param($Policy)
    $known = @([regex]::Matches($extensions[$Policy.Scope], '\[[^\]]*\]') | ForEach-Object { $_.Value.ToUpperInvariant() })
    $extensions[$Policy.Scope] = -join ($known + $Policy.Extension | Sort-Object -Unique)
    if ($Policy.Scope -eq 'User') { $script:version += 65536 } else { $script:version += 1 }
    $script:changed = $true
}

function Read-NtlikeScriptList {
    # Section -> lignes ; les commandes numérotées (0CmdLine, 0Parameters) deviennent des paires.
    param([string]$Path)
    $sections = [ordered]@{}
    if (-not [System.IO.File]::Exists($Path)) { return $sections }
    $section = $null
    foreach ($line in ([System.IO.File]::ReadAllText($Path, [System.Text.Encoding]::Default) -split '\r?\n')) {
        if ($line -match '^\s*\[(.+?)\]\s*$') {
            $name = $Matches[1]
            if (-not $sections.Contains($name)) { $sections[$name] = @{ Commands = [ordered]@{}; Options = [ordered]@{} } }
            $section = $sections[$name]
        }
        elseif ($section -and ($line -match '^\s*(\d+)(CmdLine|Parameters)\s*=(.*)$')) {
            $number = [int]$Matches[1]
            $key = $number.ToString('D6')
            if (-not $section.Commands.Contains($key)) { $section.Commands[$key] = @{ CmdLine = ''; Parameters = '' } }
            $section.Commands[$key][$Matches[2]] = $Matches[3].Trim()
        }
        elseif ($section -and ($line -match '^\s*([^=;]+?)\s*=(.*)$')) { $section.Options[$Matches[1]] = $Matches[2].Trim() }
    }
    return $sections
}

foreach ($policy in $NtlPolicies) {
    $path = [System.IO.Path]::Combine($root, $policy.Scope, 'Registry.pol')
    $records = [System.Convert]::FromBase64String($policy.Records)
    $existing = New-Object byte[] 0
    if ([System.IO.File]::Exists($path)) {
        $bytes = [System.IO.File]::ReadAllBytes($path)
        if ($bytes.Length -gt $header.Length) { $existing = [byte[]]($bytes[$header.Length..($bytes.Length - 1)]) }
    }
    $oldText = [System.BitConverter]::ToString($existing)
    $newText = [System.BitConverter]::ToString($records)
    if ($oldText.EndsWith($newText)) {
        Write-Host ('Stratégie ' + $policy.Scope + ' déjà présente.')
        continue
    }
    Write-NtlikeBytes -Path $path -Bytes ([byte[]]($header + $existing + $records))
    Register-NtlikeExtension -Policy $policy
    Write-Host ('Stratégie ' + $policy.Scope + ' écrite : ' + $path)
}
foreach ($list in $NtlScripts) {
    $path = [System.IO.Path]::Combine($root, $list.Scope, 'Scripts', $list.Name)
    $sections = Read-NtlikeScriptList -Path $path
    $added = Read-NtlikeScriptList -Path $list.Source
    $new = $false
    foreach ($name in $added.Keys) {
        if (-not $sections.Contains($name)) { $sections[$name] = @{ Commands = [ordered]@{}; Options = [ordered]@{} } }
        $section = $sections[$name]
        foreach ($option in $added[$name].Options.Keys) {
            if ($section.Options[$option] -ne $added[$name].Options[$option]) { $section.Options[$option] = $added[$name].Options[$option]; $new = $true }
        }
        foreach ($key in @($added[$name].Commands.Keys | Sort-Object)) {
            $command = $added[$name].Commands[$key]
            if (-not $command.CmdLine) { continue }
            if (@($section.Commands.Values | Where-Object { ($_.CmdLine -eq $command.CmdLine) -and ($_.Parameters -ceq $command.Parameters) }).Count -gt 0) { continue }
            $section.Commands['999999' + $section.Commands.Count.ToString('D6')] = $command
            $new = $true
        }
    }
    if (-not $new) {
        Write-Host ('Scripts ' + $list.Scope + ' déjà présents : ' + $list.Name)
        continue
    }
    $lines = @()
    foreach ($name in $sections.Keys) {
        $lines += '[' + $name + ']'
        foreach ($option in $sections[$name].Options.Keys) { $lines += $option + '=' + $sections[$name].Options[$option] }
        $number = 0
        foreach ($key in @($sections[$name].Commands.Keys | Sort-Object)) {
            $lines += ('' + $number + 'CmdLine=' + $sections[$name].Commands[$key].CmdLine)
            $lines += ('' + $number + 'Parameters=' + $sections[$name].Commands[$key].Parameters)
            $number++
        }
    }
    $encoding = [System.Text.Encoding]::Unicode
    Write-NtlikeBytes -Path $path -Bytes ([byte[]]($encoding.GetPreamble() + $encoding.GetBytes(($lines -join "`r`n") + "`r`n")))
    Register-NtlikeExtension -Policy $list
    Write-Host ('Scripts ' + $list.Scope + ' ajoutés : ' + $path)
}
if ($changed) {
    $lines = @('[General]')
    foreach ($scope in 'Machine', 'User') {
        if ($extensions[$scope]) { $lines += 'gPC' + $scope + 'ExtensionNames=' + $extensions[$scope] }
    }
    $lines += 'Version=' + $version
    Write-NtlikeBytes -Path $ini -Bytes ([System.Text.Encoding]::ASCII.GetBytes(($lines -join "`r`n") + "`r`n"))
}
