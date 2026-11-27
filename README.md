# MyDiskScanner

Analyseur d'espace disque pour Windows, dans l'esprit de WinDirStat, mais moderne, fluide et en mode sombre.

## Télécharger

**[Dernière version](https://github.com/TiBdotNet/Mydiskscanner/releases/latest)** pour Windows 10 et 11.

| Fichier | Type | Pour |
|---|---|---|
| `MyDiskScanner-<version>-x64-setup.exe` | Installeur | La plupart des PC (Intel / AMD) |
| `MyDiskScanner-<version>-arm64-setup.exe` | Installeur | PC ARM (Snapdragon, Surface Pro X…) |
| `MyDiskScanner-<version>-win-x64.zip` | Portable | La plupart des PC (Intel / AMD) |
| `MyDiskScanner-<version>-win-arm64.zip` | Portable | PC ARM |

.NET n'a pas besoin d'être installé, quelle que soit la version choisie.

**Installeur** : lance le `setup.exe` et suis l'assistant. Il :
- installe l'app pour ton compte seulement, sans droits administrateur, ou pour tous les utilisateurs si tu le choisis ;
- crée un raccourci dans le menu Démarrer, et sur le bureau si tu le demandes ;
- ajoute « Analyser avec MyDiskScanner » au clic droit des dossiers et des lecteurs (option décochable).

Pour mettre à jour, lance simplement le nouvel installeur. Pour désinstaller : Paramètres → Applications.

**Portable** : décompresse le zip et lance `MyDiskScanner.exe`. Rien n'est installé.

Au premier lancement, Windows SmartScreen peut afficher « Windows a protégé votre ordinateur », car les fichiers ne sont pas signés. Clique sur « Informations complémentaires », puis « Exécuter quand même ». Le fichier `SHA256SUMS.txt` de la release permet de vérifier le téléchargement :

```powershell
Get-FileHash .\MyDiskScanner-1.0.0-win-x64.zip -Algorithm SHA256
```

## Fonctionnalités

- **Choix des lecteurs** : cartes avec l'espace utilisé/libre. Sélection d'un lecteur, de plusieurs ou de tous (« Tous les lecteurs », Ctrl+A), ou de n'importe quel dossier. Un double-clic sur une carte analyse ce lecteur seul. Plusieurs lecteurs sont analysés en parallèle, un thread par disque, et regroupés sous une racine commune.
- **Survol de la carte** : l'élément sous la souris s'éclaircit et son dossier parent est entouré en pointillés. Après un court arrêt (0,55 s), une infobulle affiche le nom, la taille, la part du total, la date et le chemin.
- **Zoom dans la carte** : double-clic sur un dossier. Une barre « Remonter / Carte entière » apparaît alors en haut à gauche de la carte (raccourcis : Retour arrière et Échap).
- **Avancement de l'analyse** en %, avec une estimation du temps restant.
- **Taille sur disque et taille logique, séparées** : deux colonnes, et un bouton « Sur disque / Logique » qui choisit la mesure utilisée par la carte, les pourcentages, le tri et les extensions. Le choix est mémorisé, et la mesure par défaut est la taille sur disque. Les deux tailles viennent du même appel système (`FILE_FULL_DIR_INFO` : `EndOfFile` et `AllocationSize`). Pour les fichiers compressés, fragmentés ou CompactOS, l'app demande en plus la valeur exacte (`GetCompressedFileSize`). Une taille logique bien plus grande que l'occupation réelle s'affiche en orange.
- **Analyse parallèle et rapide** : `FileSystemEnumerable` (gros tampons, aucune allocation de `FileInfo`), parcours multi-thread. Annulable à tout moment (Échap), les résultats partiels restent affichés.
- **Arborescence virtualisée** : seules les lignes visibles existent à l'écran. Un dossier de 250 000 fichiers s'ouvre en environ 0,2 s, et le défilement reste à environ 10 ms par image.
- **Treemap en coussin** (squarified + cushion shading), calculée hors du thread de l'interface. Son coût dépend du nombre de pixels, pas du nombre de fichiers.
- **Statistiques par extension** avec les couleurs de la carte. Un clic sur une extension la met en évidence dans la carte.
- **Actions** (clic droit) : ouvrir, afficher dans l'Explorateur, copier le chemin, PowerShell ici, actualiser un dossier, zoomer la carte, envoyer à la corbeille, supprimer définitivement.
- **Nettoyage** (bouton « Nettoyer », Ctrl+L) : une fenêtre dédiée liste ce qui peut être supprimé pour gagner de la place, regroupé par catégorie avec un niveau de confiance :
  - *Sans risque* (coché par défaut) : fichiers temporaires, caches des navigateurs et des applications (shaders DirectX/NVIDIA/AMD, Teams, Discord, VS Code…), Windows Update, vidages mémoire et rapports d'erreurs, corbeille, caches NuGet/npm/Yarn/pip/Gradle/Cargo.
  - *À vérifier* : `node_modules`, `bin`/`obj`, `target`, `.vs` à côté d'un fichier de projet, anciens téléchargements (> 3 mois), gros journaux (> 50 Mo), gros fichiers non modifiés depuis plus d'un an (> 1 Go), Windows.old.
  - *Conseil* : `hiberfil.sys` (`powercfg /h off`).

  Les suggestions viennent de l'arbre déjà analysé (aucune relecture du disque, quelques dizaines de ms pour 2,5 millions de fichiers). Les caches sont vidés mais leur dossier est conservé ; les fichiers en cours d'utilisation sont ignorés ; les jonctions et liens symboliques sont retirés sans jamais toucher leur cible. Après le nettoyage, l'arborescence, la carte et les extensions sont mises à jour.
- **23 langues, en un clic** (bouton globe) : anglais, français, espagnol, portugais, italien, allemand, néerlandais, suédois, norvégien, danois, finnois, polonais, tchèque, hongrois, roumain, grec, turc, ukrainien, russe, arabe (interface de droite à gauche), japonais, chinois simplifié et coréen. Toute l'interface change immédiatement, sans redémarrer. Par défaut, la langue de Windows est utilisée. Les traductions sont des fichiers JSON dans `src/MyDiskScanner/Lang/` (une clé absente retombe sur l'anglais).
- **Aide intégrée** (F1) : la documentation de chaque fonctionnalité, traduite, avec la liste des raccourcis.
- **À propos** : version, licence et soutien au projet (don en Bitcoin).
- **Mode sombre / clair** (bouton en haut à droite). Le choix est mémorisé et suit le thème Windows par défaut.

## Pourquoi WinDirStat plante sur les gros dossiers, et pas celui-ci

1. **Liste aplatie et virtualisée** : l'arborescence est une seule liste de lignes avec un recyclage des conteneurs. Les grosses insertions et suppressions envoient une seule notification au lieu d'une par ligne.
2. **Pair d'accessibilité allégé** (`FastListView`) : le pair UI Automation standard de WPF crée un objet par élément de la liste à chaque mise en page. Sur 250 000 lignes, un saut de défilement passait de ~8 ms à ~800 ms.
3. **Treemap bornée par l'écran** : les éléments de moins d'un pixel ne sont jamais parcourus en détail.
4. **Gestionnaire d'erreurs global** : une exception inattendue affiche un message au lieu de fermer l'application.

## Raccourcis

| Touche | Action |
|---|---|
| Ctrl+O | Nouvelle analyse |
| F5 | Actualiser le dossier sélectionné |
| → / ← | Déplier / replier (ou aller au parent) |
| Entrée | Déplier ou ouvrir |
| Suppr / Maj+Suppr | Corbeille / suppression définitive (avec confirmation) |
| Ctrl+C / Ctrl+E | Copier le chemin / Explorateur |
| Ctrl+L | Fenêtre Nettoyage |
| F1 | Aide |
| Retour arrière | Carte : remonter d'un niveau |
| Double-clic sur la carte | Zoomer sur le dossier |
| Échap | Arrêter l'analyse / annuler la mise en évidence |

## Compiler et lancer

Prérequis : SDK .NET 10, Windows 10 ou 11.

```powershell
dotnet run --project src/MyDiskScanner -c Release
```

Pour analyser directement un dossier :

```powershell
dotnet run --project src/MyDiskScanner -c Release -- "D:\"
```

Exécutable autonome (un seul fichier) :

```powershell
dotnet publish src/MyDiskScanner -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=None -o publish
```

Installeur (Inno Setup 6.3 ou plus récent requis), après la commande précédente :

```powershell
iscc /DAppVersion=1.0.0 /DArch=x64 /DPublishDir=..\publish installer\MyDiskScanner.iss
```

## Publier une nouvelle version

Les releases sont générées par GitHub Actions ([`.github/workflows/release.yml`](.github/workflows/release.yml)). Pousser un tag de version suffit :

```powershell
git tag 1.0.1
git push origin 1.0.1
```

Le workflow compile les exécutables win-x64 et win-arm64 (la version de l'application est celle du tag), construit les installeurs avec [Inno Setup](https://jrsoftware.org/isinfo.php) ([`installer/MyDiskScanner.iss`](installer/MyDiskScanner.iss)), crée la release, y joint les installeurs, les zip et `SHA256SUMS.txt`, puis rédige les notes à partir des commits. Pour publier un tag déjà poussé, lance le workflow « Release » à la main depuis l'onglet Actions, en indiquant le tag.

## Licence

Logiciel gratuit, distribué sous licence GNU GPL v3 (voir [LICENCE.md](LICENCE.md)). Développé par ThinkInBytes.

Soutenir le projet (Bitcoin) : `bc1qnkz2690kvm93weg0yd93vmd3jskn3mxwme59an`
