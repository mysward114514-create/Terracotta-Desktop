using System;
using System.IO;
using System.Reflection;

namespace TerracottaClient.Core
{
    /// <summary>应用数据目录解析。支持便携模式（程序同级存在 portable.txt 时，数据写入程序目录）。</summary>
    public static class AppPaths
    {
        private static string _baseDir;

        public static string BaseDir
        {
            get
            {
                if (_baseDir != null) return _baseDir;
                string exeDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) ?? ".";
                string portableMarker = Path.Combine(exeDir, "portable.txt");
                string dir;
                if (File.Exists(portableMarker))
                {
                    dir = Path.Combine(exeDir, "data");
                }
                else
                {
                    dir = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                        "TerracottaClient");
                }
                try { Directory.CreateDirectory(dir); } catch { }
                _baseDir = dir;
                return _baseDir;
            }
        }

        public static bool Portable
        {
            get
            {
                string exeDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) ?? ".";
                return File.Exists(Path.Combine(exeDir, "portable.txt"));
            }
        }

        public static string SettingsFile { get { return Path.Combine(BaseDir, "settings.json"); } }
        public static string HistoryFile { get { return Path.Combine(BaseDir, "history.json"); } }
        public static string LogsDir { get { return Path.Combine(BaseDir, "logs"); } }
        public static string CoreRuntimeDir { get { return Path.Combine(BaseDir, "runtime"); } }

        public static void EnsureDirectories()
        {
            try { Directory.CreateDirectory(BaseDir); } catch { }
            try { Directory.CreateDirectory(LogsDir); } catch { }
            try { Directory.CreateDirectory(CoreRuntimeDir); } catch { }
        }

        /// <summary>核心程序工作目录（Terracotta 自身的日志、锁文件所在位置）。</summary>
        public static string CoreTempRoot
        {
            get { return Path.Combine(Path.GetTempPath(), "terracotta"); }
        }

        public static string CorePortFile
        {
            get { return Path.Combine(Path.GetTempPath(), "terracotta-client-port.json"); }
        }
    }
}
