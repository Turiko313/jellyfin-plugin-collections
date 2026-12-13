# Collections sans doublons

Extension d’administration Jellyfin 12.4.0, .NET 10. Les analyses et les sauvegardes restent sur le serveur. Aucun compte externe ni clé API supplémentaire.

## Installation dans Jellyfin Web

1. Avec un compte administrateur, ouvrir **Tableau de bord → Extensions → Gérer les dépôts → Nouveau dépôt**.
2. Ajouter un dépôt nommé **Collections sans doublons** en renseignant cette URL.

~~~text
https://raw.githubusercontent.com/Turiko313/jellyfin-plugin-collections/main/manifest.json
~~~

3. Cliquer sur **Ajouter** et revenir dans **Extensions**. Si le filtre **Installé** est actif, afficher toutes les extensions. Sélectionner **Collections sans doublons**, puis **Installer** et confirmer.
4. Redémarrer Jellyfin lorsque les lectures en cours sont terminées. Actualiser la page du navigateur.

## Utilisation

1. Dans le tableau de bord de Jellyfin Web, ouvrir **Collections sans doublons** dans le menu latéral. La première analyse ne modifie rien.
2. Examiner les paires par identifiant de collection TMDb. **Identiques** signifie que les deux fiches référencent les mêmes films. **Inclusion** indique qu’une fiche contient déjà tous les films de l’autre. **Fusion** signale des films propres à chaque fiche.
3. Choisir la fiche à conserver en tenant compte des images, du nom et des personnalisations. Les films soulignés ne figurent que sur une des fiches. Vérifier le récapitulatif de la sélection.
4. Avant la première fusion, conserver une sauvegarde complète de Jellyfin. Éviter les analyses simultanées. **Sauvegarder et fusionner** copie les deux dossiers, vérifie les copies, ajoute les liens manquants et contrôle le XML et l’index avant de déplacer le dossier redondant hors des collections. Les fichiers vidéo restent en place.
5. Pour annuler, ouvrir **Sauvegardes et restauration**. La restauration vérifie les membres, remet la fiche archivée et retire de la fiche conservée uniquement les liens ajoutés. Vérifier ensuite les deux fiches. Si la situation a changé, ne pas forcer une deuxième opération.

Les sauvegardes se trouvent dans le sous-dossier collections-audit du dossier de données de Jellyfin. Chaque fusion contient deux copies de dossiers, un journal operation.json et, tant que la fiche reste archivée, le dossier archive. Les sauvegardes ne sont pas purgées automatiquement. Une opération interrompue peut apparaître « En cours ». Vérifier les fiches et tenter une restauration depuis la page. Pour un rétablissement intégral des favoris, droits ou données utilisateur, employer la sauvegarde complète. Jellyfin peut réécrire certaines métadonnées pendant la réindexation.

## Sélection quotidienne et validation groupée

La tâche **Préparer les fusions de collections**, programmée à 6 h par défaut (heure du serveur), conserve une date et des empreintes de paires dans collections-audit/selection.json. Elle ne modifie aucune collection. Le tableau de bord recalcule la sélection à chaque ouverture et signale les propositions de la dernière préparation qui restent valides.

Une paire identique ou une inclusion est présélectionnée lorsque le nom, les images, les métadonnées et l’ordre relatif des films concordent. La fiche la plus complète est proposée, puis la plus ancienne à égalité. Les fiches restaurées, les différences de contenu ou de présentation et les opérations interrompues restent à examiner. Cocher une paire puis choisir **Conserver la fiche 1** ou **Conserver la fiche 2**. Cliquer directement sur la fiche la sélectionne aussi. Les films suivent l’ordre du XML enregistré. Tant qu’une paire cochée attend un choix, la validation groupée reste bloquée. Il est possible de la décocher. Les choix en cours sont réinitialisés à chaque nouvelle analyse.

Les filtres apparaissent uniquement si plusieurs catégories existent. Un deuxième clic enlève le filtre actif. La validation reste disponible depuis chaque filtre et s’applique à toutes les paires du récapitulatif. Vérifier la liste avant de cliquer sur **Sauvegarder et fusionner**. Ce bouton vaut validation et lance le traitement immédiatement. Une sélection modifiée ou répétée est refusée avant la première opération. Les fusions se déroulent ensuite une par une avec sauvegarde et vérification. Si une opération échoue, le lot s’arrête. Les opérations déjà terminées restent restaurables individuellement. Les fichiers vidéo ne sont pas déplacés. Garder une sauvegarde complète pour les données personnelles et les favoris.
 Si de nouvelles paires apparaissent, vérifier l’ajout automatique aux collections dans les bibliothèques et les autres extensions de regroupement.

## Retirer des collections vides

Ouvrir **Collections vides ou sans membres visibles**. Cocher les fiches souhaitées ou **Sélectionner toutes les collections vides disponibles**, puis cliquer sur **Sauvegarder et supprimer les vides cochées** et **Confirmer le retrait**. Aucune case de cette section n’est précochée. Les fusions et le retrait des vides sont deux opérations indépendantes.

La vérification porte sur les liens et enfants de la collection dans Jellyfin, le verrouillage, les fichiers et le contenu du XML. Un lien non résolu reste un lien. Une fiche modifiée ou indisponible pendant le contrôle bloque le lot. Les dossiers sont copiés puis archivés hors de la bibliothèque avant une réindexation commune. Pour annuler, restaurer chaque fiche depuis **Sauvegardes et restauration**. Les dossiers sauvegardés sont conservés localement. Un retrait ne supprime aucun fichier vidéo.

## Limites

Les groupes de plus de deux fiches, fiches verrouillées, dossiers non standards, liens manquants, collections mixtes et dossiers contenant des fichiers autres que le XML et des images prises en charge sont exclus des fusions. Les fiches sans membres visibles ne sont jamais retirées automatiquement. L’identifiant TMDb doit être commun et cohérent. Une ressemblance de nom ou de pochette ne suffit pas. Les dossiers de collections doivent être accessibles en écriture au service et résider sur le même système de fichiers que les sauvegardes.

## Construction locale et retrait

Exécuter package.ps1 avec PowerShell et le SDK .NET 10 ou ultérieur. Ce script produit l’archive et actualise manifest.json. Le manifeste doit correspondre exactement à l’archive de la version GitHub. Pour désinstaller, arrêter Jellyfin, retirer uniquement ce dossier de plugin puis redémarrer. Les fusions déjà réalisées et les sauvegardes persistent.

## Tests

tests/dashboard.py utilise Playwright et Chrome avec des fiches fictives. tests/fixture.py s’exécute uniquement dans un réseau Docker de test isolé avec un serveur vierge nommé jf-collections-lab et trois vidéos fictives dans /samples. Il crée des utilisateurs de test et des collections, puis contrôle les accès et les cycles de fusion / restauration avec les arguments permissions merge matrix batch empty. Ne jamais diriger cette fixture vers une installation réelle.
