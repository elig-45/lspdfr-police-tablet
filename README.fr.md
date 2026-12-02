<div align="center">
  <img src="docs/branding/banner.svg" alt="LSPDFR Police Tablet — Votre deuxième écran de patrouille" width="100%" />

  <h1>LSPDFR Police Tablet</h1>
  <p><strong>Transformez votre tablette en terminal de patrouille LSPDFR.</strong></p>
  <p>Demandez des renforts, suivez votre GPS, choisissez vos interventions, consultez vos relevés et sélectionnez votre véhicule depuis un navigateur connecté au jeu.</p>
  <p>
    <img alt="Version en développement" src="https://img.shields.io/badge/statut-en%20d%C3%A9veloppement-3778B6?style=flat-square" />
    <img alt="GTA V Legacy" src="https://img.shields.io/badge/GTA%20V-Legacy-202B3C?style=flat-square" />
    <img alt="LSPDFR" src="https://img.shields.io/badge/LSPDFR-0.4.9-202B3C?style=flat-square" />
    <a href="README.md"><img alt="Read in English" src="https://img.shields.io/badge/EN-English-3778B6?style=flat-square" /></a>
  </p>
  <p><a href="#démarrage-rapide">Démarrage</a> · <a href="README.md">English</a> · <a href="#fonctionnalités">Fonctionnalités</a> · <a href="#compatibilité">Compatibilité</a> · <a href="https://github.com/elig-45/lspdfr-police-tablet/issues">Retours</a></p>
</div>

> **Version de développement.** Le dépôt contient les sources et outils de compilation ; aucune release publique prête à installer n'a encore été publiée. Les fonctionnalités décrites sont présentes dans le projet, sans garantie de compatibilité avec toutes les configurations.

## Pourquoi une tablette de police ?

Gardez GTA sur votre écran principal et déportez les commandes de patrouille sur un second écran. Police Tablet réunit le dispatch, les interventions, la carte en direct, les contrôles et le garage dans une interface web. Utilisez une tablette ou un autre appareil sur le même réseau local de confiance que votre PC de jeu.

- **Moins de menus en jeu :** les commandes courantes restent accessibles.
- **Connexion au jeu :** un pont RAGE Plugin Hook transmet les données et exécute les commandes prises en charge.
- **Adapté à votre installation :** agences, callouts, commissariats et véhicules détectés localement.

<!-- SCREENSHOT_GALLERY: Ajouter les captures réelles selon docs/screenshots/README.md. -->

## Fonctionnalités

| Module | Ce que vous pouvez faire |
| --- | --- |
| **Dispatch** | Demander des renforts Code 2/3, un appui tactique, aérien ou d'urgence. Réponse adaptée à la poursuite selon les API disponibles ; K9 en contrôle éligible. |
| **Interventions** | Rechercher et filtrer les callouts enregistrés par pack et les demander via LSPDFR. |
| **Contrôles & dossiers** | Consulter la fiche de la personne contrôlée, rechercher par nom ou plaque et retrouver les relevés conservés dans le navigateur. |
| **Carte GPS** | Suivre sa position, afficher les commissariats, placer un waypoint et voir l'itinéraire GTA lorsqu'il est disponible. Fond natif ou routier communautaire local. |
| **Garage** | Parcourir les véhicules par agence et pack DLC, rechercher les identifiants de spawn, consulter les visuels et faire apparaître un modèle d’un seul toucher. Un délai anti-spam est réglable dans `Plugins/.env`. |
| **Service** | Afficher l'agence active, utiliser Force Duty et adapter les commandes aux états de jeu pris en charge. |
| **Raccourcis plugins** | Accéder à Stop The Ped et CompuLite via les touches configurées, faute d'API publique d'ouverture adaptée. |
| **Bibliothèque de visuels** | Écussons d'agence fournis avec le projet ; vérification et import des photos de véhicules sur le PC hôte. |

Certaines commandes dépendent des versions des plugins et de l'état du jeu. Consultez les [limites d'intégration](docs/installation.fr.md#limites-dintégration).

## Démarrage rapide

### 1. Préparer le PC hôte

Pour jouer : Windows, GTA V **Legacy**, RAGE Plugin Hook et LSPDFR. Le serveur HTTP/WebSocket de la tablette est intégré au plugin RPH : aucun processus Node, commande de serveur ou runtime séparé n'est nécessaire pendant le jeu. Node.js sert uniquement aux outils développeur de génération facultative des cartes et visuels.

### 2. Compiler et installer le pont

Pour compiler les sources, suivez le [guide d'installation](docs/installation.fr.md#compiler-et-installer-le-pont) avec vos références locales RPH/LSPDFR. Le dépôt de développement ne contient pas encore de version binaire prête à installer. Le plugin RPH compilé démarre le site local sur le port 8787 ; l'adaptateur LSPDFR transmet les données propres au service en boucle locale.

### 3. Connecter le deuxième écran

Lancez GTA V via RAGE Plugin Hook avec le plugin de la tablette chargé, puis ouvrez sur la tablette (même réseau local) :

```text
http://IP-DU-PC:8787/tablet/index.html
```

Remplacez `IP-DU-PC` par l'adresse locale de votre PC. L'interface classique est disponible à `http://IP-DU-PC:8787/`. Les commandes s'activent lorsque le pont transmet les données du jeu. Si le pare-feu Windows le demande, autorisez RAGE Plugin Hook sur les réseaux **privés uniquement**.

[Guide d'installation et dépannage →](docs/installation.fr.md)

## Compatibilité

Configuration de développement de référence, non certification de toutes les installations :

| Composant | Version de référence |
| --- | --- |
| GTA V | Legacy 1.0.3889.0 |
| RAGE Plugin Hook | 1.131.1424.17745 |
| LSPDFR | 0.4.9 |
| Ultimate Backup | 1.8.7.1 (intégration facultative) |
| Stop The Ped | 4.9.5.4 (raccourci facultatif) |
| CompuLite | 1.5.2.8 (raccourci facultatif) |

GTA V Enhanced et les autres configurations ne sont pas certifiés. Utilisez un réseau de confiance et n'exposez pas les ports du terminal sur Internet.

## Participer au projet

[Signaler un problème](https://github.com/elig-45/lspdfr-police-tablet/issues/new) en indiquant vos versions, le module concerné, les étapes de reproduction et les journaux pertinents (sans données privées). Les suggestions et retours de patrouille sont bienvenus. Si le projet vous plaît, pensez à ajouter une étoile au dépôt et à le partager une fois public.

## Crédits

Projet communautaire indépendant, sans affiliation avec Rockstar Games, RAGE Plugin Hook, LSPDFR ou les auteurs des plugins tiers. Sources, crédits et détails techniques : [guide technique](docs/installation.fr.md#crédits-et-ressources).
