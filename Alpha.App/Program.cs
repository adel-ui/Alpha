using Alpha.Core;

namespace Alpha.App;

static class Program
{
    [STAThread]
    static void Main()
    {
        // Une seule instance d'Alpha (application ou console) : sinon deux programmes cliqueraient.
        using var instance = new Mutex(true, AlphaInstance.MutexName, out bool first);
        if (!first)
        {
            MessageBox.Show("Alpha est déjà ouvert.", "Alpha", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        // Vrais pixels pour la souris et la fenêtre d'osu! (sinon Windows les met à l'échelle à 125 %, 150 %...).
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.ThreadException += (_, e) =>
            MessageBox.Show(e.Exception.Message, "Alpha : erreur", MessageBoxButtons.OK, MessageBoxIcon.Error);
        Application.Run(new MainForm());
    }
}
