# Langue d'un compte Windows : interface, formats et clavier (Windows PowerShell 4.0 et suivants). Le compte qui lance ce script est celui qui change.
$ntlInterface = '@INTERFACE@'
$ntlLocale = '@LOCALE@'
$ntlLanguages = New-WinUserLanguageList -Language $ntlLocale
# Windows rend sa liste d'un bloc : « @( ) » en ferait un seul élément.
foreach ($ntlKnown in (Get-WinUserLanguageList)) {
    if ($ntlKnown.LanguageTag -ne $ntlLanguages[0].LanguageTag) { $ntlLanguages.Add($ntlKnown) }
}
Set-WinUserLanguageList -LanguageList $ntlLanguages -Force
# Une région (fr-BE) n'a pas d'interface : l'affichage reste celui du compte.
if ($ntlInterface) { Set-WinUILanguageOverride -Language $ntlInterface }
Set-Culture -CultureInfo $ntlLocale
