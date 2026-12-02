# Installation et guide technique

[Retour au README](../README.fr.md) · [English](installation.md)

## Prérequis

Windows, GTA V Legacy sur PC, RAGE Plugin Hook, LSPDFR, Node.js 20.9 minimum et le dossier complet du projet. Les références locales des plugins sont nécessaires à la compilation du pont. Ultimate Backup, Stop The Ped et CompuLite sont des intégrations facultatives.

## Démarrer le serveur web

Dans PowerShell, depuis la racine du projet :

```powershell
Set-ExecutionPolicy -Scope Process Bypass
.\start.ps1
```

Le script installe les dépendances npm et prépare la carte native si nécessaire, lorsqu'OpenIV n'édite pas d'archive. Il affiche les adresses locales et détecte une instance déjà démarrée. Le chemin GTA initial de développement est `D:\Jeux\Epic Games\GTAV` ; adaptez `gamePath` dans `%LOCALAPPDATA%\LSPDFRMobileCommand\config.json`, puis redémarrez.

Vérifier l'installation sans modifier les fichiers GTA :

```powershell
.\tools\preflight.ps1 -GameRoot 'X:\Chemin\Vers\GTAV'
```

## Compiler et installer le pont

```powershell
.\bridge\build.ps1 -GameRoot 'X:\Chemin\Vers\GTAV'
```

Remplacez le chemin par celui de votre installation. Les fichiers compilés sont dans `build\out`.

| Fichier | Destination | Rôle |
| --- | --- | --- |
| `LSPDFRMobileCommandBridge.dll` | `Plugins` | Pont RPH, données et commandes GTA |
| `LSPDFRMobileCommandLspdfr.dll` | `Plugins\LSPDFR` | Adaptateur LSPDFR : agence, poursuites, renforts |
| `LSPDFRMobileCommandLogic.dll` | Cache local via `bridge/publish-dev.ps1` | Logique remplaçable pendant le développement |

Lancez GTA via RAGE Plugin Hook et vérifiez que le pont RPH est chargé. Sur l'installation initiale, `startup.rphs` charge déjà les plugins RPH. Prenez votre service au commissariat, puis revenez en jeu : LSPDFR charge son adaptateur à la première prise de service. Après remplacement d'une DLL, redémarrez la session ou rechargez LSPDFR hors intervention. Le bouton Force Duty utilise le raccourci de console configuré dans `RagePluginHook.ini` : GTA doit être au premier plan, en jeu, console initialement fermée.

Sur le même réseau privé, ouvrez `http://IP-DU-PC:8787/tablet/index.html` ou `http://IP-DU-PC:8787/` pour le terminal classique.

## Dépannage

| Problème | Vérification |
| --- | --- |
| Impossible de se connecter | Même réseau privé, bonne adresse IP du PC (pas `127.0.0.1` sur la tablette), pare-feu Windows et port 8787. |
| Commandes indisponibles | Pont RPH chargé, prise de service LSPDFR lorsque requise, journaux du pont et du serveur. |
| Liste des callouts vide après mise à jour | Le registre est limité à l'assembly LSPDFR vérifié localement et doit être revérifié. |
| Stop The Ped / CompuLite ne s'ouvre pas | GTA au premier plan, touche INI correcte ; véhicule reconnu comme véhicule de police pour CompuLite. |
| Véhicule DLC indisponible | Vérifier `dlclist.xml` : un pack présent mais non chargé peut rester visible avec spawn désactivé. |
| Trajet GPS absent | GTA doit fournir les points du trajet ; certaines cibles de callouts ne sont pas accessibles. |

Journaux : `%LOCALAPPDATA%\LSPDFRMobileCommand\data\logs\terminal.log` et `bridge.log` dans le même dossier. Configuration : `%LOCALAPPDATA%\LSPDFRMobileCommand\config.json`. Carte, inventaire et visuels : `%LOCALAPPDATA%\LSPDFRMobileCommand\data`.

## Limites d'intégration

Versions de référence : voir le [README](../README.fr.md#compatibilité). Le SDK disponible initialement était `RAGEPluginHook_1_130_1406_17682.zip`, contenant le SDK 1.124.1393.17586 ; chargement du pont et remontée des coordonnées vérifiés avec le runtime RPH 1.131. Ce n'est pas une certification générale.

- Ultimate Backup 1.8.7.1 expose Code 2/3, K9, SWAT, panic et détection des agents. Appui aérien par AirUnit LSPDFR ; K9 par Ultimate Backup.
- Les callouts utilisent `Functions.StartCallout` et le registre vérifié en service ; la liste dépend de l'enregistrement réel des packs.
- Les dossiers de patrouille restent dans le navigateur ; aucune synchronisation des dossiers judiciaires de CompuLite n'est annoncée.
- Aucun faux marqueur : seules les positions disponibles sont affichées. Les unités Ultimate Backup sont détectées parmi les peds présents via `isUltimateBackupCop`.
- Stop The Ped et CompuLite utilisent les touches configurées en repli ; une transmission réussie ne confirme pas l'ouverture du menu.
- Carte native : six textures locales `minimap_sea`, 2048 × 3072, zoom 0–3. Carte communautaire : zoom 0–5, jusqu'à un pixel par mètre ; alignement joueur à confirmer en jeu.

## Carte et garage

```powershell
npm ci
npm run map:game
```

Préparer la carte communautaire (Internet nécessaire pendant l'import) :

```powershell
.\tools\install-community-map.ps1 -StageOnly
```

Le script récupère la révision gtadb.org épinglée et copie tuiles JPG et licence dans les données locales. Avec `-StageOnly`, la configuration `map\community-map.json` est préparée sans changer le fond. Pour activer le fond, arrêtez le terminal, relancez le script sans cette option, puis redémarrez. Fond natif conservé sous `map-tiles\game` et `map\native-map.json`.

Actualisez le garage uniquement lorsqu'OpenIV n'édite pas d'archive. Le scan inspecte `update\x64\dlcpacks` et `mods\update\x64\dlcpacks` ; les copies modifiées sont prioritaires. Métadonnées temporaires supprimées ; inventaire synthétique dans `data\dlc-inventory.json`.

```powershell
npm run garage-photos
npm run emblems
```

Les photos sont issues des références de `data/garage-sources.json` ; les photos peuvent être approuvées ou importées localement. Les écussons officiels sont fournis dans `data/garage-emblems/` et maintenus dans Git par le développeur. Aucun import de logo n'est demandé aux joueurs. Les anciens imports restent lisibles si aucun écusson fourni ne correspond. Un modèle sans photo reste recherchable. Respectez les droits de redistribution des assets GTA et tiers.

## Développement en jeu

```powershell
.\bridge\publish-dev.ps1
```

Publie la logique remplaçable dans `%LOCALAPPDATA%\LSPDFRMobileCommand\dev`. La validation se fait sur la fibre de jeu ; en cas d'échec la version précédente reste active. Révision : `game.developmentRevision` sur `/api/status` et `bridge.log`. Retour à la logique intégrée avec `-UseEmbedded`. Limite de 24 chargements par session (.NET Framework conserve les assemblies). Modifications du transport, du démarrage ou du cycle de service : recharger l'adaptateur ; HTML/CSS/JS : rafraîchir le navigateur ; `server.js` : relancer le serveur.

## Réseau et données

Le serveur Node héberge encore l'interface et les routes publiques sur le port 8787. Les plugins RPH et LSPDFR exposent désormais leur pont C# uniquement sur `127.0.0.1:8788` et `127.0.0.1:8789`; aucun port du pont n'est accessible au réseau local. Le serveur transfère les commandes au plugin connecté et retire les anciens secrets de pont de la configuration. Les requêtes depuis la tablette restent limitées au réseau privé et à la même origine ; aucun code d'appairage n'est utilisé.

Cette étape remplace le transport du pont de jeu. Elle ne retire pas encore Node de l'installation : le serveur web public, l'API, le WebSocket, le scan de catalogue et le traitement des images restent à porter et à valider en C# avant la suppression du runtime Node.

N'expose aucun port sur Internet et n'utilise que des réseaux de confiance. Cartes, visuels et journaux restent sur le PC hôte ; les relevés locaux restent dans le navigateur. Masque les informations privées avant de partager un journal.

## Crédits et ressources

[RAGE CLI](https://github.com/VIRUXE/rage-cli), Unlicense (licence `tools/third-party/RAGE-CLI-LICENSE`), binaire vérifié par SHA-256 ; [Leaflet](https://leafletjs.com/) ; [Material Design Icons](https://pictogrammers.com/library/mdi/) ; [gtadb.org](https://github.com/rolux/gtadb.org) et contributeurs, CC BY 4.0 (licence importée `GTADB-LICENSE-DATA`). Le fond natif provient de l'installation GTA locale, sans réhébergement de gta-5-map.com. Les sources des photos sont indiquées dans le registre des visuels. Les scripts de génération et de compilation ne suppriment, ne déplacent ni ne remplacent les fichiers GTA V ; la pose des DLL compilées est une étape manuelle séparée.
