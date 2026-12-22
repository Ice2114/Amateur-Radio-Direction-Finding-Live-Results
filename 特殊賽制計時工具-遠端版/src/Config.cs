using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace XhTiming
{
    public class Participant
    {
        public string CardNo = "";
        public string Name = "";
        public string Unit = "";
        public string Group = "";
        public string Bib = "";
    }

    public class MqttConfig
    {
        public bool Enabled = false;
        public string Broker = "broker.emqx.io";
        public int Port = 1883;
        public string Room = "xh";
        public string Prefix = "xh/timing";
        public int HeartbeatSeconds = 5;
        public bool IncludeName = true;
        public bool IncludeUnit = true;
    }

    public class RaceConfig
    {
        public string RaceName = "未命名比賽";
        public string FormatKey = "resync";
        public int[] Course = new int[0];
        public FormatOptions Options = new FormatOptions();
        public MqttConfig Mqtt = new MqttConfig();
        public Dictionary<string, string> Raw = new Dictionary<string, string>();

        public static string ReadTextSmart(string path)
        {
            byte[] b = File.ReadAllBytes(path);
            if (b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF)
                return Encoding.UTF8.GetString(b, 3, b.Length - 3);
            try
            {
                UTF8Encoding strict = new UTF8Encoding(false, true);
                return strict.GetString(b);
            }
            catch
            {
                return Encoding.GetEncoding(936).GetString(b);
            }
        }

        public static RaceConfig Load(string path)
        {
            RaceConfig cfg = new RaceConfig();
            string[] lines = ReadTextSmart(path).Replace("\r\n", "\n").Replace("\r", "\n").Split('\n');
            string section = "";

            for (int i = 0; i < lines.Length; i++)
            {
                string s = lines[i].Trim();
                if (s.Length == 0) continue;
                if (s.StartsWith(";") || s.StartsWith("#")) continue;
                if (s.StartsWith("[") && s.EndsWith("]"))
                {
                    section = s.Substring(1, s.Length - 2).Trim().ToLowerInvariant();
                    continue;
                }
                int eq = s.IndexOf('=');
                if (eq <= 0) continue;
                string k = s.Substring(0, eq).Trim().ToLowerInvariant();
                string v = s.Substring(eq + 1).Trim();

                if (section == "prices")
                {
                    int pt, pr;
                    if (int.TryParse(k, out pt) && int.TryParse(v, out pr))
                        cfg.Options.Prices[pt] = pr;
                    continue;
                }
                if (section == "mqtt")
                {
                    switch (k)
                    {
                        case "enabled": cfg.Mqtt.Enabled = ParseBool(v, false); break;
                        case "broker": cfg.Mqtt.Broker = v; break;
                        case "port": cfg.Mqtt.Port = ParseInt(v, 1883); break;
                        case "room": cfg.Mqtt.Room = v; break;
                        case "prefix": cfg.Mqtt.Prefix = v; break;
                        case "heartbeat": cfg.Mqtt.HeartbeatSeconds = ParseInt(v, 5); break;
                        case "include_name": cfg.Mqtt.IncludeName = ParseBool(v, true); break;
                        case "include_unit": cfg.Mqtt.IncludeUnit = ParseBool(v, true); break;
                    }
                    continue;
                }
                if (section == "race" || section == "")
                {
                    cfg.Raw[k] = v;
                    switch (k)
                    {
                        case "name": cfg.RaceName = v; break;
                        case "format": cfg.FormatKey = v; break;
                        case "course": cfg.Course = ParseCourse(v); break;
                        case "limit_min": cfg.Options.LimitMinutes = ParseInt(v, 0); break;
                        case "require_start": cfg.Options.RequireStart = ParseBool(v, true); break;
                        case "require_finish": cfg.Options.RequireFinish = ParseBool(v, true); break;
                        case "penalty_per_error_sec": cfg.Options.PenaltyPerErrorSec = ParseInt(v, 0); break;
                        case "penalty_start_minute": cfg.Options.PenaltyStartMinute = ParseInt(v, 0); break;
                        case "penalty_per_minute": cfg.Options.PenaltyPerMinute = ParseInt(v, 0); break;
                    }
                }
            }
            return cfg;
        }

        public static int[] ParseCourse(string v)
        {
            List<int> list = new List<int>();
            if (v == null) return list.ToArray();
            string[] parts = v.Split(new char[] { ',', '，', ';', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < parts.Length; i++)
            {
                int n;
                if (int.TryParse(parts[i].Trim(), out n)) list.Add(n);
            }
            return list.ToArray();
        }

        private static int ParseInt(string v, int def)
        {
            int n;
            if (int.TryParse(v, out n)) return n;
            return def;
        }

        private static bool ParseBool(string v, bool def)
        {
            if (v == null) return def;
            v = v.Trim().ToLowerInvariant();
            if (v == "1" || v == "true" || v == "yes" || v == "是") return true;
            if (v == "0" || v == "false" || v == "no" || v == "否") return false;
            return def;
        }
    }

    public class Roster
    {
        public List<Participant> All = new List<Participant>();
        private readonly Dictionary<string, Participant> _byCard = new Dictionary<string, Participant>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Participant> _byDigits = new Dictionary<string, Participant>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _ambiguous = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public static string Normalize(string cardNo)
        {
            if (cardNo == null) return "";
            return cardNo.Replace(" ", "").Replace("\u3000", "").Trim().ToUpperInvariant();
        }

        public static string DigitsOf(string cardNo)
        {
            if (cardNo == null) return "";
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < cardNo.Length; i++)
                if (char.IsDigit(cardNo[i])) sb.Append(cardNo[i]);
            return sb.ToString().TrimStart('0');
        }

        public static Roster Load(string path)
        {
            Roster r = new Roster();
            if (!File.Exists(path)) return r;

            string[] lines = RaceConfig.ReadTextSmart(path).Replace("\r\n", "\n").Replace("\r", "\n").Split('\n');
            bool headerSkipped = false;

            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (line.Length == 0) continue;
                if (line.StartsWith("#")) continue;

                List<string> cols = SplitCsv(line);
                if (cols.Count == 0) continue;

                if (!headerSkipped)
                {
                    headerSkipped = true;
                    string c0 = cols[0].ToLowerInvariant();
                    if (c0.Contains("卡") || c0.Contains("card")) continue;   // 表頭
                }

                Participant p = new Participant();
                p.CardNo = cols.Count > 0 ? cols[0].Trim() : "";
                p.Name = cols.Count > 1 ? cols[1].Trim() : "";
                p.Unit = cols.Count > 2 ? cols[2].Trim() : "";
                p.Group = cols.Count > 3 ? cols[3].Trim() : "";
                p.Bib = cols.Count > 4 ? cols[4].Trim() : "";
                if (p.CardNo.Length == 0) continue;

                r.All.Add(p);
                string key = Normalize(p.CardNo);
                if (!r._byCard.ContainsKey(key)) r._byCard[key] = p;

                string dg = DigitsOf(p.CardNo);
                if (dg.Length > 0)
                {
                    Participant exist;
                    if (r._byDigits.TryGetValue(dg, out exist))
                    {
                        if (!ReferenceEquals(exist, p)) r._ambiguous.Add(dg);
                    }
                    else r._byDigits[dg] = p;
                }
            }
            return r;
        }

        public Participant Find(string cardNo)
        {
            if (cardNo == null) return null;
            string key = Normalize(cardNo);
            Participant p;
            if (_byCard.TryGetValue(key, out p)) return p;

            // 退一步：只比數字部分（名單只填了數字，卡上帶前綴）
            string dg = DigitsOf(key);
            if (dg.Length > 0 && !_ambiguous.Contains(dg) && _byDigits.TryGetValue(dg, out p)) return p;

            return null;
        }

        private static List<string> SplitCsv(string line)
        {
            List<string> res = new List<string>();
            StringBuilder cur = new StringBuilder();
            bool inQuote = false;
            for (int i = 0; i < line.Length; i++)
            {
                char ch = line[i];
                if (ch == '"')
                {
                    if (inQuote && i + 1 < line.Length && line[i + 1] == '"') { cur.Append('"'); i++; }
                    else inQuote = !inQuote;
                }
                else if (ch == ',' && !inQuote) { res.Add(cur.ToString()); cur.Length = 0; }
                else cur.Append(ch);
            }
            res.Add(cur.ToString());
            return res;
        }
    }
}
