// valo.exe — dev sampler: while %LOCALAPPDATA%\valo\prof exists, samples the UI thread's stack every 50 ms for 10 s
// and writes the most frequent frames to valo\prof.txt (then deletes the flag). For "why does the bar use CPU".
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace Valo {
    static class Prof {
        public static void Start(Thread ui) {
            new Thread(() => {
                string flag = Path.Combine(Paths.Data, "prof");
                while (true) {
                    Thread.Sleep(2000);
                    if (!File.Exists(flag)) continue;
                    var hits = new Dictionary<string, int>(); var top = new Dictionary<string, int>(); int n = 0;
                    var end = DateTime.UtcNow.AddSeconds(10);
                    while (DateTime.UtcNow < end) {
                        Thread.Sleep(50);
                        StackTrace st = null;
#pragma warning disable 618
                        try { ui.Suspend(); try { st = new StackTrace(ui, false); } finally { ui.Resume(); } } catch { }
#pragma warning restore 618
                        if (st == null) continue; n++;
                        var seen = new HashSet<string>(); bool first = true;
                        foreach (var f in st.GetFrames() ?? new StackFrame[0]) {
                            var m = f.GetMethod(); if (m == null) continue;
                            string k = (m.DeclaringType != null ? m.DeclaringType.FullName : "?") + "." + m.Name;
                            if (first) { int c; top.TryGetValue(k, out c); top[k] = c + 1; first = false; }
                            if (seen.Add(k)) { int c; hits.TryGetValue(k, out c); hits[k] = c + 1; }
                        }
                    }
                    var sb = new StringBuilder("samples " + n + "\r\n-- inclusive (valo only)\r\n");
                    foreach (var kv in hits.Where(x => x.Key.StartsWith("Valo.")).OrderByDescending(x => x.Value).Take(25)) sb.AppendLine(kv.Value + "  " + kv.Key);
                    sb.AppendLine("-- top frame");
                    foreach (var kv in top.OrderByDescending(x => x.Value).Take(10)) sb.AppendLine(kv.Value + "  " + kv.Key);
                    try { File.WriteAllText(Path.Combine(Paths.Data, "prof.txt"), sb.ToString()); File.Delete(flag); } catch { }
                }
            }) { IsBackground = true, Priority = ThreadPriority.AboveNormal }.Start();
        }
    }
}
