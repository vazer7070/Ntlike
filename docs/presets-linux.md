# Presets d'images Linux

Un preset dont `system` vaut `linux` s'applique à une image Linux. Il garde les sections communes de [presets.md](presets.md)
(`deployment`) et remplace les sections de Windows par `linux`. Une section de l'autre système est gardée, mais sans effet.

```json
{
  "schemaVersion": 1,
  "name": "Serveur Ubuntu",
  "system": "linux",
  "linux": {
    "packages": { "remove": ["snapd"], "install": ["htop"] },
    "files": { "write": [{ "path": "/etc/motd", "content": "Bienvenue\n" }] }
  }
}
```

## `linux` : image Linux

#### `linux.packages` : paquets
| Propriété | Rôle |
|---|---|
| `remove` | Paquets à retirer, avec leurs réglages. |
| `install` | Paquets à ajouter depuis les dépôts. |

#### `linux.files` : fichiers
| Propriété | Rôle |
|---|---|
| `write` | Fichiers texte : `path` dans l'image, `content`, droits `mode` (`0644`). |
| `copy` | Fichiers et dossiers de l'ordinateur (`source`) copiés à `path`. |
| `remove` | Chemins à retirer. |

#### `linux.output` : résultat
| Propriété | Rôle |
|---|---|
| `compression` | `same` (celle de la source, par défaut), `zstd`, `xz`, `gzip`. |
| `path` | Fichier produit. |
| `label` | Étiquette de l'ISO. |
