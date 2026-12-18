using System;
using System.Globalization;
using System.IO;
using Autodesk.Revit.DB.Events;

namespace Bcfier.OpenBim.Revit2024
{
    // Revit is synchronous during Export. Persist each delivered progress event so the last
    // observed position survives a process termination. Not all exporters emit this event.
    internal sealed class ExportProgress : IDisposable
    {
        private static ExportProgress active;
        private readonly StreamWriter log;
        private readonly System.Diagnostics.Stopwatch timer = System.Diagnostics.Stopwatch.StartNew();
        private string last;
        private ExportProgress(string path, string scope)
        {
            log = new StreamWriter(path, true) { AutoFlush = true };
            Write("START " + scope + " (progress events are observations, not proof of culprit)");
        }
        internal static ExportProgress Begin(string path, string scope)
        {
            if (active != null) throw new InvalidOperationException("Another export progress log is active.");
            active = new ExportProgress(path, scope);
            return active;
        }
        private void Write(string line) => log.WriteLine(DateTime.UtcNow.ToString("o") + " | " +
            timer.Elapsed.TotalSeconds.ToString("F3", CultureInfo.InvariantCulture) + "s | " + line);
        internal static void OnProgress(object sender, ProgressChangedEventArgs e)
        {
            var recorder = active;
            if (recorder == null) return;
            try
            {
                string line = e.Stage + " | " + e.Position + "/" + e.UpperRange + " | " +
                    (e.Caption ?? "").Replace('\r', ' ').Replace('\n', ' ');
                if (line == recorder.last) return;
                recorder.last = line;
                recorder.Write(line);
            }
            catch (Exception) { /* Observational logging must never abort or modify a Revit operation. */ }
        }
        internal void Completed(bool result) => Write("Document.Export returned " + result);
        public void Dispose()
        {
            if (ReferenceEquals(active, this)) active = null;
            try { Write("END (see result/manifest for success or failure)"); }
            finally { log.Dispose(); }
        }
    }
}
