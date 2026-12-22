using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace XhTiming
{
    public static class Demo
    {
        private static void Set24(byte[] d, int o, int v)
        {
            d[o] = (byte)((v >> 16) & 0xFF);
            d[o + 1] = (byte)((v >> 8) & 0xFF);
            d[o + 2] = (byte)(v & 0xFF);
        }

        private static byte[] BasePacket(int total, int records, string prefix, int number,
                                         string name, string unit, int clear, int start, int finish)
        {
            byte[] d = new byte[66];
            d[0] = (byte)total;
            d[1] = 1;
            byte[] pb = Encoding.GetEncoding(936).GetBytes(prefix == null ? "" : prefix);
            d[2] = (byte)pb.Length;
            Array.Copy(pb, 0, d, 3, Math.Min(pb.Length, 10));
            string numText = number.ToString().PadLeft(4, '0');
            d[13] = (byte)numText.Length;
            Set24(d, 14, number);
            byte[] nb = Encoding.GetEncoding(936).GetBytes(name == null ? "" : name);
            d[18] = (byte)nb.Length;
            Array.Copy(nb, 0, d, 19, Math.Min(nb.Length, 14));
            byte[] ub = Encoding.GetEncoding(936).GetBytes(unit == null ? "" : unit);
            d[34] = (byte)ub.Length;
            Array.Copy(ub, 0, d, 35, Math.Min(ub.Length, 14));
            d[51] = (byte)records;
            Set24(d, 56, clear);
            Set24(d, 59, start);
            Set24(d, 62, finish);
            return d;
        }

        private static byte[] PunchPacket(int total, int num, int[] points, int startCs, int stepCs)
        {
            byte[] d = new byte[66];
            d[0] = (byte)total;
            d[1] = (byte)num;
            int baseIdx = (num - 2) * 16;
            for (int i = 0; i < 16; i++)
            {
                int idx = baseIdx + i;
                if (idx >= points.Length) break;
                int o = 2 + i * 4;
                d[o] = (byte)points[idx];
                Set24(d, o + 1, startCs + (idx + 1) * stepCs);
            }
            return d;
        }

        /// <summary>把一張卡組成串口位元組（首包 + N 個打點包）</summary>
        public static byte[] Encode(string prefix, int number, string name, string unit,
                                    int[] points, int clearCs, int startCs, int finishCs)
        {
            List<byte> outp = new List<byte>();
            int packets = 1 + (int)Math.Ceiling(points.Length / 16.0);
            if (packets < 2) packets = 2;

            byte[] b = BasePacket(packets, points.Length, prefix, number, name, unit, clearCs, startCs, finishCs);
            outp.AddRange(ProtocolManager.BuildFrame(ProtocolManager.CMD_RECORD, b, 66));

            for (int p = 2; p <= packets; p++)
            {
                byte[] pp = PunchPacket(packets, p, points, startCs, 6000);
                outp.AddRange(ProtocolManager.BuildFrame(ProtocolManager.CMD_RECORD, pp, 66));
            }
            return outp.ToArray();
        }

        public class DemoCase
        {
            public string Prefix = "煋火A";
            public int Number;
            public string Name = "";
            public string Unit = "";
            public int[] Points = new int[0];
            public int StartCs = 8 * 360000;
            public int FinishCs = 8 * 360000;
            public bool NoStart;
            public bool NoFinish;
        }

        private static DemoCase MkCase(int num, string name, string unit, int[] points,
                                       int startOffsetSec, int durationMin)
        {
            DemoCase d = new DemoCase();
            d.Number = num;
            d.Name = name;
            d.Unit = unit;
            d.Points = points;
            d.StartCs = 8 * 360000 + startOffsetSec * 100;
            d.FinishCs = d.StartCs + durationMin * 6000;
            return d;
        }

        /// <summary>依目前 race.ini 的 course 產生示範資料（改了點位，示範也會跟著變）</summary>
        public static List<DemoCase> Cases(int[] course)
        {
            int[] c = (course != null && course.Length >= 3)
                ? course
                : new int[] { 31, 32, 33, 34, 35 };

            List<DemoCase> list = new List<DemoCase>();

            // 1) 完全正確
            list.Add(MkCase(1, "張三", "甲乙隊", c, 0, 18));

            // 2) 錯打後打回上一站（有效）
            List<int> p2 = new List<int>();
            p2.Add(c[0]);
            p2.Add(c[2]);
            p2.Add(c[0]);
            for (int i = 1; i < c.Length; i++) p2.Add(c[i]);
            list.Add(MkCase(2, "李四", "甲乙隊", p2.ToArray(), 60, 21));

            // 3) 錯打未回補（無效）
            List<int> p3 = new List<int>();
            p3.Add(c[0]);
            p3.Add(c[2]);
            for (int i = 1; i < c.Length; i++) p3.Add(c[i]);
            list.Add(MkCase(3, "王五", "丙丁隊", p3.ToArray(), 120, 19));

            // 4) 漏點（無效）
            List<int> p4 = new List<int>();
            for (int i = 0; i < c.Length; i++)
                if (i != 2) p4.Add(c[i]);
            list.Add(MkCase(4, "趙六", "丙丁隊", p4.ToArray(), 180, 17));

            // 5) 最快（有效）
            list.Add(MkCase(5, "陳七", "戊己隊", c, 240, 15));

            // 6) 缺終點（無效）
            DemoCase c6 = MkCase(6, "林八", "戊己隊", c, 300, 0);
            c6.FinishCs = 0;
            c6.NoFinish = true;
            list.Add(c6);

            // 7) 名單外
            list.Add(MkCase(99, "（名單外）", "", c, 360, 20));

            return list;
        }

        public static void WriteReplay(string path, int[] course)
        {
            List<byte> all = new List<byte>();
            List<DemoCase> cs = Cases(course);
            for (int i = 0; i < cs.Count; i++)
            {
                DemoCase c = cs[i];
                all.AddRange(Encode(c.Prefix, c.Number, c.Name, c.Unit, c.Points,
                    2870000, c.StartCs, c.FinishCs));
            }
            File.WriteAllBytes(path, all.ToArray());
            Console.WriteLine("已產生重播檔：" + Path.GetFullPath(path) + "（" + all.Count + " bytes）");
        }

        public static void Run(RaceConfig cfg, Roster roster, IRaceFormat fmt, Scoreboard board,
                               string csvPath, string htmlPath, bool refresh)
        {
            List<DemoCase> cs = Cases(cfg.Course);
            for (int i = 0; i < cs.Count; i++)
            {
                DemoCase c = cs[i];
                CardData card = new CardData();
                card.CardNo = c.Prefix + c.Number.ToString().PadLeft(4, '0');
                card.Name = c.Name;
                card.Unit = c.Unit;
                card.Start = c.NoStart ? 0 : c.StartCs;
                card.Finish = c.NoFinish ? 0 : c.FinishCs;
                card.Clear = 2870000;
                card.Records = c.Points.Length;
                for (int k = 0; k < c.Points.Length; k++)
                    card.Punches.Add(new Punch(c.Points[k], c.StartCs + (k + 1) * 6000));

                ResultRow row = new ResultRow();
                row.CardNo = card.CardNo;
                row.StartText = CardData.TimeText(card.Start);
                row.FinishText = CardData.TimeText(card.Finish);
                row.PunchText = card.PunchList();

                Participant p = roster.Find(card.CardNo);
                if (p != null)
                {
                    row.Matched = true;
                    row.Name = p.Name; row.Unit = p.Unit; row.Group = p.Group; row.Bib = p.Bib;
                }
                else
                {
                    row.Name = card.Name; row.Unit = card.Unit;
                }

                EvalResult ev = fmt.Evaluate(cfg.Course, card, cfg.Options);
                row.Valid = ev.Valid; row.Reason = ev.Reason;
                row.Seconds = ev.Seconds; row.PenaltySec = ev.PenaltySec; row.Score = ev.Score;

                board.Add(row);
                Console.WriteLine(string.Format("  {0,-12} {1,-8} {2}  {3}",
                    row.CardNo, row.Name, row.FinalText, row.Valid ? "有效" : "無效 - " + row.Reason));
            }
            board.WriteCsv(csvPath);
            board.WriteHtml(htmlPath, false);
            Console.WriteLine();
            Console.WriteLine("已產生：" + Path.GetFullPath(csvPath));
            Console.WriteLine("已產生：" + Path.GetFullPath(htmlPath));
        }
    }
}
