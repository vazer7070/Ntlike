# Langue d'un compte Windows : interface, formats et clavier (Windows PowerShell 5.1). Le compte qui lance ce script est celui qui change.
$ntlInterface = '@INTERFACE@'
$ntlLocale = '@LOCALE@'
$ntlLanguages = New-WinUserLanguageList -Language $ntlLocale
foreach ($ntlKnown in @(Get-WinUserLanguageList)) {
    if ($ntlKnown.LanguageTag -ne $ntlLanguages[0].LanguageTag) { $ntlLanguages.Add($ntlKnown) }
}
Set-WinUserLanguageList -LanguageList $ntlLanguages -Force
Set-WinUILanguageOverride -Language $ntlInterface
Set-Culture -CultureInfo $ntlLocale
