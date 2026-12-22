# Stratégie locale de l'image : Registry.pol complété et gpt.ini à jour, pour que gpedit.msc et Windows la lisent.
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
    if (-not $extensions[$policy.Scope].ToUpperInvariant().Contains($policy.Extension)) { $extensions[$policy.Scope] += $policy.Extension }
    if ($policy.Scope -eq 'User') { $version += 65536 } else { $version += 1 }
    $changed = $true
    Write-Host ('Stratégie ' + $policy.Scope + ' écrite : ' + $path)
}
if ($changed) {
    $lines = @('[General]')
    foreach ($scope in 'Machine', 'User') {
        if ($extensions[$scope]) { $lines += 'gPC' + $scope + 'ExtensionNames=' + $extensions[$scope] }
    }
    $lines += 'Version=' + $version
    Write-NtlikeBytes -Path $ini -Bytes ([System.Text.Encoding]::ASCII.GetBytes(($lines -join "`r`n") + "`r`n"))
}
