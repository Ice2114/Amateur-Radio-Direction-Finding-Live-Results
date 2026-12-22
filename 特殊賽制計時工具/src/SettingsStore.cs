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
            Dictionary<string, string> v = new Dictionary<string, string>();
            v["name"] = cfg.RaceName ?? "";
            v["format"] = cfg.FormatKey ?? "resync";
            v["course"] = JoinCourse(cfg.Course);
            v["limit_min"] = cfg.Options.LimitMinutes.ToString();
            v["require_start"] = cfg.Options.RequireStart ? "1" : "0";
            v["require_finish"] = cfg.Options.RequireFinish ? "1" : "0";
            v["penalty_per_error_sec"] = cfg.Options.PenaltyPerErrorSec.ToString();
            v["penalty_start_minute"] = cfg.Options.PenaltyStartMinute.ToString();
            v["penalty_per_minute"] = cfg.Options.PenaltyPerMinute.ToString();

            string text = File.Exists(path) ? RaceConfig.ReadTextSmart(path) : "";
            List<string> lines = new List<string>(text.Replace("\r\n", "\n").Replace("\r", "\n").Split('\n'));

            HashSet<string> written = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string section = "";
            int raceLine = -1;

            for (int i = 0; i < lines.Count; i++)
            {
                string s = lines[i].Trim();
                if (s.StartsWith("[") && s.EndsWith("]"))
                {
                    section = s.Substring(1, s.Length - 2).Trim().ToLowerInvariant();
                    if (section == "race" && raceLine < 0) raceLine = i;
                    continue;
                }
                if (section != "race") continue;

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

            // 補上原本沒有的鍵
            List<string> missing = new List<string>();
            foreach (KeyValuePair<string, string> kv in v)
                if (!written.Contains(kv.Key)) missing.Add(kv.Key + "=" + kv.Value);

            if (missing.Count > 0)
            {
                if (raceLine < 0)
                {
                    lines.Insert(0, "");
                    lines.Insert(0, "[race]");
                    raceLine = 0;
                    missing.Reverse();
                    for (int i = 0; i < missing.Count; i++) lines.Insert(raceLine + 1, missing[i]);
                }
                else
                {
                    // 插在 [race] 後面
                    lines.InsertRange(raceLine + 1, missing);
                }
            }

            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < lines.Count; i++)
            {
                sb.Append(lines[i]);
                if (i < lines.Count - 1) sb.Append("\r\n");
            }
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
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
