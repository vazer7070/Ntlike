# Mentions des tiers

NTLike utilise ou reprend les éléments ci-dessous. Chacun reste soumis à sa propre licence ; le texte de la licence MIT,
commune à la plupart d'entre eux, figure à la fin de ce document, suivi des licences BSD-2-Clause-Patent et Apache 2.0.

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
| [ModelContextProtocol.Core](https://github.com/modelcontextprotocol/csharp-sdk) (assistants, `ntlike`) | 2.5.0 | Apache-2.0 | © Model Context Protocol a Series of LF Projects, LLC. |
| [Microsoft.Extensions.AI.Abstractions](https://github.com/dotnet/extensions) (dépendance de ModelContextProtocol.Core) | 11.1.0 | MIT | © Microsoft Corporation |
| [System.Diagnostics.DiagnosticSource](https://github.com/dotnet/dotnet) (dépendance de ModelContextProtocol.Core) | 11.0.1 | MIT | © Microsoft Corporation |
| [Microsoft.Extensions.Logging.Abstractions](https://github.com/dotnet/dotnet) (dépendance de SSH.NET et de ModelContextProtocol.Core) | 8.0.3 ; 11.0.1 pour `ntlike` | MIT | © Microsoft Corporation |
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

## 8. Licence Apache 2.0

```text
                                 Apache License
                           Version 2.0, January 2004
                        http://www.apache.org/licenses/

   TERMS AND CONDITIONS FOR USE, REPRODUCTION, AND DISTRIBUTION

   1. Definitions.

      "License" shall mean the terms and conditions for use, reproduction,
      and distribution as defined by Sections 1 through 9 of this document.

      "Licensor" shall mean the copyright owner or entity authorized by
      the copyright owner that is granting the License.

      "Legal Entity" shall mean the union of the acting entity and all
      other entities that control, are controlled by, or are under common
      control with that entity. For the purposes of this definition,
      "control" means (i) the power, direct or indirect, to cause the
      direction or management of such entity, whether by contract or
      otherwise, or (ii) ownership of fifty percent (50%) or more of the
      outstanding shares, or (iii) beneficial ownership of such entity.

      "You" (or "Your") shall mean an individual or Legal Entity
      exercising permissions granted by this License.

      "Source" form shall mean the preferred form for making modifications,
      including but not limited to software source code, documentation
      source, and configuration files.

      "Object" form shall mean any form resulting from mechanical
      transformation or translation of a Source form, including but
      not limited to compiled object code, generated documentation,
      and conversions to other media types.

      "Work" shall mean the work of authorship, whether in Source or
      Object form, made available under the License, as indicated by a
      copyright notice that is included in or attached to the work
      (an example is provided in the Appendix below).

      "Derivative Works" shall mean any work, whether in Source or Object
      form, that is based on (or derived from) the Work and for which the
      editorial revisions, annotations, elaborations, or other modifications
      represent, as a whole, an original work of authorship. For the purposes
      of this License, Derivative Works shall not include works that remain
      separable from, or merely link (or bind by name) to the interfaces of,
      the Work and Derivative Works thereof.

      "Contribution" shall mean any work of authorship, including
      the original version of the Work and any modifications or additions
      to that Work or Derivative Works thereof, that is intentionally
      submitted to Licensor for inclusion in the Work by the copyright owner
      or by an individual or Legal Entity authorized to submit on behalf of
      the copyright owner. For the purposes of this definition, "submitted"
      means any form of electronic, verbal, or written communication sent
      to the Licensor or its representatives, including but not limited to
      communication on electronic mailing lists, source code control systems,
      and issue tracking systems that are managed by, or on behalf of, the
      Licensor for the purpose of discussing and improving the Work, but
      excluding communication that is conspicuously marked or otherwise
      designated in writing by the copyright owner as "Not a Contribution."

      "Contributor" shall mean Licensor and any individual or Legal Entity
      on behalf of whom a Contribution has been received by Licensor and
      subsequently incorporated within the Work.

   2. Grant of Copyright License. Subject to the terms and conditions of
      this License, each Contributor hereby grants to You a perpetual,
      worldwide, non-exclusive, no-charge, royalty-free, irrevocable
      copyright license to reproduce, prepare Derivative Works of,
      publicly display, publicly perform, sublicense, and distribute the
      Work and such Derivative Works in Source or Object form.

   3. Grant of Patent License. Subject to the terms and conditions of
      this License, each Contributor hereby grants to You a perpetual,
      worldwide, non-exclusive, no-charge, royalty-free, irrevocable
      (except as stated in this section) patent license to make, have made,
      use, offer to sell, sell, import, and otherwise transfer the Work,
      where such license applies only to those patent claims licensable
      by such Contributor that are necessarily infringed by their
      Contribution(s) alone or by combination of their Contribution(s)
      with the Work to which such Contribution(s) was submitted. If You
      institute patent litigation against any entity (including a
      cross-claim or counterclaim in a lawsuit) alleging that the Work
      or a Contribution incorporated within the Work constitutes direct
      or contributory patent infringement, then any patent licenses
      granted to You under this License for that Work shall terminate
      as of the date such litigation is filed.

   4. Redistribution. You may reproduce and distribute copies of the
      Work or Derivative Works thereof in any medium, with or without
      modifications, and in Source or Object form, provided that You
      meet the following conditions:

      (a) You must give any other recipients of the Work or
          Derivative Works a copy of this License; and

      (b) You must cause any modified files to carry prominent notices
          stating that You changed the files; and

      (c) You must retain, in the Source form of any Derivative Works
          that You distribute, all copyright, patent, trademark, and
          attribution notices from the Source form of the Work,
          excluding those notices that do not pertain to any part of
          the Derivative Works; and

      (d) If the Work includes a "NOTICE" text file as part of its
          distribution, then any Derivative Works that You distribute must
          include a readable copy of the attribution notices contained
          within such NOTICE file, excluding those notices that do not
          pertain to any part of the Derivative Works, in at least one
          of the following places: within a NOTICE text file distributed
          as part of the Derivative Works; within the Source form or
          documentation, if provided along with the Derivative Works; or,
          within a display generated by the Derivative Works, if and
          wherever such third-party notices normally appear. The contents
          of the NOTICE file are for informational purposes only and
          do not modify the License. You may add Your own attribution
          notices within Derivative Works that You distribute, alongside
          or as an addendum to the NOTICE text from the Work, provided
          that such additional attribution notices cannot be construed
          as modifying the License.

      You may add Your own copyright statement to Your modifications and
      may provide additional or different license terms and conditions
      for use, reproduction, or distribution of Your modifications, or
      for any such Derivative Works as a whole, provided Your use,
      reproduction, and distribution of the Work otherwise complies with
      the conditions stated in this License.

   5. Submission of Contributions. Unless You explicitly state otherwise,
      any Contribution intentionally submitted for inclusion in the Work
      by You to the Licensor shall be under the terms and conditions of
      this License, without any additional terms or conditions.
      Notwithstanding the above, nothing herein shall supersede or modify
      the terms of any separate license agreement you may have executed
      with Licensor regarding such Contributions.

   6. Trademarks. This License does not grant permission to use the trade
      names, trademarks, service marks, or product names of the Licensor,
      except as required for reasonable and customary use in describing the
      origin of the Work and reproducing the content of the NOTICE file.

   7. Disclaimer of Warranty. Unless required by applicable law or
      agreed to in writing, Licensor provides the Work (and each
      Contributor provides its Contributions) on an "AS IS" BASIS,
      WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or
      implied, including, without limitation, any warranties or conditions
      of TITLE, NON-INFRINGEMENT, MERCHANTABILITY, or FITNESS FOR A
      PARTICULAR PURPOSE. You are solely responsible for determining the
      appropriateness of using or redistributing the Work and assume any
      risks associated with Your exercise of permissions under this License.

   8. Limitation of Liability. In no event and under no legal theory,
      whether in tort (including negligence), contract, or otherwise,
      unless required by applicable law (such as deliberate and grossly
      negligent acts) or agreed to in writing, shall any Contributor be
      liable to You for damages, including any direct, indirect, special,
      incidental, or consequential damages of any character arising as a
      result of this License or out of the use or inability to use the
      Work (including but not limited to damages for loss of goodwill,
      work stoppage, computer failure or malfunction, or any and all
      other commercial damages or losses), even if such Contributor
      has been advised of the possibility of such damages.

   9. Accepting Warranty or Additional Liability. While redistributing
      the Work or Derivative Works thereof, You may choose to offer,
      and charge a fee for, acceptance of support, warranty, indemnity,
      or other liability obligations and/or rights consistent with this
      License. However, in accepting such obligations, You may act only
      on Your own behalf and on Your sole responsibility, not on behalf
      of any other Contributor, and only if You agree to indemnify,
      defend, and hold each Contributor harmless for any liability
      incurred by, or claims asserted against, such Contributor by reason
      of your accepting any such warranty or additional liability.

   END OF TERMS AND CONDITIONS

   APPENDIX: How to apply the Apache License to your work.

      To apply the Apache License to your work, attach the following
      boilerplate notice, with the fields enclosed by brackets "[]"
      replaced with your own identifying information. (Don't include
      the brackets!)  The text should be enclosed in the appropriate
      comment syntax for the file format. We also recommend that a
      file or class name and description of purpose be included on the
      same "printed page" as the copyright notice for easier
      identification within third-party archives.

   Copyright [yyyy] [name of copyright owner]

   Licensed under the Apache License, Version 2.0 (the "License");
   you may not use this file except in compliance with the License.
   You may obtain a copy of the License at

       http://www.apache.org/licenses/LICENSE-2.0

   Unless required by applicable law or agreed to in writing, software
   distributed under the License is distributed on an "AS IS" BASIS,
   WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
   See the License for the specific language governing permissions and
   limitations under the License.
```
