// Starts a force feedback app (FFB-HUB, formerly LMUFFB) each time Le Mans Ultimate starts, however LMU was started.
// Runs unseen from logon (a scheduled task). It only looks at the list of running programs: it never opens, changes or stops LMU.
//
//   LmuFfbStarter.exe "<path to FFBHUB.exe>" ["<game process name>"]
//
// Build: csc /target:winexe /out:LmuFfbStarter.exe LmuFfbStarter.cs
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;

static class LmuFfbStarter
{
    static int Main(string[] args)
    {
        if (args.Length == 0 || !File.Exists(args[0])) return 2;
        string app = Path.GetFullPath(args[0]), game = args.Length > 1 ? args[1] : "Le Mans Ultimate";
        bool first;
        using (new Mutex(true, "LmuFfbStarter." + game, out first))
        {
            if (!first) return 0;
            // a game that's already running when this starts is left alone: the wheel's forces must not change mid-drive
            var seen = new HashSet<int>(Ids(game));
            while (true)
            {
                Thread.Sleep(2000);
                var now = Ids(game);
                if (now.Any(id => !seen.Contains(id)) && !AppRunning(app)) Start(app);
                seen = new HashSet<int>(now);
            }
        }
    }

    static List<int> Ids(string name)
    {
        var ids = new List<int>();
        foreach (var p in Process.GetProcessesByName(name)) using (p) ids.Add(p.Id);
        return ids;
    }

    /// Either name counts: two of these apps would fight over the wheel.
    static bool AppRunning(string app)
    {
        return new[] { Path.GetFileNameWithoutExtension(app), "FFBHUB", "LMUFFB" }.Any(n => Ids(n).Count > 0);
    }

    static void Start(string app)
    {
        // minimised, so it doesn't take the focus from the game as that starts
        try { using (Process.Start(new ProcessStartInfo(app) { WorkingDirectory = Path.GetDirectoryName(app), UseShellExecute = true, WindowStyle = ProcessWindowStyle.Minimized })) { } }
        catch (Exception) { }       // deleted or blocked: the next start of the game tries again
    }
}
