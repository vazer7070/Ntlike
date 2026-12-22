# Essai complet sur une image Windows réelle

Les tests unitaires n'exigent ni Windows, ni DISM. Cet essai fait l'inverse : il utilise `ntlike.exe` sur une vraie image,
puis contrôle le résultat **sans NTLike**, avec DISM, le registre et une installation réelle.

| Script | Rôle |
|---|---|
| `Invoke-FullTest.ps1` | Enchaîne toutes les étapes et affiche le bilan. |
| `New-TestInputs.ps1` | Prépare le dossier du preset : pilotes, installateurs, logo, associations, dossier `$OEM$`, tous les réglages sans risque du catalogue. |
| `Test-Image.ps1` | Monte l'ISO produite en lecture seule et vérifie applications, capacités, fonctionnalités, pilotes, fichiers, chaque valeur de registre, services, WinRE et boot.wim. |
| `Test-Wds.ps1` | Installe un serveur WDS autonome, puis vérifie les images importées par NTLike. |
| `Test-Installation.ps1` | Installe l'ISO dans une machine virtuelle Hyper-V sans TPM, sans aucune intervention, puis interroge le poste par PowerShell Direct. |
| `Get-VmScreen.ps1` | Photographie l'écran de la machine virtuelle. |
| `Show-Machine.ps1` | Décrit la machine d'essai (place, virtualisation, pilotes). |

## Dans GitHub Actions

Onglet **Actions** > **Essai complet** > **Run workflow**. L'essai n'est jamais lancé automatiquement : il dure une à deux
heures, et les minutes Windows comptent double dans le quota d'un dépôt privé. L'image est la version d'évaluation de
Windows 11 Entreprise publiée par Microsoft ; le champ « Autre image » accepte l'adresse https d'une autre ISO.

## Sur une machine de test

Dans une console PowerShell ouverte en administrateur :

```powershell
.\tests\EndToEnd\Invoke-FullTest.ps1 -Program D:\NTLike\ntlike.exe -Image D:\ISO\Win11_French_x64.iso -WorkDirectory D:\essai -Install
```

`-Install` et `-Wds` configurent la machine (Hyper-V, DHCP, NAT, rôle WDS) : utilisez une machine jetable. Sans ces options,
seul le dossier de travail est modifié.
