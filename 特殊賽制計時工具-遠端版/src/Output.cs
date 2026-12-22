using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace XhTiming
{
    public class ResultRow
    {
        public string CardNo = "";
        public string Name = "";
        public string Unit = "";
        public string Group = "";
        public string Bib = "";
        public DateTime ReadAt = DateTime.Now;
        public double Seconds = -1;
        public int PenaltySec;
        public bool Valid;
        public string Reason = "";
        public int Score;
        public string PunchText = "";
        public string StartText = "";
        public string FinishText = "";
        public bool Matched;
        public int Rank;

        public double FinalSeconds { get { return Seconds < 0 ? -1 : Seconds + PenaltySec; } }

        public string TimeText(double s)
        {
            if (s < 0) return "--:--:--";
            int cs = (int)Math.Round(s * 100);
            return CardData.TimeText(cs);
        }

        public string FinalText { get { return TimeText(FinalSeconds); } }
        public string RawText { get { return TimeText(Seconds); } }
    }

    public enum ReplacePolicy { Best, Latest, First }

    public class Scoreboard
    {
        public string RaceName = "";
        public string FormatName = "";
        public string StatusText = "";
        public ReplacePolicy Policy = ReplacePolicy.Best;
        public List<ResultRow> Rows = new List<ResultRow>();
        public List<ResultRow> Recent = new List<ResultRow>();

        public ResultRow Find(string cardNo)
        {
            for (int i = 0; i < Rows.Count; i++)
                if (string.Equals(Rows[i].CardNo, cardNo, StringComparison.OrdinalIgnoreCase)) return Rows[i];
            return null;
        }

        private static bool Better(ResultRow a, ResultRow b)
        {
            if (a.Valid != b.Valid) return a.Valid;
            if (a.Score != b.Score) return a.Score > b.Score;
            double fa = a.FinalSeconds, fb = b.FinalSeconds;
            if (fa < 0) return false;
            if (fb < 0) return true;
            return fa < fb;
        }

        /// <summary>清空目前所有成績（清除所有記錄用）</summary>
        public void Clear()
        {
            Rows.Clear();
            Recent.Clear();
        }

        /// <summary>加入或依策略取代既有一筆，回傳 true 表示榜單有變動</summary>
        public bool Add(ResultRow row)
        {
            ResultRow old = Find(row.CardNo);
            if (old == null)
            {
                Rows.Add(row);
            }
            else
            {
                bool replace;
                if (Policy == ReplacePolicy.Latest) replace = true;
                else if (Policy == ReplacePolicy.First) replace = false;
                else replace = Better(row, old);

                if (!replace) return false;
                row.ReadAt = DateTime.Now;
                Rows[Rows.IndexOf(old)] = row;
                old = row;
            }
            Recent.Insert(0, row);
            if (Recent.Count > 12) Recent.RemoveAt(Recent.Count - 1);
            ReRank();
            return true;
        }

        public void ReRank()
        {
            List<ResultRow> valid = new List<ResultRow>();
            List<ResultRow> invalid = new List<ResultRow>();
            for (int i = 0; i < Rows.Count; i++)
            {
                if (Rows[i].Valid) valid.Add(Rows[i]); else invalid.Add(Rows[i]);
            }
            valid.Sort(CompareRun);
            for (int i = 0; i < valid.Count; i++) valid[i].Rank = i + 1;
            for (int i = 0; i < invalid.Count; i++) invalid[i].Rank = 0;

            List<ResultRow> all = new List<ResultRow>();
            all.AddRange(valid);
            all.AddRange(invalid);
            Rows = all;
        }

        private static int CompareRun(ResultRow a, ResultRow b)
        {
            if (a.Score != b.Score) return b.Score.CompareTo(a.Score);
            double fa = a.FinalSeconds, fb = b.FinalSeconds;
            if (fa < 0 && fb < 0) return 0;
            if (fa < 0) return 1;
            if (fb < 0) return -1;
            return fa.CompareTo(fb);
        }

        public string RankOf(ResultRow r)
        {
            return r.Valid ? r.Rank.ToString() : "-";
        }

        // ---------------- CSV ----------------

        public void WriteCsv(string path)
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("名次,卡號,姓名,單位,組別,號碼布,起點,終點,用時,罰時(秒),最終用時,分數,有效性,原因,打點順序,讀取時間");
            for (int i = 0; i < Rows.Count; i++)
            {
                ResultRow r = Rows[i];
                sb.Append(Csv(RankOf(r))).Append(',');
                sb.Append(Csv(r.CardNo)).Append(',');
                sb.Append(Csv(r.Name)).Append(',');
                sb.Append(Csv(r.Unit)).Append(',');
                sb.Append(Csv(r.Group)).Append(',');
                sb.Append(Csv(r.Bib)).Append(',');
                sb.Append(Csv(r.StartText)).Append(',');
                sb.Append(Csv(r.FinishText)).Append(',');
                sb.Append(Csv(r.RawText)).Append(',');
                sb.Append(r.PenaltySec).Append(',');
                sb.Append(Csv(r.FinalText)).Append(',');
                sb.Append(r.Score).Append(',');
                sb.Append(r.Valid ? "有效" : "無效").Append(',');
                sb.Append(Csv(r.Reason)).Append(',');
                sb.Append(Csv(r.PunchText)).Append(',');
                sb.Append(Csv(r.ReadAt.ToString("HH:mm:ss")));
                sb.AppendLine();
            }
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
        }

        private static string Csv(string s)
        {
            if (s == null) return "";
            if (s.IndexOf(',') >= 0 || s.IndexOf('"') >= 0 || s.IndexOf('\n') >= 0)
                return "\"" + s.Replace("\"", "\"\"") + "\"";
            return s;
        }

        // ---------------- HTML 公告 ----------------

        public static string H(string s)
        {
            if (s == null) return "";
            return s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
        }

        public void WriteHtml(string path, bool refresh)
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("<!DOCTYPE html><html lang=\"zh-Hant\"><head><meta charset=\"utf-8\">");
            if (refresh) sb.AppendLine("<meta http-equiv=\"refresh\" content=\"2\">");
            sb.AppendLine("<title>" + H(RaceName) + " - 即時成績</title>");
            sb.AppendLine("<style>");
            sb.AppendLine("body{font-family:'Microsoft JhengHei','PingFang TC',sans-serif;background:#0f1115;color:#eaeaea;margin:0;padding:18px 26px;}");
            sb.AppendLine("h1{font-size:34px;margin:0 0 4px 0;letter-spacing:2px;}");
            sb.AppendLine(".sub{color:#8b93a7;font-size:16px;margin-bottom:14px;}");
            sb.AppendLine("table{width:100%;border-collapse:collapse;font-size:30px;}");
            sb.AppendLine("th{text-align:left;color:#8b93a7;font-weight:normal;font-size:18px;border-bottom:2px solid #2a2f3a;padding:6px 10px;}");
            sb.AppendLine("td{padding:8px 10px;border-bottom:1px solid #1e232c;}");
            sb.AppendLine("tr.ok td{color:#eaeaea;} tr.bad td{color:#7d8492;}");
            sb.AppendLine("tr.top1 td{background:#1d2a1f;color:#9ff0a8;font-weight:bold;}");
            sb.AppendLine(".t{font-variant-numeric:tabular-nums;font-family:Consolas,monospace;}");
            sb.AppendLine(".badge{font-size:16px;padding:2px 8px;border-radius:10px;background:#2a2f3a;color:#9aa3b2;}");
            sb.AppendLine(".ok .badge{background:#1f3a26;color:#8fe39a;} .bad .badge{background:#3a1f22;color:#f09a9a;}");
            sb.AppendLine(".foot{margin-top:16px;color:#5d6474;font-size:14px;}");
            sb.AppendLine(".recent{margin-top:22px;font-size:18px;color:#9aa3b2;}");
            sb.AppendLine(".topbar{position:fixed;top:14px;right:18px;z-index:10;}");
            sb.AppendLine(".topbar a{display:inline-block;color:#eaeaea;background:#2a2f3a;padding:8px 14px;border-radius:8px;text-decoration:none;font-size:16px;}");
            sb.AppendLine(".topbar a:hover{background:#3a4150;}");
            sb.AppendLine("</style></head><body>");
            sb.AppendLine("<div class=\"topbar\"><a id=\"settingsLink\" href=\"/\" target=\"_blank\" onclick=\"this.href=(location.protocol.indexOf('http')===0?location.origin+'/':'http://127.0.0.1:8765/')\">⚙ 設定</a></div>");
            sb.AppendLine("<h1>" + H(RaceName) + "</h1>");
            sb.AppendLine("<div class=\"sub\">賽制：" + H(FormatName) + "　|　有效 " +
                          CountValid() + " / " + Rows.Count + "　|　更新 " + DateTime.Now.ToString("HH:mm:ss") +
                          (StatusText.Length > 0 ? "　|　" + H(StatusText) : "") + "</div>");
            sb.AppendLine("<table><tr><th style=\"width:90px\">名次</th><th style=\"width:120px\">號碼布</th><th>姓名</th><th>單位</th>" +
                          "<th style=\"width:200px\">最終用時</th><th style=\"width:130px\">罰時</th><th style=\"width:170px\">狀態</th></tr>");

            for (int i = 0; i < Rows.Count && i < 60; i++)
            {
                ResultRow r = Rows[i];
                string cls = r.Valid ? (r.Rank == 1 ? "ok top1" : "ok") : "bad";
                sb.Append("<tr class=\"" + cls + "\"><td class=\"t\">" + RankOf(r) + "</td>");
                sb.Append("<td>" + H(r.Bib.Length > 0 ? r.Bib : r.CardNo) + "</td>");
                sb.Append("<td>" + H(r.Name.Length > 0 ? r.Name : "（未匹配名單）") + "</td>");
                sb.Append("<td>" + H(r.Unit) + "</td>");
                sb.Append("<td class=\"t\">" + H(r.FinalText) + "</td>");
                sb.Append("<td class=\"t\">" + (r.PenaltySec > 0 ? "+" + r.PenaltySec + "s" : "") + "</td>");
                sb.Append("<td><span class=\"badge\">" + (r.Valid ? "有效" : H(r.Reason)) + "</span></td></tr>");
            }
            sb.AppendLine("</table>");

            if (Recent.Count > 0)
            {
                sb.AppendLine("<div class=\"recent\">最近打卡：");
                for (int i = 0; i < Recent.Count && i < 6; i++)
                {
                    ResultRow r = Recent[i];
                    if (i > 0) sb.Append("　·　");
                    sb.Append(H(r.Name.Length > 0 ? r.Name : r.CardNo));
                    sb.Append(" <span class=\"t\">" + H(r.FinalText) + "</span>");
                    if (!r.Valid) sb.Append("（" + H(r.Reason) + "）");
                }
                sb.AppendLine("</div>");
            }

            sb.AppendLine("<div class=\"foot\">本頁每 2 秒自動刷新 · 若畫面未更新請按 F5 · 成績以最終公告為準</div>");
            sb.AppendLine("</body></html>");
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
        }

        private int CountValid()
        {
            int n = 0;
            for (int i = 0; i < Rows.Count; i++) if (Rows[i].Valid) n++;
            return n;
        }

        public void PrintConsoleTop(int n)
        {
            Console.WriteLine();
            Console.WriteLine("── 目前前 " + n + " 名 ─────────────────────────────");
            int shown = 0;
            for (int i = 0; i < Rows.Count && shown < n; i++)
            {
                ResultRow r = Rows[i];
                if (!r.Valid) continue;
                Console.WriteLine(string.Format("  {0,3}. {1,-12} {2,-10} {3}",
                    r.Rank, Trim(r.Bib.Length > 0 ? r.Bib : r.CardNo, 12),
                    Trim(r.Name.Length > 0 ? r.Name : "?", 10), r.FinalText));
                shown++;
            }
            Console.WriteLine("───────────────────────────────────────────────");
        }

        public static string Trim(string s, int n)
        {
            if (s == null) return "";
            if (s.Length <= n) return s;
            return s.Substring(0, n);
        }
    }
}
