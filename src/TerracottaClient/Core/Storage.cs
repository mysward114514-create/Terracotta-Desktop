using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace TerracottaClient.Core
{
    public sealed class AppSettings
    {
        public string PlayerName { get; set; }
        public string Theme { get; set; }            // dark | light | system
        public bool CloseToTray { get; set; }
        public bool AutoReconnect { get; set; }
        public bool AutoDetectPorts { get; set; }
        public bool LatencyProbe { get; set; }
        public bool NotifyOnEvents { get; set; }
        public string ExtraNodes { get; set; }        // 每行一个 EasyTier 节点地址
        public string LastRoomCode { get; set; }

        public static AppSettings CreateDefault()
        {
            return new AppSettings
            {
                PlayerName = "",
                Theme = "system",
                CloseToTray = true,
                AutoReconnect = true,
                AutoDetectPorts = true,
                LatencyProbe = true,
                NotifyOnEvents = true,
                ExtraNodes = "",
                LastRoomCode = ""
            };
        }

        public static AppSettings Load()
        {
            var s = CreateDefault();
            try
            {
                if (!File.Exists(AppPaths.SettingsFile)) return s;
                string text = File.ReadAllText(AppPaths.SettingsFile, Encoding.UTF8);
                var root = JsonValue.Parse(text);
                if (root.Kind != JsonKind.Object) return s;

                s.PlayerName = ReadString(root, "player_name", s.PlayerName);
                s.Theme = ReadString(root, "theme", s.Theme);
                s.CloseToTray = ReadBool(root, "close_to_tray", s.CloseToTray);
                s.AutoReconnect = ReadBool(root, "auto_reconnect", s.AutoReconnect);
                s.AutoDetectPorts = ReadBool(root, "auto_detect_ports", s.AutoDetectPorts);
                s.LatencyProbe = ReadBool(root, "latency_probe", s.LatencyProbe);
                s.NotifyOnEvents = ReadBool(root, "notify_on_events", s.NotifyOnEvents);
                s.ExtraNodes = ReadString(root, "extra_nodes", s.ExtraNodes);
                s.LastRoomCode = ReadString(root, "last_room_code", s.LastRoomCode);
            }
            catch (Exception ex)
            {
                LogBus.Warn("Settings", "读取设置失败，已使用默认设置：" + ex.Message);
            }
            if (string.IsNullOrEmpty(s.Theme)) s.Theme = "system";
            return s;
        }

        public void Save()
        {
            try
            {
                var dict = new Dictionary<string, object>
                {
                    { "player_name", PlayerName ?? "" },
                    { "theme", Theme ?? "system" },
                    { "close_to_tray", CloseToTray },
                    { "auto_reconnect", AutoReconnect },
                    { "auto_detect_ports", AutoDetectPorts },
                    { "latency_probe", LatencyProbe },
                    { "notify_on_events", NotifyOnEvents },
                    { "extra_nodes", ExtraNodes ?? "" },
                    { "last_room_code", LastRoomCode ?? "" }
                };
                string json = JsonWriter.Serialize(dict, true);
                string tmp = AppPaths.SettingsFile + ".tmp";
                File.WriteAllText(tmp, json, new UTF8Encoding(false));
                if (File.Exists(AppPaths.SettingsFile)) File.Delete(AppPaths.SettingsFile);
                File.Move(tmp, AppPaths.SettingsFile);
            }
            catch (Exception ex)
            {
                LogBus.Warn("Settings", "保存设置失败：" + ex.Message);
            }
        }

        public List<string> GetExtraNodeList()
        {
            var list = new List<string>();
            if (string.IsNullOrWhiteSpace(ExtraNodes)) return list;
            foreach (var raw in ExtraNodes.Replace("\r\n", "\n").Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#")) continue;
                list.Add(line);
            }
            return list;
        }

        private static string ReadString(JsonValue root, string key, string fallback)
        {
            var v = root[key];
            return v != null && v.Kind == JsonKind.String ? v.StringValue : fallback;
        }

        private static bool ReadBool(JsonValue root, string key, bool fallback)
        {
            var v = root[key];
            return v != null ? v.AsBool(fallback) : fallback;
        }
    }

    public sealed class HistoryEntry
    {
        public string Id { get; set; }
        public string Code { get; set; }
        public string Role { get; set; }       // host | guest
        public string PlayerName { get; set; }
        public DateTime StartedAt { get; set; }
        public DateTime EndedAt { get; set; }
        public int PeerCount { get; set; }
        public string Result { get; set; }     // ok | failed | left
        public string Note { get; set; }

        public double DurationSeconds
        {
            get
            {
                var span = EndedAt - StartedAt;
                return span.TotalSeconds < 0 ? 0 : span.TotalSeconds;
            }
        }

        public Dictionary<string, object> ToDictionary()
        {
            return new Dictionary<string, object>
            {
                { "id", Id ?? "" },
                { "code", Code ?? "" },
                { "role", Role ?? "guest" },
                { "player_name", PlayerName ?? "" },
                { "started_at", StartedAt.ToString("o", CultureInfo.InvariantCulture) },
                { "ended_at", EndedAt.ToString("o", CultureInfo.InvariantCulture) },
                { "peer_count", PeerCount },
                { "result", Result ?? "" },
                { "note", Note ?? "" }
            };
        }

        public static HistoryEntry FromJson(JsonValue v)
        {
            if (v == null || v.Kind != JsonKind.Object) return null;
            var e = new HistoryEntry
            {
                Id = v["id"].AsString(Guid.NewGuid().ToString("N")),
                Code = v["code"].AsString(""),
                Role = v["role"].AsString("guest"),
                PlayerName = v["player_name"].AsString(""),
                PeerCount = v["peer_count"].AsInt(0),
                Result = v["result"].AsString(""),
                Note = v["note"].AsString("")
            };
            DateTime dt;
            if (DateTime.TryParse(v["started_at"].AsString(""), CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind, out dt)) e.StartedAt = dt;
            if (DateTime.TryParse(v["ended_at"].AsString(""), CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind, out dt)) e.EndedAt = dt;
            return e;
        }
    }

    public sealed class HistoryStore
    {
        private const int MaxEntries = 200;
        private readonly List<HistoryEntry> _entries = new List<HistoryEntry>();

        public IReadOnlyList<HistoryEntry> Entries { get { return _entries; } }

        public void Load()
        {
            _entries.Clear();
            try
            {
                if (!File.Exists(AppPaths.HistoryFile)) return;
                var root = JsonValue.Parse(File.ReadAllText(AppPaths.HistoryFile, Encoding.UTF8));
                var arr = root["entries"];
                if (arr == null) return;
                foreach (var item in arr.Items())
                {
                    var e = HistoryEntry.FromJson(item);
                    if (e != null && !string.IsNullOrEmpty(e.Code)) _entries.Add(e);
                }
                _entries.Sort((a, b) => b.StartedAt.CompareTo(a.StartedAt));
            }
            catch (Exception ex)
            {
                LogBus.Warn("History", "读取联机历史失败：" + ex.Message);
            }
        }

        public void Save()
        {
            try
            {
                var list = new List<object>();
                foreach (var e in _entries) list.Add(e.ToDictionary());
                var dict = new Dictionary<string, object> { { "entries", list } };
                string json = JsonWriter.Serialize(dict, true);
                string tmp = AppPaths.HistoryFile + ".tmp";
                File.WriteAllText(tmp, json, new UTF8Encoding(false));
                if (File.Exists(AppPaths.HistoryFile)) File.Delete(AppPaths.HistoryFile);
                File.Move(tmp, AppPaths.HistoryFile);
            }
            catch (Exception ex)
            {
                LogBus.Warn("History", "保存联机历史失败：" + ex.Message);
            }
        }

        public void Add(HistoryEntry entry)
        {
            if (entry == null) return;
            if (string.IsNullOrEmpty(entry.Id)) entry.Id = Guid.NewGuid().ToString("N");
            _entries.Insert(0, entry);
            while (_entries.Count > MaxEntries) _entries.RemoveAt(_entries.Count - 1);
            Save();
        }

        public void Remove(string id)
        {
            _entries.RemoveAll(e => e.Id == id);
            Save();
        }

        public void Clear()
        {
            _entries.Clear();
            Save();
        }
    }
}
