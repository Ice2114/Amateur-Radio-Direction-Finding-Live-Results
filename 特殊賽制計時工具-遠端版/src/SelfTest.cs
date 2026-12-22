using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace XhTiming
{
    public static class SelfTest
    {
        private static int _pass;
        private static int _fail;

        private static void Check(string name, bool ok, string detail)
        {
            if (ok) { _pass++; Console.WriteLine("  PASS  " + name); }
            else { _fail++; Console.WriteLine("  FAIL  " + name + (detail != null ? "  -> " + detail : "")); }
        }

        private static void Set24(byte[] d, int o, int v)
        {
            d[o] = (byte)((v >> 16) & 0xFF);
            d[o + 1] = (byte)((v >> 8) & 0xFF);
            d[o + 2] = (byte)(v & 0xFF);
        }

        private static byte[] BasePacket(int total, int records, int clear, int start, int finish)
        {
            byte[] d = new byte[66];
            d[0] = (byte)total;
            d[1] = 1;
            d[2] = 1;
            d[3] = (byte)'A';
            d[13] = 4;
            Set24(d, 14, 1);
            d[18] = 4;
            d[19] = (byte)'T'; d[20] = (byte)'E'; d[21] = (byte)'S'; d[22] = (byte)'T';
            d[34] = 4;
            d[35] = (byte)'U'; d[36] = (byte)'N'; d[37] = (byte)'I'; d[38] = (byte)'T';
            d[51] = (byte)records;
            Set24(d, 56, clear);
            Set24(d, 59, start);
            Set24(d, 62, finish);
            return d;
        }

        private static byte[] PunchPacket(int total, int num, int[][] punches)
        {
            byte[] d = new byte[66];
            d[0] = (byte)total;
            d[1] = (byte)num;
            for (int i = 0; i < punches.Length && i < 16; i++)
            {
                int o = 2 + i * 4;
                d[o] = (byte)punches[i][0];
                Set24(d, o + 1, punches[i][1]);
            }
            return d;
        }

        private static CardData BuildCard(int[][] punches)
        {
            ProtocolManager pm = new ProtocolManager();
            CardData got = null;
            pm.CardCompleted += delegate(CardData c) { got = c; };

            byte[] f1 = ProtocolManager.BuildFrame(ProtocolManager.CMD_RECORD,
                BasePacket(2, punches.Length, 2870000, 2880000, 3060000), 66);
            byte[] f2 = ProtocolManager.BuildFrame(ProtocolManager.CMD_RECORD,
                PunchPacket(2, 2, punches), 66);

            pm.Feed(f1, f1.Length);
            pm.Feed(f2, f2.Length);
            return got;
        }

        private static int[][] Mk(int[] points)
        {
            int[][] p = new int[points.Length][];
            for (int i = 0; i < points.Length; i++) p[i] = new int[] { points[i], 2880000 + (i + 1) * 6000 };
            return p;
        }

        public static int Run()
        {
            Console.WriteLine("== 自我測試 ==");

            // 1) 協議：CRC + 首包/尾包解析
            int[][] punches = Mk(new int[] { 31, 33, 31, 32, 33, 34, 35 });
            CardData card = BuildCard(punches);
            Check("解析出卡片", card != null, "CardCompleted 未觸發");
            if (card != null)
            {
                Check("卡號 = A0001", card.CardNo == "A0001", "實際 " + card.CardNo);
                Check("姓名 = TEST", card.Name == "TEST", "實際 " + card.Name);
                Check("單位 = UNIT", card.Unit == "UNIT", "實際 " + card.Unit);
                Check("打點數 = 7", card.Punches.Count == 7, "實際 " + card.Punches.Count);
                Check("第2點 = 33", card.Punches.Count > 1 && card.Punches[1].Point == 33, "");
                Check("用時 = 1800s", Math.Abs(card.ElapsedSeconds() - 1800) < 0.01, "實際 " + card.ElapsedSeconds());
                Check("起點文字 = 08:00:00.00", CardData.TimeText(card.Start) == "08:00:00.00", CardData.TimeText(card.Start));
            }

            // 2) CRC 錯誤應被丟棄
            {
                ProtocolManager pm = new ProtocolManager();
                bool fired = false;
                pm.CardCompleted += delegate(CardData c) { fired = true; };
                byte[] f = ProtocolManager.BuildFrame(ProtocolManager.CMD_RECORD,
                    BasePacket(2, 7, 0, 2880000, 3060000), 66);
                f[f.Length - 1] = (byte)(f[f.Length - 1] ^ 0xFF);   // 破壞 CRC
                pm.Feed(f, f.Length);
                Check("CRC 錯誤不觸發", !fired, "不該觸發");
            }

            // 3) 賽制：個人（嚴格）
            {
                FormatOptions opt = new FormatOptions();
                opt.LimitMinutes = 60;
                IndividualFormat f = new IndividualFormat();
                int[] course = new int[] { 31, 32, 33, 34, 35 };

                EvalResult r1 = f.Evaluate(course, BuildCard(Mk(new int[] { 31, 32, 33, 34, 35 })), opt);
                Check("個人：31,32,33,34,35 有效", r1.Valid, r1.Reason);

                EvalResult r2 = f.Evaluate(course, BuildCard(Mk(new int[] { 31, 33, 32, 33, 34, 35 })), opt);
                Check("個人：1,3,2,3,4,5 無效", !r2.Valid, "應該無效");

                EvalResult r3 = f.Evaluate(course, BuildCard(Mk(new int[] { 31, 33, 31, 32, 33, 34, 35 })), opt);
                Check("個人：有補打仍無效", !r3.Valid, "嚴格模式應無效");
            }

            // 4) 賽制：錯打補打（RESYNC）—— 這就是你要的規則
            {
                FormatOptions opt = new FormatOptions();
                opt.LimitMinutes = 60;
                ResyncFormat f = new ResyncFormat();
                int[] course = new int[] { 31, 32, 33, 34, 35 };

                EvalResult r1 = f.Evaluate(course, BuildCard(Mk(new int[] { 31, 32, 33, 34, 35 })), opt);
                Check("補打：正常順序 有效", r1.Valid, r1.Reason);

                EvalResult r2 = f.Evaluate(course, BuildCard(Mk(new int[] { 31, 33, 32, 33, 34, 35 })), opt);
                Check("補打：1,3,2,3,4,5 無效", !r2.Valid, "應該無效，實際：" + (r2.Valid ? "有效" : r2.Reason));

                EvalResult r3 = f.Evaluate(course, BuildCard(Mk(new int[] { 31, 33, 31, 32, 33, 34, 35 })), opt);
                Check("補打：1,3,1,2,3,4,5 有效", r3.Valid, "應該有效，實際：" + r3.Reason);

                // 錯打後直接打對的下一點（沒回補）→ 仍無效
                EvalResult r4 = f.Evaluate(course, BuildCard(Mk(new int[] { 31, 33, 32, 34, 35 })), opt);
                Check("補打：錯打後未回補仍無效", !r4.Valid, "應該無效");
            }

            // 5) 賽制：積分
            {
                FormatOptions opt = new FormatOptions();
                opt.Prices[31] = 10; opt.Prices[32] = 10; opt.Prices[33] = 20;
                opt.LimitMinutes = 60;
                ScoreFormat f = new ScoreFormat();
                int[] course = new int[] { 31, 32, 33 };
                EvalResult r = f.Evaluate(course, BuildCard(Mk(new int[] { 33, 31, 31, 32 })), opt);
                Check("積分：無序且重複不重計 = 40", r.Valid && r.Score == 40, "實際 " + r.Score);
            }

            // 6) 名單比對（數字後備比對）
            {
                string tmp = Path.Combine(Path.GetTempPath(), "xh_roster_test.csv");
                File.WriteAllText(tmp, "卡號,姓名,單位,組別,號碼布\r\n煋火A0001,張三,甲乙隊,男子組,101\r\n", Encoding.UTF8);
                Roster r = Roster.Load(tmp);
                Participant p1 = r.Find("煋火A0001");
                Participant p2 = r.Find("0001");
                Check("名單：完全比對", p1 != null && p1.Name == "張三", "");
                Check("名單：數字後備比對", p2 != null && p2.Name == "張三", "");
                try { File.Delete(tmp); } catch { }
            }

            // 7) 路線字串解析
            {
                int[] c = RaceConfig.ParseCourse("31,32，33 34;35");
                Check("路線解析 5 點", c.Length == 5 && c[0] == 31 && c[4] == 35, "實際 " + c.Length);
            }

            Console.WriteLine();
            Console.WriteLine(string.Format("結果：{0} 通過，{1} 失敗", _pass, _fail));
            return _fail == 0 ? 0 : 1;
        }
    }
}
