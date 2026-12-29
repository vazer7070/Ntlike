# Windows ignore SetupComplete.cmd avec une clé OEM : la phase système installe aussi les pilotes déposés par FOG. install.cmd attend
# le déclencheur qui le ferait déjà.
$folder = Join-Path $env:SystemRoot 'Setup\NTLikeDrivers'
$script = Join-Path $folder 'install.cmd'
if (Test-Path -LiteralPath $script) {
    $null = Invoke-NtlikeProcess -FilePath (Join-Path $env:SystemRoot 'System32\cmd.exe') -ArgumentList ('/d /c call "' + $script + '"') -TimeoutMinutes 90
    if (Test-Path -LiteralPath $folder) { Remove-Item -LiteralPath $folder -Recurse -Force -ErrorAction SilentlyContinue }
    # 259 : aucun périphérique n'attendait ces pilotes, ou il en a déjà un meilleur.
    $code = @(Get-Content -LiteralPath (Join-Path $env:SystemRoot 'Logs\NTLike\Drivers.log') -ErrorAction SilentlyContinue | Where-Object { $_ -match '^Code (-?\d+)$' } | ForEach-Object { $Matches[1] }) | Select-Object -Last 1
    if (@('0', '259', '3010') -contains $code) { Write-NtlikeLog -Message 'Pilotes du modèle installés.' }
    else { Write-NtlikeLog -Message ('Pilotes du modèle : code ' + $code + ' de pnputil, voir Drivers.log.') -Level Warning }
}
$restart = $folder + '.restart'
if (Test-Path -LiteralPath $restart) {
    Remove-Item -LiteralPath $restart -Force
    Request-NtlikeReboot
}
