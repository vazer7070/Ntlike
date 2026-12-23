# Module I — Presets : sérialisation, migrations, validation, schéma et modèles

Le module rend les presets (`*.ntlike.json`) sûrs à lire, à écrire et à partager :

- chargement tolérant sur la forme (commentaires, casse, virgules finales) mais strict sur le fond, avec des erreurs en
  français qui donnent le chemin de la propriété, la ligne et la colonne ;
- écriture déterministe (UTF‑8 sans BOM, LF, propriétés dans l'ordre du modèle) ;
- chaîne de migrations entre versions du format (version 1 : identité) ;
- schéma JSON publié (`docs/presets.schema.json`), vérifié par les tests ;
- validation de cohérence (`PresetValidator`, codes `NTL-<DOMAINE>-NNN`) ;
- dix modèles livrés et documentation utilisateur (`docs/presets.md`).

## Fichiers du module

| Fichier | Contenu |
|---|---|
| `src/Ntlike.Core/Presets/PresetSerializer.cs` | `PresetSerializer` (lecture, écriture) et `PresetLoadResult`. |
| `Presets/PresetFormatException.cs`, `Presets/PresetIssueCodes.cs` | Erreur bloquante de chargement ; codes `NTL-PRESET-001` à `NTL-PRESET-013`. |
| `Presets/PresetJsonScanner.cs`, `Presets/PresetPath.cs` | Analyse préalable du texte (syntaxe, doublons, positions) ; chemins de propriétés. |
| `Presets/PresetContract.cs` (interne) | Parcours de l'arbre JSON selon le contrat du sérialiseur (propriétés inconnues, `null`, suggestions) et des valeurs d'un `Preset`. |
| `Presets/PresetMigrations.cs` | `IPresetMigration`, `PresetMigration`, `PresetMigrationContext`, `PresetMigrator`. |
| `Presets/PresetSchema.cs` | Génération du schéma JSON. |
| `Presets/PresetSecrets.cs` | Inventaire des secrets d'un preset. |
| `Presets/PresetTemplates.cs` | Accès aux modèles intégrés. |
| `Presets/PresetValidator.cs`, `Presets/PresetValidator.<Domaine>.cs` | Point d'entrée, contexte et règles de validation, réparties par domaine. |
| `src/Ntlike.Core/Templates/Presets/*.ntlike.json`, `samples/*.ntlike.json` | Les dix modèles, cinq par système ; les copies de `samples/` sont identiques à l'octet près (test). |
| `docs/presets.md`, `docs/presets.schema.json` | Documentation utilisateur, schéma publié. |
| `tests/Ntlike.Core.Tests/Presets/**` | Tests du module. |

Les classes d'options (`Preset.cs`, `ComponentOptions.cs`, `UnattendOptions.cs`…) n'appartiennent pas au module : il les
lit, les décrit et les valide sans les modifier.

## API publique pour la CLI et l'interface graphique

| Membre | Usage |
|---|---|
| `PresetSerializer.LoadFile(path)` | Ouvre un fichier (16 Mio au plus). |
| `PresetSerializer.Load(string json, string? sourceName = null)` | Charge un texte (éditeur JSON intégré, presse-papiers). |
| `PresetSerializer.Load(ReadOnlySpan<byte> data, string? sourceName = null)` | Charge des octets : UTF‑8, ou UTF‑16/UTF‑32 précédés d'un BOM. |
| `PresetLoadResult` | `Preset`, `Issues` (problèmes non bloquants du chargement), `SourceSchemaVersion`, `WasMigrated`, `SourceName`, `HasWarnings`. |
| `PresetFormatException` | Erreur bloquante : `Code`, `PropertyPath`, `Line`, `Column` (base 1, colonne en caractères), `SourceName`. Dérive de `JsonException`. |
| `PresetIssueCodes` | Constantes des codes de chargement (`InvalidJson`, `UnknownProperty`, `Migrated`…). |
| `PresetSerializer.Save(preset)`, `SaveToUtf8Bytes(preset)`, `SaveFile(path, preset)` | Texte déterministe, octets UTF‑8 sans BOM, fichier (écriture atomique). |
| `PresetSerializer.FileExtension`, `PresetSerializer.MaxFileSizeBytes` | `.ntlike.json` et 16 Mio. |
| `PresetValidator.Validate(preset, context)` | Problèmes de cohérence (`ValidationIssue`), dans l'ordre des sections. |
| `PresetValidationContext` | Informations facultatives qui affinent la validation (voir plus bas). |
| `PresetSecrets.Find(preset)`, `PresetSecrets.HasPlainSecrets(preset)` | Secrets renseignés (`PresetSecretReference` : `Path`, `Purpose`, `Secret`) ; présence d'un secret en clair non vide. |
| `PresetTemplates.List()`, `Find(id)`, `ReadText(id)`, `Load(id)`, `Create(id, createdAt)` | Modèles livrés (`PresetTemplateInfo` : `Id`, `FileName`, `Name`, `Description`). |
| `PresetSchema.Generate()`, `PresetSchema.GenerateNode()`, `PresetSchema.MetaSchemaUri` | Schéma JSON (texte ou arbre), métaschéma draft 2020-12. |
| `PresetMigrator`, `IPresetMigration`, `PresetMigration`, `PresetMigrationContext` | Migrations entre versions du format. |

Les méthodes statiques n'ont pas d'état modifiable (la liste des modèles est calculée une seule fois, de façon sûre entre
fils) : elles peuvent être appelées depuis plusieurs fils à la fois.

### Ouvrir un preset

```csharp
PresetLoadResult loaded;
try
{
    loaded = PresetSerializer.LoadFile(path);
}
catch (PresetFormatException ex)
{
    // ex.Message est complet, en français et préfixé par le chemin du fichier : l'afficher tel quel.
    // ex.Code, ex.PropertyPath, ex.Line et ex.Column servent à placer le curseur ou à surligner le champ.
    return;
}
catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
{
    // Fichier introuvable (FileNotFoundException), accès refusé, erreur de lecture : messages en français.
    return;
}

var preset = loaded.Preset;     // toujours à la version Preset.CurrentSchemaVersion
var issues = loaded.Issues;     // NTL-PRESET-010 à 013, à présenter avec ceux de la validation
```

- `WasMigrated` : le preset vient d'une version antérieure du format ; proposer de le réenregistrer.
- Une propriété inconnue (`NTL-PRESET-010`) n'est pas conservée par `Save` : avant d'écraser le fichier d'origine,
  l'interface doit prévenir l'utilisateur (ou proposer « Enregistrer sous »).
- `sourceName` (le chemin pour `LoadFile`) préfixe tous les messages ; il est repris dans `PresetLoadResult.SourceName`.

### Enregistrer

```csharp
preset.ModifiedAt = DateTimeOffset.Now;   // le sérialiseur ne modifie jamais le preset
if (PresetSecrets.HasPlainSecrets(preset))
{
    // Proposer la saisie à la construction, une variable d'environnement ou le chiffrement DPAPI.
}

PresetSerializer.SaveFile(path, preset);
```

- `Save` écrit `schemaVersion` à la version actuelle, toutes les propriétés non `null` (valeurs par défaut comprises) dans
  l'ordre de déclaration des classes d'options, avec une indentation de deux espaces, des fins de ligne LF et un saut de
  ligne final. Deux appels sur le même preset produisent les mêmes octets.
- `SaveFile` écrit d'abord un fichier temporaire du même dossier (`.<nom>.<aléa>.tmp`, vidé sur le disque) puis le
  renomme par-dessus la cible : un preset existant n'est jamais laissé à moitié écrit. Le dossier est créé au besoin. Les
  erreurs sont des `IOException` ou `UnauthorizedAccessException` au message français ; le fichier temporaire est supprimé.
- Les secrets sont écrits tels qu'ils sont stockés, y compris en clair : c'est la validation qui le signale
  (`NTL-PRESET-024`).

### Valider

```csharp
var context = new PresetValidationContext
{
    IsKnownTweak = id => …,       // catalogue des réglages (module B)
    IsKnownLocale = name => …,    // catalogue des langues (module C)
    IsKnownTimeZone = id => …,    // catalogue des fuseaux horaires (module C)
    TargetBuild = build,          // build de l'image choisie, si elle est connue (module A)
    TargetIsServer = isServer,
};

var all = loaded.Issues.Concat(PresetValidator.Validate(preset, context)).ToList();
```

- `Validate` est **pure** : ni disque, ni réseau, ni horloge ; elle ne modifie pas le preset. Elle peut être relancée à
  chaque modification dans l'interface (avec un court délai de regroupement des frappes).
- Chaque problème porte un `Path` au format pointé, le même que `PresetFormatException.PropertyPath`
  (`unattend.localAccounts[0].name`) : l'interface peut relier le problème au champ concerné.
- Gravités : `Error` rend le plan non exécutable, `Warning` signale un risque ou un réglage probablement involontaire,
  `Info` explique un comportement. Chaque code a une gravité unique (test).
- `PlanBuilder.Build(preset, request, secrets, validationContext)` ajoute déjà ces problèmes au plan : la CLI n'a pas à
  revalider avant une construction, mais doit transmettre le même contexte.
- Effet du contexte (chaque membre est facultatif) :

| Membre | Absent (`null`) | Renseigné |
|---|---|---|
| `IsKnownTweak` | Forme de l'identifiant seulement (`NTL-REG-103`, avertissement). | Identifiant inconnu : `NTL-REG-102` (erreur). |
| `TargetBuild` | Règles propres à une version de Windows ignorées, sauf `NTL-WDS-111` (appliquée par prudence). | `NTL-REG-111`, `NTL-UNATT-134` (build 26200 et plus), format du menu Démarrer (`NTL-FILE-103`), `NTL-WDS-111` écartée avant Windows 11. |
| `TargetIsServer` | `NTL-UNATT-144` ignorée. | `true` : `NTL-UNATT-144` (mot de passe administrateur manquant sur Windows Server). |
| `IsKnownLocale`, `IsKnownTimeZone` | Format seulement (`NTL-DISM-101`, `NTL-DISM-103`, `NTL-UNATT-104`, `NTL-UNATT-106`). | Valeurs inconnues : `NTL-DISM-105`, `NTL-DISM-106`, `NTL-UNATT-146`, `NTL-UNATT-147`. |

### Secrets, modèles et schéma

- `PresetSecrets.Find` découvre chaque `SecretValue` non `null` en parcourant le preset selon le contrat du sérialiseur
  (un nouveau champ secret des classes d'options est donc trouvé sans modification du module) et l'accompagne d'un libellé
  français (« Mot de passe du compte local « Support » »…) que l'interface peut afficher lors de la saisie ou passer à
  `ISecretResolver.Resolve`. Un champ absent de la table des libellés reçoit un libellé générique (« Secret « chemin » »).
- `PresetTemplates` sert la commande « Nouveau à partir d'un modèle » : `List()` (triée par identifiant), puis
  `Create(id, DateTimeOffset.Now)` qui renvoie une nouvelle instance datée. Toutes les méthodes acceptent l'identifiant
  (`windows11-pro-allege`) ou le nom de fichier, sans tenir compte de la casse ; pour un modèle inconnu, `Find` renvoie
  `null` et les autres lèvent `KeyNotFoundException` (message qui liste les modèles disponibles).
- `PresetSchema.Generate()` permet par exemple une commande CLI qui exporte le schéma ; le fichier publié est
  `docs/presets.schema.json`.

## Conception du chargement

`PresetSerializer.Load` enchaîne :

1. **Décodage** (octets) : BOM UTF‑8, UTF‑16 ou UTF‑32 ; sans BOM, UTF‑8 strict. Octets nuls sans BOM, encodage
   invalide ou plus de 16 Mio : `NTL-PRESET-007`.
2. **Analyse préalable** (`PresetJsonScanner`, `Utf8JsonReader`, profondeur 64 au plus) : erreurs de syntaxe expliquées en
   français avec ligne et colonne (`NTL-PRESET-001`), propriétés en double sans tenir compte de la casse
   (`NTL-PRESET-006`, avec les deux lignes), et table « chemin → position » (`PresetSourceMap`) qui sert aux messages
   suivants.
3. **Arbre JSON** (`JsonNode`, noms insensibles à la casse, commentaires et virgules finales acceptés). Racine non objet ou
   document vide : `NTL-PRESET-002`.
4. **Version** : `schemaVersion` absent → version 1 et information `NTL-PRESET-013` ; valeur non entière ou inférieure à
   1 → `NTL-PRESET-003` ; plus récente que la version prise en charge → `NTL-PRESET-004`.
5. **Migrations** (`PresetMigrator`) jusqu'à la version actuelle, une information `NTL-PRESET-012` par étape.
6. Retrait de `$schema` (référence pour les éditeurs).
7. **Nettoyage selon le contrat** (`PresetContract.Clean`) : l'arbre est comparé aux métadonnées `JsonTypeInfo` du
   sérialiseur, c'est-à-dire au contrat réel de la désérialisation. Une propriété inconnue produit l'avertissement
   `NTL-PRESET-010` (avec sa position et, si un nom connu est proche — casse, tirets et soulignés ignorés, ou distance
   d'édition faible —, la correction probable) puis est ignorée par la désérialisation. Une valeur ou un élément de liste
   `null` là où le modèle n'en accepte pas est retiré (`NTL-PRESET-011`) : la valeur par défaut est conservée.
8. **Désérialisation** avec `NtlikeJson.Options`. Une `JsonException` devient `NTL-PRESET-005` avec le chemin, la ligne,
   le type attendu et, pour une énumération, les valeurs possibles (en *camelCase*).
9. `SchemaVersion` vaut la version actuelle ; `PresetLoadResult` rassemble le preset et les problèmes non bloquants.

Les erreurs de format lèvent toutes `PresetFormatException` (les `JsonException` du sérialiseur sont traduites). Aucun
message ne reprend la valeur d'un secret (test).

## Migrations

`PresetMigrator.Default` ne contient aucune étape : la version 1 est la version actuelle et la migration est l'identité
(testée). Pour introduire une version 2 du format :

1. Faire passer `Preset.CurrentSchemaVersion` à 2 (`Preset.cs` n'appartient pas au module : modification à coordonner
   avec l'orchestrateur, dans le commit qui change le modèle).
2. Ajouter à `PresetMigrator.Default` une étape `new PresetMigration(1, "description française", (node, context) => …)`.
   Elle travaille sur l'arbre JSON brut, **avant** le nettoyage et la désérialisation : renommer, déplacer ou convertir des
   propriétés. Les objets de l'arbre sont insensibles à la casse. Une migration ne lit aucun fichier et ne dépend pas de
   l'hôte ; si elle doit faire un choix à la place de l'utilisateur ou perdre une information, elle le signale avec
   `context.Warn(message, path)`.
3. Ajouter un test de migration (texte en version 1 → preset attendu) et régénérer le schéma.

Une version future sans étape pour une version intermédiaire lève `NTL-PRESET-008`. Le chargement avec une chaîne de
migrations particulière (`PresetSerializer.Load(json, sourceName, migrator)`) est interne et réservé aux tests.

## Schéma JSON

`PresetSchema` utilise `JsonSchemaExporter` sur les mêmes options que le sérialiseur, puis :

- déclare le métaschéma draft 2020-12, un titre, une description et la propriété facultative `$schema` ;
- ferme tous les objets (`additionalProperties: false`), en accord avec l'avertissement `NTL-PRESET-010` ;
- ajoute les valeurs par défaut simples (texte, nombre, booléen, énumération, liste de valeurs simples) lues sur une
  instance neuve de chaque classe d'options, les descriptions des sections racines et les bornes de `schemaVersion` (de 1
  à la version actuelle) ;
- décrit les énumérations à drapeaux (`targets`) par un motif de noms séparés par des virgules, ou un nombre.

Le schéma décrit la forme canonique écrite par `Save` ; le chargement reste plus tolérant (casse, nombres entre
guillemets, commentaires). Le test `PresetSchemaTests.CommittedSchema_MatchesGeneratedSchema` compare le fichier publié au
schéma généré. Après une modification des classes d'options (y compris lors d'une fusion), régénérer puis valider le
fichier :

```sh
NTLIKE_UPDATE_SCHEMA=1 dotnet test tests/Ntlike.Core.Tests/Ntlike.Core.Tests.csproj --filter FullyQualifiedName~PresetSchemaTests
```

(PowerShell : `$env:NTLIKE_UPDATE_SCHEMA='1'` puis la même commande.)

## Validation

`PresetValidator.Validate` crée un vérificateur (`Checker`, classe partielle) qui parcourt les sections dans l'ordre du
preset : général, composants, mises à jour et pilotes, registre, services, paramètres, fichier de réponses, domaine,
post-installation, support, FOG, WDS, kit réseau.

| Fichier | Domaines de codes |
|---|---|
| `PresetValidator.cs` | Point d'entrée, `PresetValidationContext`, outils communs (`Error`, `Warning`, `Info`, `Show`, `Items`…). |
| `PresetValidator.General.cs` | `PRESET` (nom, version, énumérations et sections `null` d'un preset construit par programme, secrets, chemins et jetons). |
| `PresetValidator.Components.cs` | `COMP`, `UPD`, `DRV` (motifs ; composants protégés, risqués ou requis par winget : catalogues du module Composants ; chemins de l'image : `ImagePathGuard`). |
| `PresetValidator.System.cs` | `REG`, `SVC`, `DISM` (langues, clavier, fuseau), `FILE`. |
| `PresetValidator.Unattend.cs` | `UNATT` (et `NTL-PRESET-026` pour les pilotes de Windows PE). |
| `PresetValidator.Domain.cs` | `DOM`, `POST` (règles des modules Unattend, Domain et PostSetup). |
| `PresetValidator.Deployment.cs` | `MEDIA`, `ISO`, `FOG`, `WDS`, `NET`. |

Principes :

- codes `NTL-PRESET-0xx` pour les règles générales, `NTL-<DOMAINE>-1xx` pour les sections ; messages en français qui
  disent quoi faire ;
- les valeurs citées passent par `Show` (tronquées à 60 caractères) ; un secret n'est jamais cité, seul le nom d'une
  variable d'environnement peut l'être ;
- une section, une liste ou un élément `null` ne fait jamais échouer la validation : `NTL-PRESET-023` le signale ;
- les éléments désactivés (`enabled: false`) ne sont pas vérifiés, hormis la cohérence du modèle (`NTL-PRESET-022`,
  `NTL-PRESET-023`) ;
- les risques documentés (WDS mains libres, REMINST lisible, jonction hors ligne en série, jetons FOG, BypassNRO…)
  s'appuient sur les notes de `docs/dev/research/`.

### Accord avec la planification

Le planificateur de chaque module fait autorité ; le validateur donne la même réponse plus tôt, sans accès au disque ni aux
secrets :

- ce que la planification refuse d'après le preset seul est une **erreur** du validateur ; ce qu'elle corrige ou ignore
  (nombre de tentatives, dossier des journaux, nom manquant, délai de 0) est un **avertissement** qui dit quelle valeur sera
  utilisée ;
- le validateur ne bloque jamais une configuration que la planification prend en charge. Il n'est plus strict que pour des
  valeurs vides, hors limites ou contradictoires, des suppressions dangereuses et des jonctions qui n'auraient pas lieu ;
  ces codes sont énumérés dans `PresetPlannerAgreementTests.DeliberatelyStricter` ;
- une règle partagée n'est écrite qu'une fois et appelée des deux côtés :

| Règle | Implémentation commune |
|---|---|
| Nom d'ordinateur (longueur, caractères, noms réservés, chaînes SDDL) et modèles de nom | `Utilities/ComputerNameRules.cs` (aussi repris par le script PowerShell généré) |
| Groupe de travail, domaine, unité d'organisation, compte de jonction | `UnattendValidation.CheckWorkgroupName`, `CheckDomainName`, `CheckOrganizationalUnit`, `CheckJoinUsername` |
| Administrateurs locaux du domaine, nouvelles tentatives | `DomainAccountName.TryParse`, `DomainJoinValidator.EffectiveRetryCount`, `EffectiveRetryDelaySeconds` |
| Paquets, empreintes, URL, dossier des journaux de la post-installation | `PostSetupAnalyzer.IsPackageId`, `IsPackageVersion`, `IsSha256`, `IsSafeHttpsUrl`, `IsRootFolder`, `NormalizeLogDirectory` |
| Composants protégés, chemins de l'image | `CatalogMatcher.FindProtectedConflicts`, `ImagePathGuard` |
| Serveur FOG, client, iPXE | `FogServerAddress.TryParse`, `FogClientPlanner.NormalizeSha256`, `FogCertificatePinning.TryNormalizeFingerprint`, `FogIpxe.IsValidBaseUrl`, `FogPxeMenuEntryDefinition.Validate` |
| WDS et kit réseau | expressions et méthodes internes de `WdsPlanner` et `NetworkKitPlanner` |

`PresetPlannerAgreementTests` passe chaque cas de `PresetValidatorRuleTests` par `PlanBuilder`, dans les deux sens : un
preset sans erreur du validateur ne doit donner aucune erreur de planification (fichiers présents, secrets disponibles), et
une erreur du validateur doit être partagée par la planification ou figurer dans la liste ci-dessus.

Codes retirés, à ne pas réutiliser : `NTL-FOG-109` et `NTL-FOG-119` (l'installation du client attend elle-même le réseau ; le
script de capture demande le jeton manquant), `NTL-WDS-106` (les identifiants du client WDS ne sont jamais écrits).

Ajouter une règle :

1. prendre le prochain numéro libre du domaine et l'écrire dans la section concernée, avec une gravité fixe ;
2. ajouter un cas à `PresetValidatorRuleTests` (nom, modification du preset, code, gravité, chemin) : le test vérifie que
   le code apparaît avec cette gravité et ce chemin, et qu'il n'apparaît pas sur le preset par défaut ;
3. ajouter la ligne du code au tableau de son domaine dans `docs/presets.md`, avec la même gravité.

Les tests échouent si un code du validateur n'a pas de cas, n'est pas documenté, change de gravité d'un appel à l'autre ou
si la documentation cite un code inexistant.

## Modèles livrés

| Identifiant | Scénario |
|---|---|
| `windows11-pro-allege` | Poste autonome allégé, compte local au mot de passe saisi à la construction, ISO. |
| `windows11-entreprise-domaine-hors-ligne` | Jonction hors ligne (`djoin`), pilotes, mises à jour, .NET Framework 3.5. |
| `reference-fog-sysprep` | Image de référence capturée par FOG (client en https, kit de capture). |
| `deploiement-wds` | Import dans WDS, fichier de réponses sans secret, démarrage sur le WinPE du kit réseau. |
| `kit-deploiement-reseau-winpe` | Kit réseau démarré depuis le menu iPXE de FOG, jonction après l'installation. |

Règles vérifiées par les tests : chargement sans aucun problème, validation sans erreur pour les builds 19045, 22631,
26100, 26200 et une build inconnue, réglages pris uniquement dans la liste des identifiants canoniques du catalogue
(`PresetSampleTests.CanonicalTweaks`), logiciels décrits explicitement (sans `catalogId`), secrets uniquement en saisie ou
en variable d'environnement, conformité au schéma publié, aller-retour `Save`/`Load`, UTF‑8 sans BOM avec fins de ligne
LF, copies de `samples/` identiques. Les modèles référencent le schéma par `"$schema": "../docs/presets.schema.json"`
(chemin valable depuis `samples/`).

## Tests

| Classe | Couverture |
|---|---|
| `PresetSerializerTests` | Chargement (encodages, erreurs avec position, doublons, propriétés inconnues, `null`, énumérations), écriture déterministe, fichiers. |
| `PresetMigrationTests` | Identité de la version 1, chaîne d'étapes, étape manquante, versions hors limites. |
| `PresetSchemaTests` | Schéma publié à jour, structure, valeurs par défaut, énumérations. |
| `PresetValidatorRuleTests` | Un cas par règle (chaque code du validateur) et couverture des codes. |
| `PresetValidatorTests` | Propriétés générales : preset par défaut sans problème, preset non modifié, secrets jamais cités, ordre et chemins. |
| `PresetComponentRulesTests` | Règles des composants alignées sur les catalogues (éléments protégés, risqués, requis par winget). |
| `PresetPlannerAgreementTests` | Accord avec la planification, dans les deux sens, et configurations qui ne doivent pas être bloquées. |
| `PresetCatalogIntegrationTests` | Modèles et contexte de validation avec les catalogues intégrés (réglages, langues, fuseaux horaires). |
| `PresetSampleTests` | Modèles et API `PresetTemplates`. |
| `PresetDocumentationTests` | Tableaux de codes de `docs/presets.md` (présence, unicité, gravités), jetons, exemples JSON chargés et validés. |
| `JsonSchemaChecker` | Vérificateur minimal du sous-ensemble de JSON Schema produit par `PresetSchema` (utilisé par les tests). |

## Sécurité

- Aucun secret n'est jamais journalisé ni cité dans un message : ni au chargement (une valeur invalide dans un secret
  n'est pas reprise), ni à la validation (tests avec un marqueur).
- Les secrets en clair sont acceptés pour ne pas bloquer un utilisateur, mais signalés (`NTL-PRESET-024`) ; les modèles
  n'en contiennent pas. `PresetSecrets.HasPlainSecrets` permet de prévenir avant l'enregistrement ou le partage.
- Un secret chiffré (DPAPI) est signalé comme non portable (`NTL-PRESET-030`) : il ne se déchiffre que sur l'ordinateur
  qui l'a chiffré (et, pour `dpapi-user`, avec le même compte).
- La validation signale les fuites prévisibles : mot de passe de jonction dans un fichier de réponses associé à une image
  WDS (`NTL-WDS-108`), image WDS lisible sur REMINST (`NTL-WDS-110`), mode mains libres réactivé, compte de partage du
  kit réseau, masquage base64 des mots de passe du fichier de réponses qui n'est pas un chiffrement.
- Limites de ressources au chargement : 16 Mio, profondeur 64, encodage strict ; aucune référence externe n'est suivie
  (`$schema` est ignoré, jamais téléchargé).
- La validation ne lit aucun fichier : un chemin du preset n'est jamais ouvert à ce stade.

## Limites connues

- L'enregistrement ne conserve ni les commentaires, ni `$schema`, ni les propriétés inconnues (signalées au chargement).
- Les classes d'options n'ont pas de commentaires XML disponibles à l'exécution : seules les sections racines du schéma ont
  une description ; les propriétés imbriquées n'en ont pas (la documentation utilisateur les décrit).
- Le schéma publié doit être régénéré après toute modification des classes d'options, y compris lors d'une fusion.
- `JsonSchemaChecker` (tests) ne couvre que les mots-clés produits par `PresetSchema`.
- Les vérifications de réglages, langues, fuseaux horaires, build et édition dépendent du contexte fourni par l'appelant ;
  sans contexte, seule la forme est vérifiée.
- `PresetSampleTests.CanonicalTweaks` fige les identifiants de réglages utilisés par les modèles et la documentation ;
  `PresetCatalogIntegrationTests` vérifie qu'ils existent dans `Catalog/Data/tweaks.json`.
- Le format des jetons FOG n'est vérifié que pour les jetons en clair (les autres ne sont connus qu'à la construction).
- `NTL-DOM-124` (nom d'ordinateur non fixe avec une jonction hors ligne) est un rappel de prudence : NTLike ne lit pas le
  fichier `djoin` pour comparer les noms.
