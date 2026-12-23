# Commande libre de l'essai complet : laisse un témoin à chaque moment de la construction.
param([Parameter(Mandatory)] [string] $Etape)
$ErrorActionPreference = 'Stop'
$utf8 = New-Object System.Text.UTF8Encoding $false
New-Item -ItemType Directory -Force -Path $env:NTLIKE_OUTPUT | Out-Null
[IO.File]::AppendAllText((Join-Path $env:NTLIKE_OUTPUT 'etapes.txt'), "$Etape|$env:NTLIKE_BUILD|$env:NTLIKE_MOUNT|$env:NTLIKE_MEDIA`r`n", $utf8)
if ($env:NTLIKE_MOUNT) {
    New-Item -ItemType Directory -Force -Path (Join-Path $env:NTLIKE_MOUNT 'Essai') | Out-Null
    [IO.File]::WriteAllText((Join-Path $env:NTLIKE_MOUNT "Essai\commande-$Etape.txt"), "é $Etape", $utf8)
}
if ($Etape -eq 'registryLoaded') {
    & reg.exe add "$env:NTLIKE_HIVE_SOFTWARE\NTLike\Commande" /v Etape /t REG_SZ /d $Etape /f
    if ($LASTEXITCODE -ne 0) { throw "reg.exe : code $LASTEXITCODE" }
}
if ($Etape -eq 'mediaReady') { [IO.File]::WriteAllText((Join-Path $env:NTLIKE_MEDIA 'commande.txt'), $Etape, $utf8) }
