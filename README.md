# CleanPuter

**Analyse, nettoie et optimise un PC Windows 10/11, dans une seule application gratuite.**

CleanPuter réunit ce que font d'habitude quatre logiciels : la carte du disque de WinDirStat, le nettoyage de CCleaner (fonctions payantes comprises), la récupération de fichiers de Recuva et la fiche matérielle de Speccy. Il ajoute des **suggestions intelligentes**. Elles repèrent ce qui ne te sert probablement plus et expliquent pourquoi.

Un seul `.exe`, rien à installer, aucune télémétrie, aucune publicité.

![Bilan](docs/bilan.png)

## Fonctions

### Analyser
- **Bilan** : espace libre, fichiers à nettoyer, programmes au démarrage, cookies et mises à jour, en un coup d'œil.
- **Carte du disque** : arborescence triée par taille et carte colorée par type de fichier (treemap). Onglets Gros fichiers et Types. Export CSV. Lit 1,7 million de fichiers en une vingtaine de secondes.
- **Suggestions** : vieux projets de code (`node_modules`, `bin`, `target`…), installateurs déjà utilisés, archives déjà extraites, téléchargements interrompus, caches de gestionnaires de paquets, modèles d'IA téléchargés, anciennes versions d'applications, sauvegardes d'iPhone, machines virtuelles oubliées, copies en double, ancienne version de Windows, veille prolongée… Chaque suggestion a un niveau de confiance et une explication.
- **Doublons** : compare le contenu réel des fichiers, pas seulement leur nom. Une copie est toujours conservée.

![Carte du disque](docs/carte-du-disque.png)

### Nettoyer
- **Nettoyage** : fichiers temporaires, journaux et rapports de plantage de Windows, caches (shaders, Internet, DNS, miniatures), historiques de l'Explorateur, raccourcis cassés, ainsi que les caches et traces des navigateurs et des applications courantes. Effacement sécurisé en plusieurs passes au choix. Les cookies des sites choisis sont gardés.
- **Récupération** : retrouve les fichiers supprimés, même après avoir vidé la corbeille. Lecture directe de la table NTFS, et une analyse approfondie retrouve aussi des fichiers par leur contenu. Aperçu des images et état de chaque fichier (intact, partiel, écrasé).
- **Registre** : entrées orphelines qui pointent vers des fichiers disparus. Une sauvegarde `.reg` est créée avant chaque correction.

![Nettoyage](docs/nettoyage.png)

### Optimiser
- **Applications** : désinstaller, réparer, renommer ou retirer de la liste, y compris les applications du Microsoft Store. Export CSV.
- **Mises à jour** : met à jour tes applications en un clic grâce à `winget`.
- **Démarrage** : programmes, tâches planifiées, services et menu contextuel. Toute désactivation est réversible.
- **Mise en sommeil** : empêche une application de tourner en arrière-plan sans la désinstaller. Les logiciels de sécurité restent protégés.

### Système
- **Matériel** : processeur, mémoire, carte mère, carte graphique, disques (santé, température, usure), batterie, réseau, son et périphériques, avec les températures en direct.
- **Pilotes** : liste, sauvegarde et mise à jour via Windows Update.
- **Navigateurs** : extensions de Chrome, Edge, Brave, Vivaldi, Opera et Firefox, avec leurs droits d'accès, et la liste des cookies à garder.
- **Disques et restauration** : points de restauration, optimisation des disques, nettoyage des composants Windows, effacement de l'espace libre ou d'un disque entier.
- **Réglages** : nettoyage programmé, surveillance en arrière-plan (icône près de l'horloge), dossiers à inclure ou exclure.

Les tâches longues continuent quand tu changes de page : leur progression reste visible dans le menu et dans la barre des tâches.

![Récupération](docs/recuperation.png)

## Sécurité avant tout

- **Rien ne part sans ton accord.** Les analyses ne modifient rien, et chaque suppression est confirmée.
- **La corbeille par défaut** pour les fichiers choisis par toi. La suppression définitive est toujours un choix explicite.
- **Les dossiers vitaux de Windows et des programmes sont protégés**, même quand une demande vient d'ailleurs.
- **Une sauvegarde avant chaque modification** du registre, du démarrage ou des tâches planifiées, dans `%AppData%\CleanPuter\Sauvegardes`.
- **Les applications ouvertes sont laissées tranquilles** : leurs caches ne sont pas touchés tant qu'elles tournent.
- **Mode administrateur seulement à la demande.** L'application démarre en utilisateur normal, et le bouton *Passer administrateur* débloque les fonctions qui l'exigent (récupération, fichiers système, points de restauration…).
- Aucune connexion réseau, sauf quand tu lances toi-même une recherche de mises à jour (winget ou Windows Update).

## Installation

1. Télécharge `CleanPuter.exe` dans les [Releases](../../releases).
2. Lance-le. C'est tout : .NET est inclus dans l'exe.

Windows 10 ou 11, 64 bits. L'exe n'est pas signé : au premier lancement, Windows SmartScreen peut afficher « Windows a protégé votre ordinateur ». Clique alors sur *Informations complémentaires*, puis *Exécuter quand même*.

## Compiler

Il faut le [SDK .NET 10](https://dotnet.microsoft.com/download). Aucune autre dépendance.

```powershell
dotnet run --project src      # lancer
dotnet run --project tests    # tests (dossier temporaire et clé de registre jetables)
dotnet publish src -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o publish
```

La dernière commande produit `publish\CleanPuter.exe`, environ 75 Mo, autonome.

## Branches et versions

- `main` est la branche stable. On y travaille par pull request depuis une branche (`feature/…`, `fix/…`).
- Chaque pull request et chaque push sur `main` lance [la compilation et les tests](.github/workflows/build.yml). L'exe produit reste téléchargeable 14 jours dans l'onglet *Actions*, sous le nom `CleanPuter-0.0.0-dev.N`.
- Pour publier une version, pose un tag sur un commit de `main` :

  ```powershell
  git tag v1.0.0
  git push origin v1.0.0
  ```

  Le workflow lance les tests, compile l'exe avec ce numéro de version et crée la release GitHub avec `CleanPuter.exe` et des notes générées. Un tag avec un suffixe, comme `v1.1.0-beta.1`, donne une pré-version. Un tag posé hors de `main` est refusé.

## Organisation du code

WPF (thème Fluent de Windows 11, clair ou sombre selon le système) et .NET 10, **sans aucun paquet NuGet**.

| Dossier | Contenu |
|---|---|
| `src/Core` | Le moteur, sans interface : analyse du disque, nettoyage, suggestions, doublons, registre, démarrage, applications, récupération NTFS, matériel, pilotes. |
| `src/Pages` | Un écran par fonction. Toutes héritent de `PageBase` (titre, actions, barre d'état, tâche de fond annulable, bouton Actualiser). |
| `src/Ui.cs`, `Styles.xaml` | Cadre commun des pages et styles des tableaux. |
| `tests` | Vérifications de bout en bout sur des fichiers et une image disque créés pour l'occasion. |

- Ajouter un nettoyage : une ligne dans `Cleaner.Build()`.
- Ajouter une suggestion : une règle dans `Suggester`.
- `CleanPuter.exe --clean` nettoie la sélection sans fenêtre (utilisé par le nettoyage programmé).

## Contribuer

Les issues et pull requests sont les bienvenues. Avant d'envoyer une modification, lance `dotnet run --project tests` : la sortie doit se terminer par `All good.`

## Licence

[MIT](LICENSE) : tu peux utiliser, modifier et redistribuer CleanPuter librement, y compris dans un projet commercial, en gardant la mention de licence.

## Avertissement

CleanPuter supprime des fichiers et modifie le registre quand tu le lui demandes. Toutes les précautions ci-dessus sont prises, mais il est fourni tel quel, sans garantie : garde des sauvegardes de ce qui compte. CleanPuter n'est affilié ni à WinDirStat, ni à CCleaner, Recuva ou Speccy, ni à leurs éditeurs.
