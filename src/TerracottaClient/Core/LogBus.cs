using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;

namespace TerracottaClient.Core
{
    public enum LogLevel { Debug, Info, Warn, Error }

    public sealed class LogEntry
    {
        public DateTime Time;
        public LogLevel Level;
        public string Category;
        public string Message;

        public string Format()
        {
            return string.Format("{0:HH:mm:ss.fff} [{1}] {2}: {3}",
                Time, Level.ToString().ToUpperInvariant(), Category, Message);
        }
    }

    /// <summary>应用内日志总线：内存环形缓冲 + 事件通知 + 可选落盘。</summary>
    public static class LogBus
    {
        private const int Capacity = 3000;
        private static readonly LinkedList<LogEntry> Buffer = new LinkedList<LogEntry>();
        private static readonly object Sync = new object();
        private static StreamWriter _file;
        private static bool _fileFailed;

        public static event EventHandler<LogEntry> EntryAdded;

        public static void Init()
        {
            try
            {
                AppPaths.EnsureDirectories();
                string path = Path.Combine(AppPaths.LogsDir,
                    "client-" + DateTime.Now.ToString("yyyyMMdd") + ".log");
                _file = new StreamWriter(new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite),
                    new UTF8Encoding(false)) { AutoFlush = true };
            }
            catch
            {
                _fileFailed = true;
            }
        }

        public static void Debug(string category, string message) { Write(LogLevel.Debug, category, message); }
        public static void Info(string category, string message) { Write(LogLevel.Info, category, message); }
        public static void Warn(string category, string message) { Write(LogLevel.Warn, category, message); }
        public static void Error(string category, string message) { Write(LogLevel.Error, category, message); }

        public static void Write(LogLevel level, string category, string message)
        {
            var entry = new LogEntry
            {
                Time = DateTime.Now,
                Level = level,
                Category = category ?? "App",
                Message = message ?? string.Empty
            };

            lock (Sync)
            {
                Buffer.AddLast(entry);
                while (Buffer.Count > Capacity) Buffer.RemoveFirst();
                if (_file != null && !_fileFailed)
                {
                    try { _file.WriteLine(entry.Format()); }
                    catch { _fileFailed = true; }
                }
            }

            var handler = EntryAdded;
            if (handler != null)
            {
                try { handler(null, entry); } catch { }
            }
        }

        public static List<LogEntry> Snapshot()
        {
            lock (Sync) { return new List<LogEntry>(Buffer); }
        }

        public static string Dump()
        {
            var sb = new StringBuilder();
            foreach (var e in Snapshot()) sb.AppendLine(e.Format());
            return sb.ToString();
        }

        public static void Clear()
        {
            lock (Sync) { Buffer.Clear(); }
        }
    }
}
