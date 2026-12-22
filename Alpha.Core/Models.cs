namespace Alpha.Core;

/// <summary>
/// Un objet à frapper, en pixels écran. EndTimeMs > TimeMs pour un slider ou un spinner :
/// le bouton est alors tenu jusqu'à EndTimeMs. Un spinner se frappe quelle que soit la position du curseur.
/// Track : tracé d'un slider, en pixels écran.
/// </summary>
public readonly record struct HitCircle(
    double TimeMs, double X, double Y, double Radius, double EndTimeMs = 0, bool IsSpinner = false,
    SliderTrack? Track = null)
{
    public bool HasDuration => EndTimeMs > TimeMs;

    /// <summary>Position de la balle du slider à l'instant t (le centre de l'objet si le tracé est inconnu).</summary>
    public (double X, double Y) BallAt(double t) =>
        Track is null || !HasDuration ? (X, Y) : Track.BallAt((t - TimeMs) / (EndTimeMs - TimeMs));
}

/// <summary>Une position du curseur à un instant donné.</summary>
public readonly record struct CursorSample(double TimeMs, double X, double Y);

/// <summary>Rectangle en pixels écran (zone cliente de la fenêtre du jeu, ou écran entier).</summary>
public readonly record struct ScreenArea(double Left, double Top, double Width, double Height);

public enum ActionKind
{
    None,
    Press,
    Release,
}

/// <summary>
/// Un clic décidé par le moteur. OffsetMs = instant du clic - instant cible (0 = parfait).
/// DistancePx = distance entre le curseur et le centre de l'objet au moment du clic.
/// </summary>
public readonly record struct PressRecord(int NoteIndex, double PressTimeMs, double OffsetMs, double DistancePx = 0);

/// <summary>
/// Un objet raté. ClosestDistancePx = distance minimale atteinte par le curseur pendant la fenêtre
/// de frappe (infini si le moteur n'a jamais pu le viser, par exemple bouton encore tenu).
/// </summary>
public readonly record struct MissRecord(int NoteIndex, double TimeMs, double ClosestDistancePx);

/// <summary>
/// Réglages (fichier alpha.json à côté de l'exe).
/// MaxEarlyMs / MaxLateMs : bornes de la fenêtre de frappe.
/// HoldMs : durée minimale d'un appui.
/// PlayfieldShiftOsuPx : décalage vertical du playfield de lazer (8 px osu!, comme stable).
/// SyncRadiusFactor : distance max (en rayons) entre le curseur et le premier cercle pour accepter le calage
/// (1 = dans le cercle, comme osu! ; plus large laisse passer des clics de menu).
/// OffsetStepMs : pas de réglage du décalage avec Page préc. / Page suiv. pendant la partie.
/// TosuAddress : adresse de tosu (mode automatique : temps exact de la partie lu dans le jeu).
/// TosuPath : chemin de tosu.exe, lancé en arrière-plan par Alpha. Vide : cherché à côté d'Alpha
/// puis dans Téléchargements.
/// AutoTune : en mode automatique, corrige la latence d'après les écarts mesurés par osu!.
/// ClockOffsetMs : correction de latence retenue (plus = cliquer plus tôt), mise à jour après chaque partie.
/// OutputKey : vide = souris ; sinon la touche à frapper (lettre ou chiffre, ex. "W").
/// OutputKey2 : la deuxième touche, frappée un coup sur deux quand Alternate est vrai.
/// Alternate : alterner deux touches (ou clic gauche / droit à la souris) au lieu d'en frapper une seule.
/// LaunchOsu : l'application lance osu! s'il n'est pas ouvert. OsuPath : son chemin (vide = installation standard).
/// Rig1Strength : force de l'aide au curseur (vers les cercles, et suivi des sliders), en % (0 = coupée). Lue à chaque instant : modifiable en pleine partie.
/// SpinStrength : force de l'aide aux spinners, en % (0 = coupée) : cercles plus ronds et plus rapides. Modifiable en pleine partie.
/// </summary>
public sealed record AlphaSettings(
    double MaxEarlyMs = 50,
    double MaxLateMs = 50,
    double HoldMs = 30,
    double PlayfieldShiftOsuPx = 8,
    double SyncRadiusFactor = 1,
    double OffsetStepMs = 5,
    string TosuAddress = "127.0.0.1:24050",
    bool AutoTune = true,
    double ClockOffsetMs = 0,
    string TosuPath = "",
    string OutputKey = "",
    bool LaunchOsu = true,
    string OsuPath = "",
    string OutputKey2 = "X",
    bool Alternate = false,
    double Rig1Strength = 0,
    double SpinStrength = 0)
{
    /// <summary>La touche de sortie, ou null pour le clic gauche.</summary>
    public char? OutputChar => OutputKey.Length == 1 ? char.ToUpperInvariant(OutputKey[0]) : null;

    /// <summary>La deuxième touche (alterné), ou null.</summary>
    public char? OutputChar2 => OutputKey2.Length == 1 ? char.ToUpperInvariant(OutputKey2[0]) : null;
}
