namespace Alpha.Core;

/// <summary>
/// Un objet à frapper, en pixels écran. EndTimeMs > TimeMs pour un slider ou un spinner :
/// le bouton est alors tenu jusqu'à EndTimeMs. Un spinner se frappe quelle que soit la position du curseur.
/// </summary>
public readonly record struct HitCircle(
    double TimeMs, double X, double Y, double Radius, double EndTimeMs = 0, bool IsSpinner = false)
{
    public bool HasDuration => EndTimeMs > TimeMs;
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

/// <summary>Un clic décidé par le moteur. OffsetMs = instant du clic - instant cible (0 = parfait).</summary>
public readonly record struct PressRecord(int NoteIndex, double PressTimeMs, double OffsetMs);

/// <summary>
/// Réglages (fichier alpha.json à côté de l'exe).
/// MaxEarlyMs / MaxLateMs : bornes de la fenêtre de frappe.
/// HoldMs : durée minimale d'un appui.
/// PlayfieldShiftOsuPx : décalage vertical du playfield de lazer (8 px osu!, comme stable).
/// SyncRadiusFactor : distance max (en rayons) entre le curseur et le premier cercle pour accepter le calage.
/// OffsetStepMs : pas de réglage du décalage avec Page préc. / Page suiv. pendant la partie.
/// </summary>
public sealed record AlphaSettings(
    double MaxEarlyMs = 50,
    double MaxLateMs = 50,
    double HoldMs = 30,
    double PlayfieldShiftOsuPx = 8,
    double SyncRadiusFactor = 2,
    double OffsetStepMs = 5);
