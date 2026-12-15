using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

namespace BypassSoftware
{
    internal sealed class ActivityLog : IDisposable
    {
        private readonly object gate = new object();
        private readonly object fileGate = new object();
        private readonly Queue<string> pending = new Queue<string>();
        private readonly Queue<string> recent = new Queue<string>();
        private readonly Timer retry;
        private int dropped;
        private volatile string error;

        public ActivityLog(string path)
        {
            Path = path;
            retry = new Timer(state => Flush(), null, 500, 1000);
        }

        public string Path { get; private set; }
        public string Error { get { return error; } }

        public void Write(string message)
        {
            string entry = DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss.fff zzz", CultureInfo.InvariantCulture) +
                "  " + message.Replace('\r', ' ').Replace('\n', ' ');
            lock (gate)
            {
                recent.Enqueue(entry);
                if (recent.Count > 30) recent.Dequeue();
                if (pending.Count < 1024) pending.Enqueue(entry);
                else dropped++;
            }
        }

        public string RecentText()
        {
            lock (gate) return string.Join(Environment.NewLine, recent);
        }

        private void Flush()
        {
            lock (fileGate)
            {
                string[] lines;
                int lost;
                lock (gate)
                {
                    if (pending.Count == 0) return;
                    lines = pending.ToArray();
                    lost = dropped;
                }

                try
                {
                    Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path));
                    using (var stream = new FileStream(Path, FileMode.Append, FileAccess.Write, FileShare.Read | FileShare.Delete))
                    using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
                    {
                        foreach (string line in lines) writer.WriteLine(line);
                        if (lost > 0) writer.WriteLine("[" + lost + " further events were dropped while the log file was unavailable.]");
                    }
                    lock (gate)
                    {
                        for (int i = 0; i < lines.Length; i++) pending.Dequeue();
                        dropped -= lost;
                    }
                    error = null;
                }
                catch (IOException failure) { error = failure.Message; }
                catch (UnauthorizedAccessException failure) { error = failure.Message; }
            }
        }

        public void Dispose()
        {
            retry.Dispose();
            Flush();
        }
    }
}
