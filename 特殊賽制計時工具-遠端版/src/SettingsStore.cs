using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace XhTiming
{
    /// <summary>把 RaceConfig 寫回 race.ini（保留註解與其他段落）</summary>
    public static class RaceConfigWriter
    {
        public static string JoinCourse(int[] a)
        {
            if (a == null) return "";
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < a.Length; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(a[i]);
            }
            return sb.ToString();
        }

        public static void Save(RaceConfig cfg, string path)
        {
            Dictionary<string, string> raceV = new Dictionary<string, string>();
            raceV["name"] = cfg.RaceName ?? "";
            raceV["format"] = cfg.FormatKey ?? "resync";
            raceV["course"] = JoinCourse(cfg.Course);
            raceV["limit_min"] = cfg.Options.LimitMinutes.ToString();
            raceV["require_start"] = cfg.Options.RequireStart ? "1" : "0";
            raceV["require_finish"] = cfg.Options.RequireFinish ? "1" : "0";
            raceV["penalty_per_error_sec"] = cfg.Options.PenaltyPerErrorSec.ToString();
            raceV["penalty_start_minute"] = cfg.Options.PenaltyStartMinute.ToString();
            raceV["penalty_per_minute"] = cfg.Options.PenaltyPerMinute.ToString();

            Dictionary<string, string> mqttV = new Dictionary<string, string>();
            mqttV["enabled"] = cfg.Mqtt.Enabled ? "1" : "0";
            mqttV["broker"] = string.IsNullOrEmpty(cfg.Mqtt.Broker) ? "broker.emqx.io" : cfg.Mqtt.Broker;
            mqttV["port"] = cfg.Mqtt.Port.ToString();
            mqttV["room"] = string.IsNullOrEmpty(cfg.Mqtt.Room) ? "xh" : cfg.Mqtt.Room;
            mqttV["prefix"] = string.IsNullOrEmpty(cfg.Mqtt.Prefix) ? "xh/timing" : cfg.Mqtt.Prefix;
            mqttV["heartbeat"] = cfg.Mqtt.HeartbeatSeconds.ToString();
            mqttV["include_name"] = cfg.Mqtt.IncludeName ? "1" : "0";
            mqttV["include_unit"] = cfg.Mqtt.IncludeUnit ? "1" : "0";

            string text = File.Exists(path) ? RaceConfig.ReadTextSmart(path) : "";
            List<string> lines = new List<string>(text.Replace("\r\n", "\n").Replace("\r", "\n").Split('\n'));

            UpdateSection(lines, "race", raceV);
            UpdateSection(lines, "mqtt", mqttV);

            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < lines.Count; i++)
            {
                sb.Append(lines[i]);
                if (i < lines.Count - 1) sb.Append("\r\n");
            }
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
        }

        private static void UpdateSection(List<string> lines, string sectionName, Dictionary<string, string> v)
        {
            HashSet<string> written = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string cur = "";
            int headerLine = -1;

            for (int i = 0; i < lines.Count; i++)
            {
                string s = lines[i].Trim();
                if (s.StartsWith("[") && s.EndsWith("]"))
                {
                    cur = s.Substring(1, s.Length - 2).Trim().ToLowerInvariant();
                    if (cur == sectionName && headerLine < 0) headerLine = i;
                    continue;
                }
                if (cur != sectionName) continue;

                int eq = lines[i].IndexOf('=');
                if (eq <= 0) continue;
                string k = lines[i].Substring(0, eq).Trim().ToLowerInvariant();
                string nv;
                if (v.TryGetValue(k, out nv))
                {
                    lines[i] = k + "=" + nv;
                    written.Add(k);
                }
            }

            List<string> missing = new List<string>();
            foreach (KeyValuePair<string, string> kv in v)
                if (!written.Contains(kv.Key)) missing.Add(kv.Key + "=" + kv.Value);
            if (missing.Count == 0) return;

            if (headerLine < 0)
            {
                lines.Add("");
                lines.Add("[" + sectionName + "]");
                lines.AddRange(missing);
            }
            else
            {
                lines.InsertRange(headerLine + 1, missing);
            }
        }
    }

    /// <summary>執行期間可被網頁即時修改的設定與名單</summary>
    public class SettingsStore
    {
        public string ConfigPath;
        public string RosterPath;
        public string HtmlPath;

        private readonly object _lock = new object();
        private RaceConfig _cfg;
        private Roster _roster;

        public SettingsStore(string configPath, string rosterPath, string htmlPath, RaceConfig cfg, Roster roster)
        {
            ConfigPath = configPath;
            RosterPath = rosterPath;
            HtmlPath = htmlPath;
            _cfg = cfg;
            _roster = roster;
        }

        public RaceConfig Config
        {
            get { lock (_lock) { return _cfg; } }
        }

        public Roster Roster
        {
            get { lock (_lock) { return _roster; } }
        }

        public void SaveConfig(RaceConfig cfg)
        {
            lock (_lock)
            {
                RaceConfigWriter.Save(cfg, ConfigPath);
                _cfg = cfg;
            }
            Action h = ConfigSaved;
            if (h != null) h();
        }

        public event Action ConfigSaved;
        public event Action RestartRequested;
        public event Action ClearRequested;

        public void RequestRestart()
        {
            Action h = RestartRequested;
            if (h != null) h();
        }

        public void RequestClear()
        {
            Action h = ClearRequested;
            if (h != null) h();
        }

        public void SaveRosterText(string csv)
        {
            if (csv == null) csv = "";
            csv = csv.Replace("\r\n", "\n").Replace("\r", "\n");
            lock (_lock)
            {
                File.WriteAllText(RosterPath, csv, new UTF8Encoding(true));
                _roster = Roster.Load(RosterPath);
            }
        }

        public string RosterText()
        {
            try
            {
                if (File.Exists(RosterPath)) return RaceConfig.ReadTextSmart(RosterPath);
            }
            catch { }
            return "卡號,姓名,單位,組別,號碼布\r\n";
        }

        public string RosterTemplate()
        {
            return "卡號,姓名,單位,組別,號碼布\r\n煋火A0001,張三,甲乙隊,男子組,101\r\n煋火A0002,李四,甲乙隊,男子組,102\r\n";
        }
    }
}
