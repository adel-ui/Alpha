using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Alpha.Core;

/// <summary>Réglages de tosu (tosu.env, lignes CLÉ=valeur, à côté de tosu.exe) qu'Alpha impose.</summary>
public static class TosuConfig
{
    /// <summary>Pas de page web qui s'ouvre au lancement ; données envoyées au plus vite (100 ms, le minimum de tosu).</summary>
    public static readonly IReadOnlyDictionary<string, string> Required = new Dictionary<string, string>
    {
        ["OPEN_DASHBOARD_ON_STARTUP"] = "false",
        ["POLL_RATE"] = "100",
    };

    /// <summary>Retourne le contenu de tosu.env avec les réglages imposés, le reste inchangé.</summary>
    public static string Apply(string? existing)
    {
        var lines = (existing ?? "").Replace("\r\n", "\n").Split('\n').ToList();
        if (lines.Count > 0 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);

        var missing = new Dictionary<string, string>(Required);
        for (int i = 0; i < lines.Count; i++)
        {
            int eq = lines[i].IndexOf('=');
            if (eq <= 0) continue;
            var key = lines[i][..eq].Trim();
            if (missing.Remove(key, out var value)) lines[i] = $"{key}={value}";
        }
        lines.AddRange(missing.Select(kv => $"{kv.Key}={kv.Value}"));
        return string.Join(Environment.NewLine, lines) + Environment.NewLine;
    }
}

/// <summary>
/// Lance tosu en arrière-plan, sans fenêtre, s'il ne tourne pas déjà. Il est attaché à un "job" Windows :
/// il s'arrête avec Alpha, même si la fenêtre d'Alpha est fermée par la croix. Sa sortie va dans un fichier.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class TosuLauncher : IDisposable
{
    private readonly Process _process;
    private readonly IntPtr _job;
    private readonly StreamWriter _log;

    private TosuLauncher(Process process, IntPtr job, StreamWriter log)
    {
        _process = process;
        _job = job;
        _log = log;
    }

    public static bool IsRunning()
    {
        var procs = Process.GetProcessesByName("tosu");
        foreach (var p in procs) p.Dispose();
        return procs.Length > 0;
    }

    /// <summary>
    /// Lance tosu caché s'il ne tourne pas déjà. Retourne le lanceur (qui arrête tosu avec Alpha),
    /// ou null si tosu tournait déjà, est introuvable ou n'a pas pu démarrer (expliqué via info).
    /// </summary>
    public static TosuLauncher? EnsureRunning(string? tosuPath, string alphaDir, string logPath, Action<string> info)
    {
        if (IsRunning())
        {
            info("tosu est déjà ouvert : Alpha l'utilise.");
            return null;
        }

        var exe = Find(tosuPath, alphaDir);
        if (exe is null)
        {
            info(!string.IsNullOrWhiteSpace(tosuPath)
                ? $"tosu.exe introuvable à l'emplacement réglé : {tosuPath}"
                : "tosu.exe introuvable (ni à côté d'Alpha, ni dans Téléchargements).");
            return null;
        }

        try
        {
            var launcher = Start(exe, logPath);
            info("tosu lancé en arrière-plan (il s'arrêtera avec Alpha).");
            return launcher;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException)
        {
            info($"Impossible de lancer tosu : {e.Message}");
            return null;
        }
    }

    /// <summary>
    /// tosu.exe : chemin réglé (TosuPath), sinon à côté d'Alpha (ou dans un sous-dossier tosu),
    /// sinon dans Téléchargements (3 niveaux de dossiers au plus). Null si introuvable.
    /// </summary>
    public static string? Find(string? configured, string alphaDir)
    {
        if (!string.IsNullOrWhiteSpace(configured))
            return File.Exists(configured) ? Path.GetFullPath(configured) : null;

        foreach (var candidate in new[] { Path.Combine(alphaDir, "tosu.exe"), Path.Combine(alphaDir, "tosu", "tosu.exe") })
            if (File.Exists(candidate)) return candidate;

        var downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        return SearchDepth(downloads, 3);
    }

    private static string? SearchDepth(string dir, int depth)
    {
        try
        {
            var here = Path.Combine(dir, "tosu.exe");
            if (File.Exists(here)) return here;
            if (depth == 0) return null;
            foreach (var sub in Directory.EnumerateDirectories(dir).OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase))
                if (SearchDepth(sub, depth - 1) is { } found) return found;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return null;
    }

    /// <summary>Impose les réglages d'Alpha dans tosu.env puis lance tosu caché.</summary>
    public static TosuLauncher Start(string exePath, string logPath)
    {
        var dir = Path.GetDirectoryName(exePath)!;
        var env = Path.Combine(dir, "tosu.env");
        try { File.WriteAllText(env, TosuConfig.Apply(File.Exists(env) ? File.ReadAllText(env) : null)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* tosu gardera ses réglages */ }

        Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
        var log = new StreamWriter(logPath, append: false) { AutoFlush = true };

        var psi = new ProcessStartInfo(exePath)
        {
            WorkingDirectory = dir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
        };
        var process = new Process { StartInfo = psi };
        process.OutputDataReceived += (_, e) => Write(log, e.Data);
        process.ErrorDataReceived += (_, e) => Write(log, e.Data);
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        var job = Job.KillOnClose();
        if (job != IntPtr.Zero) Job.Assign(job, process.Handle);
        return new TosuLauncher(process, job, log);
    }

    private static void Write(StreamWriter log, string? line)
    {
        if (line is null) return;
        lock (log)
        {
            try { log.WriteLine(line); } catch (ObjectDisposedException) { }
        }
    }

    /// <summary>Arrête tosu (et ce qu'il a lancé).</summary>
    public void Dispose()
    {
        try { if (!_process.HasExited) _process.Kill(entireProcessTree: true); }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        if (_job != IntPtr.Zero) Job.Close(_job); // tue aussi ce qui resterait dans le job
        _process.Dispose();
        lock (_log) _log.Dispose();
    }

    /// <summary>Job Windows "tuer à la fermeture" : quand Alpha meurt, son handle se ferme et tosu s'arrête.</summary>
    private static class Job
    {
        private const int JobObjectExtendedLimitInformation = 9;
        private const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x2000;

        public static IntPtr KillOnClose()
        {
            var job = CreateJobObject(IntPtr.Zero, null);
            if (job == IntPtr.Zero) return IntPtr.Zero;
            var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION
            {
                BasicLimitInformation = new JOBOBJECT_BASIC_LIMIT_INFORMATION { LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE },
            };
            if (!SetInformationJobObject(job, JobObjectExtendedLimitInformation, ref info,
                    (uint)Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>()))
            {
                CloseHandle(job);
                return IntPtr.Zero;
            }
            return job;
        }

        public static void Assign(IntPtr job, IntPtr process) => AssignProcessToJobObject(job, process);
        public static void Close(IntPtr job) => CloseHandle(job);

        [StructLayout(LayoutKind.Sequential)]
        private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
        {
            public long PerProcessUserTimeLimit;
            public long PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize;
            public UIntPtr MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass;
            public uint SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct IO_COUNTERS
        {
            public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount;
            public ulong ReadTransferCount, WriteTransferCount, OtherTransferCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
            public IO_COUNTERS IoInfo;
            public UIntPtr ProcessMemoryLimit;
            public UIntPtr JobMemoryLimit;
            public UIntPtr PeakProcessMemoryUsed;
            public UIntPtr PeakJobMemoryUsed;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateJobObject(IntPtr lpJobAttributes, string? lpName);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetInformationJobObject(IntPtr hJob, int infoClass,
            ref JOBOBJECT_EXTENDED_LIMIT_INFORMATION info, uint cbInfoLength);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr handle);
    }
}
