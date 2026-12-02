# LSPDFR Police Tablet

**La tablette de patrouille pour GTA V Legacy et LSPDFR.** Lance une intervention, suis ta position sur la carte de San Andreas et consulte la fiche de la personne contrôlée depuis le navigateur.

Panneau local pour piloter une session GTA V Legacy / LSPDFR depuis un navigateur sur le même réseau. Le serveur Node.js, les tuiles de carte et le secret du bridge restent sur le PC. Le plugin RAGE ne traite les commandes de jeu que dans un `GameFiber`.

| Vue | Adresse sur le réseau local |
| --- | --- |
| Terminal tablette | `http://ADRESSE-DU-PC:8787/tablet/index.html` |
| Terminal classique | `http://ADRESSE-DU-PC:8787/` |

Dans la vue tablette, Intervention réunit la carte active, le journal des réponses radio et les commandes classées par service. Le panneau reprend l’écusson local et la couleur du service quand LSPDFR signale une agence active. Le renfort K9 apparaît seulement pendant un contrôle routier LSPDFR. Le rouge signale le bouton d’urgence et l’état de poursuite.

La [présentation du projet](docs/presentation.md) contient le texte promotionnel et un scénario de démonstration à filmer en jeu. Projet communautaire indépendant consacré à GTA V Legacy et LSPDFR.

## État de cette première version

- **Dispatch** utilise les API de LSPDFR et d’Ultimate Backup quand l’adaptateur LSPDFR y a accès. Les Code 2/3, le SWAT et l’appui aérien choisissent le type de réponse selon la présence d’une poursuite. Dans Ultimate Backup `1.8.7.1`, l’appui aérien passe par l’unité `AirUnit` de LSPDFR. Le Panic Button envoie la demande dès l’appui.
- **Interventions** affiche les callouts enregistrés pendant la prise de service, avec recherche et filtre par pack. La demande utilise `Functions.StartCallout` et suit le flux radio de LSPDFR. Le registre est lu uniquement sur l’assembly LSPDFR vérifié localement. Après une mise à jour de LSPDFR, la liste reste indisponible jusqu’à vérification du nouveau registre.
- **Contrôle** ouvre les dossiers de patrouille par défaut. Recherche une personne par nom ou prénom, ou retrouve un véhicule par sa plaque. Les relevés du pont LSPDFR restent consultables après actualisation dans le même navigateur, même hors service. Lorsqu’un individu contrôlé est à portée, la tablette affiche sa fiche et les actions adaptées. Le bouton **Dossiers** reste disponible pendant le contrôle. Le registre couvre les relevés de la tablette. Les dossiers judiciaires de CompuLite restent dans CompuLite.
- **Carte** remplit l’écran de la tablette sous les onglets et s’ouvre sur le joueur. Les commissariats et autres sites viennent des fichiers de stations LSPDFR de base et personnalisés. Touchez la carte ou choisissez une station pour placer un waypoint. Le tracé violet suit les points fournis par le GPS de GTA V lorsqu’un itinéraire est disponible.
- **Garage** regroupe les loadouts de base et personnalisés de LSPDFR avec les véhicules des DLC indexés. Les unités se filtrent dans leur agence, et les packs ont leur propre filtre. La recherche accepte un nom, et un spawn ID exact se recherche dans toute la flotte. Pour un ID absent de l’index, **Essayer ce spawn ID** demande au pont de vérifier le modèle dans les ressources chargées de GTA V.
- **Live Map** : le panneau accepte deux fonds. La carte native, assemblée depuis les six textures `minimap_sea`, reste conservée localement comme repli (2048 × 3072, zoom 0–3). Le plan routier haute résolution peut être importé depuis `gtadb.org` en local (zoom 0–5, source jusqu’à 1 pixel par mètre), avec attribution CC BY 4.0 et révision épinglée. Les coordonnées de cette pyramide utilisent le repère du monde GTA centré sur (0, 0); l’alignement de la position du joueur doit encore être confirmé dans une session de jeu.
- **Visuels à vérifier** réunit les écussons et photos proposés, leurs sources et les visuels encore manquants. Valide ou écarte chaque proposition, ou importe une image depuis le navigateur. Les décisions et fichiers restent sur le PC hôte.
- Les commandes Stop The Ped et CompuLite utilisent la touche configurée dans leur fichier INI, uniquement comme repli lorsque leurs API publiques n’exposent pas de méthode d’ouverture. Le jeu doit être au premier plan; pour CompuLite, GTA doit aussi reconnaître le véhicule occupé comme véhicule de police. Le pont indique que la touche a été transmise, sans prétendre avoir vérifié l’ouverture du menu.

Le catalogue tient compte de `dlclist.xml`. Un pack présent sur le disque mais absent de cette liste peut rester visible, avec son bouton de spawn désactivé.

## Versions et plugins détectés

| Composant | Version locale | Conséquence pour le pont |
| --- | --- | --- |
| GTA V Legacy | `1.0.3889.0` | Chemin Epic sur `D:` |
| RAGE Plugin Hook installé | `1.131.1424.17745` | Runtime cible détecté |
| LSPDFR | `0.4.9` | API détectée à l’exécution si elle est accessible au bridge |
| Archive SDK RPH disponible | `RAGEPluginHook_1_130_1406_17682.zip` | Le SDK inclus porte la version `1.124.1393.17586`. Le chargement du bridge et la remontée des coordonnées ont été vérifiés avec le runtime 1.131. |
| Ultimate Backup | `1.8.7.1` | Métadonnées vérifiées dans la DLL installée : Code 2/3, K9, SWAT, panic et détection des agents; pas de méthode d’appui aérien dans cette version |
| Stop The Ped | `4.9.5.4` | Ouverture par touche INI, car aucune méthode publique de menu n’a été trouvée |
| CompuLite | `1.5.2.8` | Ouverture par touche INI; le plugin exige un véhicule de police |

Les packs présents dans `plugins/LSPDFR` au dernier inventaire comprennent `686Callouts`, `AttemptedCrimeCallouts`, `CampusCallouts`, `MCCallouts`, `RiskierTrafficStops`, `Section136Callouts`, `SimpleCallouts`, `SuperCallouts`, `VarietyCallouts` et `YobbinCallouts`. La liste web dépend des interventions que LSPDFR enregistre effectivement à la prise de service.

## Démarrer le serveur web

Prérequis : Windows, Node.js 20.9 ou plus récent, et le dossier de projet complet.

```powershell
Set-ExecutionPolicy -Scope Process Bypass
.\start.ps1
```

Le script installe les dépendances npm et prépare la carte native si nécessaire lorsque OpenIV n’édite aucune archive. Il affiche ensuite les adresses du PC sur le réseau local et détecte une instance du terminal déjà en cours.

Sur Android, ouvre `http://ADRESSE-DU-PC:8787` depuis le même réseau. Le panneau s’ouvre directement et les commandes deviennent disponibles dès que le bridge envoie des données. Si Windows bloque la connexion, autorise Node.js sur le réseau privé depuis l’invite Windows.

Le panneau accepte les appareils du réseau privé qui peuvent joindre le port 8787. Les commandes du navigateur et le WebSocket sont limités à la même origine. Le bridge utilise son propre secret et écoute sur `127.0.0.1:8788`. Utilise le terminal sur un réseau de confiance.

Pour préparer les tuiles routières haute résolution sans changer le fond actuellement actif (connexion Internet requise pendant l’import) :

```powershell
.\tools\install-community-map.ps1 -StageOnly
```

Le script fait un checkout Git sparse de `gtadb.org` à une révision épinglée et copie les JPG et la licence dans `%LOCALAPPDATA%\LSPDFRMobileCommand\data`. Avec `-StageOnly`, les métadonnées sont préparées dans `map\community-map.json`; le serveur continue d’utiliser le fond actif. Pour activer les tuiles, arrête le terminal puis relance le script sans `-StageOnly`, et redémarre le terminal. Les tuiles restent locales à l’exécution. Le fond natif est conservé sous `map-tiles\game` et son index sous `map\native-map.json`.

Configuration locale : `%LOCALAPPDATA%\LSPDFRMobileCommand\config.json`. Le chemin du jeu par défaut est `D:\Jeux\Epic Games\GTAV`; change `gamePath` dans cette configuration si besoin, puis redémarre le terminal.

## Vérifier une installation reconstruite

Après l’ajout ou la mise à jour de mods, tu peux relancer le prédiagnostic avant un build :

```powershell
.\tools\preflight.ps1
```

Le rapport lit les versions des exécutables et plugins, énumère les DLL présentes sous `plugins\LSPDFR`, puis indique si le pont et la carte existent localement. Il ne parcourt pas les archives RPF, n’écrit pas dans GTA V et ne lance pas le jeu. Pour une autre installation, passe `-GameRoot 'X:\chemin\GTAV'`.

## Construire les composants

La génération de la carte native lit les archives du jeu et n’écrit que sous `%LOCALAPPDATA%\LSPDFRMobileCommand\data` :

```powershell
npm ci
npm run map:game
```

Le catalogue RPF se rafraîchit avec le bouton **Actualiser** de Garage, uniquement lorsque le contrôle confirme qu’OpenIV n’édite aucune archive. Le scan réunit les paquets DLC de `update\x64\dlcpacks` et `mods\update\x64\dlcpacks`; pour un même chemin d’archive, la copie de `mods` est prioritaire. Les métadonnées sont extraites temporairement dans le dossier local de l’application puis supprimées; l’inventaire synthétique est conservé dans `data\dlc-inventory.json`.

Pour mettre en cache les photos proposées, lance `npm run garage-photos`. Le script lit les références vérifiées dans `data/garage-sources.json` et télécharge uniquement les fichiers absents. La galerie utilise les photos approuvées ou importées. Les images et décisions sont conservées sous `%LOCALAPPDATA%\LSPDFRMobileCommand\data`.

Les agences du Garage affichent l’écusson validé lorsqu’il existe. La tablette présente l’écusson du LSPD hors service et celui de l’agence active à la prise de service, lorsqu’il est disponible. Les pictogrammes de l’interface proviennent de [Material Design Icons](https://pictogrammers.com/library/mdi/) et sont servis localement.

Pour compiler le pont avec les références locales détectées :

```powershell
.\bridge\build.ps1 -GameRoot 'D:\Jeux\Epic Games\GTAV'
```

Le build écrit les DLL dans `build\out` et les laisse dans le projet.

| Fichier | Destination dans GTA V | Rôle |
| --- | --- | --- |
| `LSPDFRMobileCommandBridge.dll` | `Plugins` | Position, véhicule et commandes GTA dans RPH, même hors service |
| `LSPDFRMobileCommandLspdfr.dll` | `Plugins\LSPDFR` | Accès à l’agence, aux poursuites et aux renforts dans l’environnement LSPDFR |
| `LSPDFRMobileCommandLogic.dll` | Cache local du terminal, via `publish-dev.ps1` | Module remplaçable pendant le développement |

## Charger le pont dans une session de jeu

Sur cette installation, `startup.rphs` charge déjà les plugins RPH au lancement. Lance GTA comme d’habitude avec RAGE Plugin Hook, puis prends ton service au commissariat et choisis ton agence. LSPDFR charge son adaptateur à la première prise de service. Quand tu quittes les menus et reprends le contrôle, Dispatch s’active et le terminal affiche ton agence. L’adaptateur suspend la liaison en fin de service et la reprend à la patrouille suivante. Le serveur utilise le bridge RPH tant que l’adaptateur ne transmet pas de données.

Dans **Intervention**, le bouton **Prendre son service · Force Duty** envoie la commande `ForceDuty` de LSPDFR via la console RAGE Plugin Hook. GTA V doit être au premier plan, en jeu, avec la console fermée avant la demande. Le pont utilise la touche de console configurée dans `RagePluginHook.ini`. Le terminal affiche **En service** lorsque LSPDFR confirme la prise de service.

Après remplacement de la DLL de l’adaptateur, une partie déjà ouverte peut conserver l’ancienne version en mémoire. Le prochain lancement normal de LSPDFR chargera la nouvelle à la prise de service. Pour l’appliquer dans la partie actuelle, il faut recharger LSPDFR une seule fois, hors intervention, puis reprendre le service au commissariat.

## Développer pendant une partie

Une fois l’adaptateur actuel chargé, modifie la logique des commandes ou des données de jeu puis publie le module depuis la racine du projet.

```powershell
.\bridge\publish-dev.ps1
```

Le script compile et publie le module dans `%LOCALAPPDATA%\LSPDFRMobileCommand\dev`. Le bridge lit le fichier depuis son worker et valide le nouveau module sur la fibre de jeu, pendant une patrouille. La révision active apparaît dans `game.developmentRevision` sur `/api/status` et dans `bridge.log`. Si la validation échoue, le bridge garde la version précédente. Pour revenir à la logique intégrée, lance `.\bridge\publish-dev.ps1 -UseEmbedded`.

Le module remplaçable couvre les commandes C# et la lecture du jeu. Le chargement initial, le cycle de prise de service et le transport HTTP restent dans l’adaptateur. Leur modification nécessite de recharger celui-ci. .NET Framework garde les assemblies en mémoire jusqu’au déchargement du domaine LSPDFR. Le bridge limite donc le développement à 24 chargements de module par session. Les modifications HTML, CSS et JavaScript demandent seulement d’actualiser le navigateur. Les modifications de `server.js` demandent de relancer uniquement le serveur web.

## Limites d’intégration

- Stop The Ped et CompuLite n’ont pas fourni de méthode publique d’ouverture utilisable dans les versions détectées; leur repli est le raccourci défini dans leur INI. Le statut de réussite confirme l’envoi de la touche, pas l’ouverture de leur interface.
- Les renforts K9 passent par l’API d’Ultimate Backup, faute d’un type K9 natif dans l’API LSPDFR détectée.
- Les positions affichées sont limitées aux entités réellement accessibles via LSPDFR et Ultimate Backup. Les renforts Ultimate Backup sont trouvés avec son prédicat `isUltimateBackupCop` sur les peds présents dans le monde; les unités non spawnées et les cibles de callouts tiers sans getter de position restent indisponibles. Aucun faux marqueur n'est créé.
- Les sources des photos des packs sont indiquées dans le registre des visuels. Un véhicule sans photo reste disponible dans la recherche et le catalogue.

## Outils et sources

- [RAGE CLI](https://github.com/VIRUXE/rage-cli), outil local d’extraction sous licence Unlicense; sa licence est dans `tools/third-party/RAGE-CLI-LICENSE`. Son exécutable est vérifié contre la somme SHA-256 publiée par le projet.
- `npm run emblems` extrait les écussons GTA vérifiés dans `%LOCALAPPDATA%\LSPDFRMobileCommand\data\emblems`; les images restent hors du dossier du jeu.
- [Leaflet](https://leafletjs.com/) pour la carte interactive.
- Le terminal utilise les pixels des ressources cartographiques de l’installation GTA V locale; il ne copie ni ne réhéberge les tuiles de gta-5-map.com.

## Logs et données

- Serveur : `%LOCALAPPDATA%\LSPDFRMobileCommand\data\logs\terminal.log`
- Pont RPH : `%LOCALAPPDATA%\LSPDFRMobileCommand\data\logs\bridge.log`
- Inventaire, captures et carte : `%LOCALAPPDATA%\LSPDFRMobileCommand\data`

Les scripts de génération et de build ne modifient pas le dossier GTA V. Aucun fichier du jeu n’est supprimé, déplacé ou remplacé.

Le plan routier communautaire vient du dépôt [rolux/gtadb.org](https://github.com/rolux/gtadb.org), qui autorise la réutilisation de ses tuiles selon CC BY 4.0; la licence récupérée est conservée dans `%LOCALAPPDATA%\LSPDFRMobileCommand\data\GTADB-LICENSE-DATA`. Attribution affichée : gtadb.org et ses contributeurs. Le site `gta-5-map.com` n’est pas aspiré ni consulté comme serveur de tuiles.
