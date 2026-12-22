# Complète des variables d'environnement de l'image (listes séparées par des points-virgules), ruche SYSTEM chargée.
$machine = [Microsoft.Win32.Registry]::LocalMachine
$select = $machine.OpenSubKey($NtlSystemHive + '\Select')
$set = 'ControlSet{0:D3}' -f [int]$select.GetValue('Current', 1)
$select.Close()
$key = $machine.CreateSubKey($NtlSystemHive + '\' + $set + '\Control\Session Manager\Environment')
try {
    foreach ($variable in $NtlVariables) {
        $current = $key.GetValue($variable.Name, $null, [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
        $kind = [Microsoft.Win32.RegistryValueKind]::ExpandString
        if ($null -ne $current -and -not $variable.Value.Contains('%')) { $kind = $key.GetValueKind($variable.Name) }
        $items = New-Object System.Collections.Generic.List[string]
        foreach ($item in (([string]$current + ';' + $variable.Value) -split ';')) {
            $item = $item.Trim()
            if ($item -and -not ($items | Where-Object { $_.TrimEnd('\') -eq $item.TrimEnd('\') })) { $items.Add($item) }
        }
        $key.SetValue($variable.Name, ($items -join ';'), $kind)
        Write-Host ('Variable ' + $variable.Name + ' complétée.')
    }
}
finally {
    $key.Close()
}
