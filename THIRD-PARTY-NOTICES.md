# Mentions des tiers

NTLike utilise ou reprend les éléments ci-dessous. Chacun reste soumis à sa propre licence ; le texte de la licence MIT,
commune à la plupart d'entre eux, figure à la fin de ce document, suivi de la licence BSD-2-Clause-Patent.

## 1. Bibliothèques distribuées avec NTLike

| Composant | Version | Licence | Droits |
|---|---|---|---|
| [.NET](https://github.com/dotnet/runtime) (environnement d'exécution, inclus dans les exécutables autonomes) | 10.0 | MIT | Copyright (c) .NET Foundation and Contributors |
| [Windows Presentation Foundation](https://github.com/dotnet/wpf) (interface graphique) | 10.0 | MIT | Copyright (c) .NET Foundation and Contributors |
| [Microsoft.Extensions.DependencyInjection](https://github.com/dotnet/dotnet) | 10.0.16 | MIT | © Microsoft Corporation |
| [System.Security.Cryptography.ProtectedData](https://github.com/dotnet/dotnet) | 10.0.16 | MIT | © Microsoft Corporation |
| [SSH.NET](https://github.com/sshnet/SSH.NET) (dépôt des pilotes sur le serveur FOG) | 2026.0.1 | MIT | Copyright © Renci 2010-2026 |
| [ZstdSharp.Port](https://github.com/oleg-st/ZstdSharp) (lecture des images Linux) | 0.9.1 | MIT | Copyright Oleg Stepanischev 2026 |
| [StbImageSharp](https://github.com/StbSharp/StbImageSharp) (conversion des images de démarrage) | 2.30.16 | Unlicense ou MIT | StbImageSharpTeam, d'après stb_image.h de Sean Barrett |
| [YamlDotNet](https://github.com/aaubry/YamlDotNet) (contrôle des réponses autoinstall) | 18.1.2 | MIT | Copyright (c) Antoine Aubry and contributors |
| [Bouncy Castle](https://github.com/bcgit/bc-csharp) (cryptographie de SSH.NET) | 2.7.0 | MIT | Copyright (c) 2000-2026 The Legion of the Bouncy Castle Inc. |
| [Microsoft.Extensions.Logging.Abstractions](https://github.com/dotnet/dotnet) (dépendance de SSH.NET) | 8.0.3 | MIT | © Microsoft Corporation |
| [CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet) | 8.4.2 | MIT | Copyright © .NET Foundation and Contributors |
| [Spectre.Console](https://github.com/spectreconsole/spectre.console) | 0.57.2 | MIT | Copyright (c) 2020 Patrik Svensson, Phil Scott, Nils Andresen |
| [Spectre.Console.Cli](https://github.com/spectreconsole/spectre.console.cli) | 0.57.2 | MIT | Copyright (c) 2020 Patrik Svensson, Phil Scott, Nils Andresen |

.NET contient lui-même des éléments de tiers, décrits dans
[son propre fichier de mentions](https://github.com/dotnet/runtime/blob/main/THIRD-PARTY-NOTICES.TXT)
et dans [celui de WPF](https://github.com/dotnet/wpf/blob/main/THIRD-PARTY-NOTICES.TXT).

## 2. Données reprises d'autres projets

| Projet | Éléments repris | Licence | Droits |
|---|---|---|---|
| [unattend-generator](https://github.com/cschneegans/unattend-generator) | Identifiants de langues, claviers et régions, langues d'affichage, fuseaux horaires et décalages (`locales.json`, `timezones.json`) | MIT | Copyright (c) 2024-2026 Christoph Schneegans |
| [Win11Debloat](https://github.com/Raphire/Win11Debloat) | Nom français de 44 applications (`appx.json`) | MIT | Copyright (c) 2020 Raphire |
| [Windows Desktop Optimization Tool](https://github.com/The-Virtual-Desktop-Team/Windows-Desktop-Optimization-Tool) | Un motif de nom de paquet (`packages.json`) | MIT | Copyright (c) 2025 The Virtual Desktop Team |
| [winutil](https://github.com/ChrisTitusTech/winutil) | Identifiants winget et Chocolatey (`software.json`), recoupement des listes d'applications | MIT | Copyright (c) 2022 CT Tech Group LLC |
| [winget-pkgs](https://github.com/microsoft/winget-pkgs) | Identifiants, paramètres silencieux et codes de retour d'installateurs (`software.json`) | MIT | Copyright (c) Microsoft Corporation |
| [dockur/windows](https://github.com/dockur/windows) | Adresses, tailles et empreintes d'ISO publiées par Microsoft (`downloads.json`) ; façon de lire les pages d'évaluation et l'index des anciens catalogues | MIT | Auteurs de dockur/windows |
| [secureboot_objects](https://github.com/microsoft/secureboot_objects) | Empreintes des fichiers révoqués par Secure Boot (`secureboot-revocations.json`) | BSD-2-Clause-Patent | Copyright (C) Microsoft Corporation |

## 3. Informations publiées par Microsoft

- Clés client KMS (GVLK, `product-keys.json`) : page « KMS client activation and product keys » de Microsoft Learn. Ce sont des
  clés publiques, sans valeur d'activation en dehors d'un serveur KMS ou d'Active Directory. NTLike ne contient aucune clé commerciale.
- Certificats de Secure Boot de 2011 et de 2023 (`secureboot-certificates.json`) : certificats publics que Microsoft diffuse dans le
  micrologiciel de chaque PC et décrit dans « Windows Secure Boot Key Creation and Management Guidance ». Ils ne contiennent aucune clé privée.
- Identifiants de langue de zh-CN et zh-TW : spécification [MS-LCID].
- Quelques extraits de sorties DISM, servant uniquement aux tests automatiques (`tests/Ntlike.Core.Tests/TestData/Dism`),
  proviennent de [SupportArticles-docs](https://github.com/MicrosoftDocs/SupportArticles-docs), © Microsoft, licence
  [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/). Ils ont été raccourcis et adaptés.
- Les noms de paquets, de capacités, de fonctionnalités, de services et de valeurs de registre sont des identifiants de Windows.

Windows, WDS, DISM, Active Directory et Microsoft sont des marques de Microsoft Corporation. NTLike n'est ni affilié à Microsoft,
ni à NTLite, ni au projet FOG, ni approuvé par eux.

## 4. Projets consultés sans reprise

Winhance (licence PolyForm Shield), tiny11builder et W10UI (sans licence) ont seulement servi à recouper des faits techniques.
Aucun code ni aucune donnée n'en est repris.

## 5. Outils externes

NTLike appelle, sans les distribuer, des outils installés sur le poste ou téléchargés par l'utilisateur : DISM, `reg.exe`,
`oscdimg.exe` et Windows PE (Windows ADK), winget, Chocolatey, les scripts FOG et les installateurs des logiciels ajoutés.
Leurs propres conditions d'utilisation s'appliquent, tout comme la licence de Windows pour les images modifiées.

## 6. Licence MIT

Les mentions de droits applicables sont celles des tableaux ci-dessus.

> Permission is hereby granted, free of charge, to any person obtaining a copy
> of this software and associated documentation files (the "Software"), to deal
> in the Software without restriction, including without limitation the rights
> to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
> copies of the Software, and to permit persons to whom the Software is
> furnished to do so, subject to the following conditions:
>
> The above copyright notice and this permission notice shall be included in all
> copies or substantial portions of the Software.
>
> THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
> IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
> FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
> AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
> LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
> OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
> SOFTWARE.

## 7. Licence BSD-2-Clause-Patent

> Copyright (C) Microsoft Corporation. All rights reserved.
>
> Redistribution and use in source and binary forms, with or without modification, are permitted provided that the
> following conditions are met:
>
> 1. Redistributions of source code must retain the above copyright notice, this list of conditions and the following
>    disclaimer.
>
> 2. Redistributions in binary form must reproduce the above copyright notice, this list of conditions and the following
>    disclaimer in the documentation and/or other materials provided with the distribution.
>
> Subject to the terms and conditions of this license, each copyright holder and contributor hereby grants to those
> receiving rights under this license a perpetual, worldwide, non-exclusive, no-charge, royalty-free, irrevocable
> (except for failure to satisfy the conditions of this license) patent license to make, have made, use, offer to sell,
> sell, import, and otherwise transfer this software, where such license applies only to those patent claims, already
> acquired or hereafter acquired, licensable by such copyright holder or contributor that are necessarily infringed by:
>
> (a) their Contribution(s) (the licensed copyrights of copyright holders and non-copyrightable additions of
>     contributors, in source or binary form) alone; or
>
> (b) combination of their Contribution(s) with the work of authorship to which such Contribution(s) was added by such
>     copyright holder or contributor, if, at the time the Contribution is added, such addition causes such combination
>     to be necessarily infringed. The patent license shall not apply to any other combinations which include the
>     Contribution.
>
> Except as expressly stated above, no rights or licenses from any copyright holder or contributor is granted under this
> license, whether expressly, by implication, estoppel or otherwise.
>
> DISCLAIMER
>
> THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS" AND ANY EXPRESS OR IMPLIED WARRANTIES,
> INCLUDING, BUT NOT LIMITED TO, THE IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
> DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDERS OR CONTRIBUTORS BE LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL,
> SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR
> SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON ANY THEORY OF LIABILITY,
> WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF
> THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
