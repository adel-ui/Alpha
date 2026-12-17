# Alpha

Assistant de frappe pour osu! lazer (Windows) : tu bouges la souris sur les cercles, Alpha clique au bon moment.

## Fonctionnement

1. Alpha lit la dernière map jouée dans la base de lazer (`%AppData%\osu`, ou le dossier de `storage.ini`).
2. Tu appuies sur Entrée pour l'armer, tu lances la map et tu frappes toi-même le premier objet :
   Alpha cale son horloge sur cette frappe.
3. Ensuite il frappe chaque objet quand ton curseur est dessus : cercles, sliders tenus jusqu'au bout,
   spinners tenus pendant toute leur durée.

Les positions suivent la fenêtre d'osu! (taille, position, échelle Windows). Les clics ne partent que si osu! est au premier plan.

## Utilisation

```
Alpha.Cli.exe                 mode live, clic gauche
Alpha.Cli.exe --key Z         mode live, touche Z
Alpha.Cli.exe --mods HR,DT    avec mods (HR, EZ, DT, NC, HT, DC)
Alpha.Cli.exe --rate 1.3      vitesse personnalisée
Alpha.Cli.exe --simulation    vérifie la map avec un curseur parfait simulé
Alpha.Cli.exe --help          toutes les options
```

Pendant la partie : Page préc. = cliquer plus tôt, Page suiv. = plus tard, Échap = stop.

Réglages fins dans `alpha.json` à côté de l'exe (fenêtre de frappe, durée d'appui, décalage du playfield...).

## Compiler

```
dotnet test Alpha.sln
dotnet publish Alpha.Cli/Alpha.Cli.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true
```

Utilisation hors ligne uniquement : un outil d'aide à la frappe est interdit en partie classée.
