// Keeps a drawing bug in one view from crashing the whole app: the error is logged (at most once a minute per view)
// and that frame is skipped.
using System;
using System.Collections.Generic;

namespace GhostCoach
{
    public static class RenderGuard
    {
        public static Action<string> Log = delegate { };
        static readonly Dictionary<string, DateTime> _last = new Dictionary<string, DateTime>();

        public static void Report(string where, Exception ex)
        {
            lock (_last)
            {
                DateTime t;
                if (_last.TryGetValue(where, out t) && (DateTime.Now - t).TotalSeconds < 60) return;
                _last[where] = DateTime.Now;
            }
            Log("Drawing error in " + where + " (skipped, app keeps running): " + ex.GetType().Name + ": " + ex.Message +
                " at " + (ex.StackTrace ?? "").Split('\n')[0].Trim());
        }
    }
}
