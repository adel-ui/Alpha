# Alpha

Assistant de frappe pour osu! lazer (Windows) : tu bouges la souris sur les cercles, Alpha clique au bon moment.

## Fonctionnement

### Mode automatique (avec [tosu](https://github.com/tosuapp/tosu))

Si tosu tourne (il lit l'état d'osu! lazer et le publie en local sur `127.0.0.1:24050`), Alpha passe tout seul
en mode automatique :

1. il attend qu'une partie commence et charge la map en cours, mods compris (HR, EZ, vitesse) ;
2. il suit le temps exact de la partie lu dans le jeu : pas de frappe de calage, pause, relance et
   passage de l'intro gérés ;
3. il corrige sa latence d'après les écarts mesurés par osu! ; la correction (`ClockOffsetMs`) est gardée
   dans `alpha.json` pour les parties suivantes.

En jeu : F8 = couper / remettre Alpha, Page préc. / Page suiv. = cliquer plus tôt / plus tard.

### Mode manuel (sans tosu)

1. Alpha lit la dernière map jouée dans la base de lazer (`%AppData%\osu`, ou le dossier de `storage.ini`).
2. Tu appuies sur Entrée pour l'armer, tu lances la map et tu frappes toi-même le premier objet
   (curseur dans le cercle) : Alpha cale son horloge sur cette frappe. Tant qu'Alpha n'a rien cliqué,
   une nouvelle frappe sur le premier objet refait le calage.

Dans les deux modes, Alpha frappe chaque objet quand ton curseur est dessus : cercles, sliders tenus
jusqu'au bout, spinners tenus pendant toute leur durée.

Les positions suivent la fenêtre d'osu! (taille, position, échelle Windows). Les clics ne partent que si osu! est au premier plan.

## Installation

```
powershell -ExecutionPolicy Bypass -File scripts\install.ps1 [-TosuDir <dossier de tosu.exe>] [-MigrateFrom <ancien dossier>]
```

Installe Alpha dans `%LocalAppData%\Alpha` (sans droits administrateur), avec un raccourci « Alpha » sur le
Bureau et dans le menu Démarrer. `-TosuDir` copie tosu à côté d'Alpha ; les réglages déjà présents sont gardés.

## Utilisation

### Application (`Alpha.exe`)

Un double-clic suffit : Alpha ouvre osu! (réglable), lance tosu en arrière-plan (fermé avec Alpha) et joue
partie après partie. Le bouton en bas du menu active ou coupe Alpha. L'application a cinq onglets :

- **Accueil** : l'état d'Alpha, la partie en cours (ou la dernière), osu! / tosu / Alpha, la tendance récente ;
- **Dashboard** : statistiques et courbe de toutes les parties gardées (`history.json`), écarts mesurés par osu!
  (écart moyen, unstable rate), liste des parties ;
- **Alpha** : marche / arrêt, sortie (clic gauche, Z ou X), latence apprise et sa remise à zéro ;
- **Rapport** : vérifie osu!, tosu, la bibliothèque de maps, les réglages, les logs et le moteur ; pour chaque
  problème, dit quoi faire (souvent réparable d'un clic). « Copier le rapport » met le tout en texte dans le
  presse-papiers, prêt à envoyer quand on demande de l'aide. Le journal en direct est en dessous ;
- **Réglages** : lancement d'osu!, chemin de tosu, dossier des logs.

Ouverte dans un navigateur, `Alpha.App/ui/index.html` s'affiche avec des données fictives (pratique pour
travailler sur l'interface).

L'interface est une page HTML (`Alpha.App/ui/index.html`, intégrée à l'exe avec sa police, `ui/fonts.css`)
affichée par WebView2, déjà présent dans Windows 10 et 11. `ALPHA_DEVTOOLS=1` active les outils de développement.

### Console (`Alpha.Cli.exe`)

```
Alpha.Cli.exe                 mode live, clic gauche
Alpha.Cli.exe --key Z         mode live, touche Z
Alpha.Cli.exe --mods HR,DT    avec mods (HR, EZ, DT, NC, HT, DC)
Alpha.Cli.exe --rate 1.3      vitesse personnalisée
Alpha.Cli.exe --simulation    vérifie la map avec un curseur parfait simulé
Alpha.Cli.exe --help          toutes les options
```

Mode manuel, pendant la partie : Page préc. = cliquer plus tôt, Page suiv. = plus tard, Échap = stop.

Réglages fins dans `alpha.json` à côté de l'exe (fenêtre de frappe, durée d'appui, décalage du playfield...).

## Compiler

```
dotnet test Alpha.sln
dotnet publish Alpha.App/Alpha.App.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true
dotnet publish Alpha.Cli/Alpha.Cli.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true
```

`scripts\install.ps1` fait ces deux publications puis installe.

Utilisation hors ligne uniquement : un outil d'aide à la frappe est interdit en partie classée.
