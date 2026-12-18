using System.Runtime.InteropServices;

namespace Alpha.App;

/// <summary>
/// Fenêtre sans barre de titre Windows : la page va jusqu'en haut et dessine sa propre barre
/// (glisser pour déplacer, double-clic pour agrandir, boutons réduire / agrandir / fermer).
/// Le cadre redimensionnable est gardé : bords invisibles pour redimensionner, ombre, coins arrondis
/// de Windows 11, ancrage (Aero Snap).
/// </summary>
sealed partial class MainForm
{
    private const int WmNcCalcSize = 0x0083, WmNcLButtonDown = 0x00A1, HtCaption = 2;
    private const int DwmWindowCornerPreference = 33, DwmCornerRound = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WmNcCalcSize && m.WParam != IntPtr.Zero)
        {
            // Calcul normal (bords gauche/droite/bas gardés), puis on rend le haut à la page.
            int top = Marshal.PtrToStructure<Rect>(m.LParam).Top;
            base.WndProc(ref m);
            var r = Marshal.PtrToStructure<Rect>(m.LParam);
            // Agrandie, la fenêtre déborde de l'écran de l'épaisseur du cadre : on la retire aussi en haut.
            r.Top = top + (IsZoomed(Handle) ? GetFrameThickness() : 0);
            Marshal.StructureToPtr(r, m.LParam, false);
            m.Result = IntPtr.Zero;
            return;
        }
        base.WndProc(ref m);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        SetWindowAttribute(DwmWindowCornerPreference, DwmCornerRound);
        // Recalcule le cadre tout de suite (sinon la barre de titre reste jusqu'au premier redimensionnement).
        SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0, 0x0027 /* NOSIZE|NOMOVE|NOZORDER|FRAMECHANGED */);
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        PushState(); // la page change l'icône du bouton agrandir
    }

    private int GetFrameThickness()
    {
        uint dpi = GetDpiForWindow(Handle);
        return GetSystemMetricsForDpi(32 /* SM_CYFRAME */, dpi) + GetSystemMetricsForDpi(92 /* SM_CXPADDEDBORDER */, dpi);
    }

    /// <summary>Actions de la barre de titre de la page. Vrai si le message en était une.</summary>
    private bool HandleWindowMessage(string? type)
    {
        switch (type)
        {
            case "drag":
                ReleaseCapture();
                SendMessage(Handle, WmNcLButtonDown, HtCaption, IntPtr.Zero);
                return true;
            case "minimize":
                WindowState = FormWindowState.Minimized;
                return true;
            case "maximize":
                WindowState = WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized;
                return true;
            case "close":
                Close();
                return true;
            default:
                return false;
        }
    }

    [DllImport("user32.dll")] private static extern bool ReleaseCapture();
    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hwnd, int msg, int wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int GetSystemMetricsForDpi(int index, uint dpi);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
}
