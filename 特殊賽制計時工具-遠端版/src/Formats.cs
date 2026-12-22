using System;
using System.Collections.Generic;
using System.Text;

namespace XhTiming
{
    public class FormatOptions
    {
        public int LimitMinutes = 0;          // 0 = 不限制
        public bool RequireStart = true;
        public bool RequireFinish = true;
        public int PenaltyPerErrorSec = 0;    // 每次「錯打」加罰秒數（本工具擴充，非官方）
        public bool ResyncNeedsPrev = true;   // 錯打後必須打回上一站才能繼續
        public Dictionary<int, int> Prices = new Dictionary<int, int>();   // 積分：點號 -> 分
        public int PenaltyStartMinute = 0;    // 積分：超過此分鐘開始扣分
        public int PenaltyPerMinute = 0;      // 積分：每分鐘扣分
    }

    public class EvalResult
    {
        public bool Valid;
        public string Reason = "";
        public double Seconds = -1;
        public int Score;
        public int PenaltySec;

        public double FinalSeconds
        {
            get { return Seconds < 0 ? Seconds : Seconds + PenaltySec; }
        }
    }

    public interface IRaceFormat
    {
        string Key { get; }
        string Name { get; }
        EvalResult Evaluate(int[] course, CardData card, FormatOptions opt);
    }

    /// <summary>只保留「普通站點」的打卡（排除 21 清除 / 22 核查 / 23 起點 / 24 終點 / 25 路線）</summary>
    public static class PunchFilter
    {
        public static List<Punch> Normal(CardData card)
        {
            List<Punch> list = new List<Punch>();
            for (int i = 0; i < card.Punches.Count; i++)
            {
                int p = card.Punches[i].Point;
                if (p >= 21 && p <= 25) continue;
                list.Add(card.Punches[i]);
            }
            return list;
        }
    }

    internal static class Common
    {
        public static EvalResult Base(CardData card, FormatOptions opt, int[] course)
        {
            EvalResult r = new EvalResult();
            r.Seconds = card.ElapsedSeconds();

            if (opt.RequireStart && card.Start <= 0)
            {
                r.Valid = false; r.Reason = "缺起點"; return r;
            }
            if (opt.RequireFinish && card.Finish <= 0)
            {
                r.Valid = false; r.Reason = "缺終點"; return r;
            }
            if (opt.LimitMinutes > 0 && r.Seconds > opt.LimitMinutes * 60.0)
            {
                r.Valid = false; r.Reason = "超時（限 " + opt.LimitMinutes + " 分）"; return r;
            }
            r.Valid = true;
            return r;
        }
    }

    /// <summary>
    /// 個人賽：嚴格按順序。多打一個點（錯打）即無效；漏點無效。
    /// </summary>
    public class IndividualFormat : IRaceFormat
    {
        public string Key { get { return "individual"; } }
        public string Name { get { return "個人（嚴格順序）"; } }

        public EvalResult Evaluate(int[] course, CardData card, FormatOptions opt)
        {
            if (course == null || course.Length == 0)
            {
                EvalResult empty = new EvalResult();
                empty.Seconds = card.ElapsedSeconds();
                empty.Valid = false;
                empty.Reason = "路線未設定（race.ini 的 course 是空的）";
                return empty;
            }
            EvalResult r = Common.Base(card, opt, course);
            if (!r.Valid) return r;

            List<Punch> ps = PunchFilter.Normal(card);
            int i = 0;
            for (int k = 0; k < ps.Count; k++)
            {
                if (i < course.Length && ps[k].Point == course[i]) { i++; continue; }
                r.Valid = false;
                r.Reason = "錯打 " + ps[k].Point + "（應為 " + (i < course.Length ? course[i].ToString() : "終點") + "）";
                return r;
            }
            if (i < course.Length)
            {
                r.Valid = false;
                r.Reason = "漏打 " + course[i];
            }
            return r;
        }
    }

    /// <summary>
    /// 錯打補打（RESYNC）：
    /// 1,3,2,3,4,5  -> 無效（錯了沒補救）
    /// 1,3,1,2,3,4,5 -> 有效（打回上一站解除錯誤）
    /// </summary>
    public class ResyncFormat : IRaceFormat
    {
        public string Key { get { return "resync"; } }
        public string Name { get { return "錯打補打（需回上一站）"; } }

        public EvalResult Evaluate(int[] course, CardData card, FormatOptions opt)
        {
            if (course == null || course.Length == 0)
            {
                EvalResult empty = new EvalResult();
                empty.Seconds = card.ElapsedSeconds();
                empty.Valid = false;
                empty.Reason = "路線未設定（race.ini 的 course 是空的）";
                return empty;
            }
            EvalResult r = Common.Base(card, opt, course);
            if (!r.Valid) return r;

            List<Punch> ps = PunchFilter.Normal(card);
            int i = 0;
            bool err = false;
            int errPoint = 0;
            int errExpect = 0;
            int errCount = 0;

            for (int k = 0; k < ps.Count; k++)
            {
                int p = ps[k].Point;
                if (err)
                {
                    // 處於錯誤狀態：只能靠「打回上一個」解除，其餘一律忽略
                    if (i > 0 && p == course[i - 1]) { err = false; continue; }
                    continue;
                }
                if (i < course.Length && p == course[i]) { i++; continue; }

                // 錯打（含打了未來的點、打了重複的過去點）
                err = true;
                errPoint = p;
                errExpect = (i < course.Length) ? course[i] : 0;
                errCount++;
                if (opt.PenaltyPerErrorSec > 0) r.PenaltySec += opt.PenaltyPerErrorSec;
            }

            if (err)
            {
                r.Valid = false;
                string prev = (i > 0) ? course[i - 1].ToString() : "起點";
                r.Reason = "錯打 " + errPoint
                           + (errExpect > 0 ? "（應為 " + errExpect + "）" : "")
                           + " 後未打回上一站（" + prev + "）";
                return r;
            }
            if (i < course.Length)
            {
                r.Valid = false;
                r.Reason = "漏打 " + course[i];
                return r;
            }
            if (errCount > 0)
                r.Reason = "有錯打已補救";
            return r;
        }
    }

    /// <summary>
    /// 積分賽：無序，打卡即得分；超時扣分。
    /// </summary>
    public class ScoreFormat : IRaceFormat
    {
        public string Key { get { return "score"; } }
        public string Name { get { return "積分（無序）"; } }

        public EvalResult Evaluate(int[] course, CardData card, FormatOptions opt)
        {
            if (course == null || course.Length == 0)
            {
                EvalResult empty = new EvalResult();
                empty.Seconds = card.ElapsedSeconds();
                empty.Valid = false;
                empty.Reason = "路線未設定（race.ini 的 course 是空的）";
                return empty;
            }
            EvalResult r = Common.Base(card, opt, course);
            if (!r.Valid) return r;

            List<Punch> ps = PunchFilter.Normal(card);
            HashSet<int> hit = new HashSet<int>();
            int score = 0;
            for (int k = 0; k < ps.Count; k++)
            {
                int p = ps[k].Point;
                if (hit.Contains(p)) continue;
                hit.Add(p);
                int price;
                if (opt.Prices.TryGetValue(p, out price)) score += price;
            }
            r.Score = score;

            if (opt.PenaltyPerMinute > 0 && opt.PenaltyStartMinute > 0)
            {
                double over = r.Seconds - opt.PenaltyStartMinute * 60.0;
                if (over > 0)
                {
                    int minutes = (int)Math.Ceiling(over / 60.0);
                    int deduct = minutes * opt.PenaltyPerMinute;
                    r.Score = r.Score - deduct;
                    r.Reason = "超時扣 " + deduct + " 分";
                }
            }
            return r;
        }
    }

    public static class FormatFactory
    {
        public static IRaceFormat Create(string key)
        {
            if (key == null) key = "";
            key = key.Trim().ToLowerInvariant();
            if (key == "individual" || key == "person" || key == "個人") return new IndividualFormat();
            if (key == "score" || key == "積分") return new ScoreFormat();
            if (key == "resync" || key == "錯打補打") return new ResyncFormat();
            throw new ArgumentException("未知賽制：" + key + "（可用 individual / score / resync）");
        }
    }
}
