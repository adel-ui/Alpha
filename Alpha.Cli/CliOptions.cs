using System.Globalization;
using Alpha.Core;

/// <summary>Options de la ligne de commande.</summary>
sealed record CliOptions(bool Offline, string? Replay, char? Key, GameMods Mods, string? DataDir, bool Help)
{
    public const string Usage = """
        Alpha.Cli.exe [options]

        Sans option : mode live (vraie souris, clic gauche).
          --key Z         joue avec une touche du clavier (lettre ou chiffre) au lieu du clic
          --mods HR,DT    mods de la partie, mode manuel (HR, EZ, DT, NC, HT, DC ; HD, FL... sans effet)
                          en mode automatique (tosu), les mods sont lus dans le jeu
          --rate 1.3      vitesse exacte si elle n'est pas 1.5 / 0.75 (DT réglé dans lazer)
          --data DOSSIER  dossier de données de lazer (par défaut %AppData%\osu)
          --simulation    pas de vraie souris : curseur parfait simulé, pour vérifier la map
          --replay F.csv  rejoue un curseur enregistré (lignes temps,x,y)
          --help          cette aide

        Réglages fins : alpha.json à côté de l'exe (créé au premier lancement).
        """;

    public static CliOptions Parse(string[] args)
    {
        bool offline = false, help = false;
        string? replay = null, mods = null, data = null;
        char? key = null;
        double? rate = null;

        for (int i = 0; i < args.Length; i++)
        {
            string Next() => i + 1 < args.Length
                ? args[++i]
                : throw new ArgumentException($"{args[i]} attend une valeur.");

            switch (args[i].ToLowerInvariant())
            {
                case "--live": break; // ancien nom du mode par défaut
                case "--simulation": offline = true; break;
                case "--replay": replay = Next(); offline = true; break;
                case "--mods": mods = Next(); break;
                case "--data": data = Next(); break;
                case "--help" or "-h" or "/?": help = true; break;
                case "--key":
                {
                    var k = Next();
                    if (k.Length != 1 || !char.IsAsciiLetterOrDigit(k[0]))
                        throw new ArgumentException("--key attend une lettre ou un chiffre (ex. Z).");
                    key = char.ToUpperInvariant(k[0]);
                    break;
                }
                case "--rate":
                {
                    var v = Next();
                    if (!double.TryParse(v.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var r))
                        throw new ArgumentException($"--rate invalide : {v}");
                    rate = r;
                    break;
                }
                default:
                    throw new ArgumentException($"Option inconnue : {args[i]}");
            }
        }

        return new CliOptions(offline, replay, key, GameMods.Parse(mods, rate), data, help);
    }
}
