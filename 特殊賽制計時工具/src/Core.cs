using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace XhTiming
{
    /// <summary>CRC：初值 0xFF、多項式 0xA1（廠商開放指令用）</summary>
    public static class Crc
    {
        public static byte Calc(byte[] data, int offset, int len, byte preset, byte poly)
        {
            byte c = preset;
            for (int i = 0; i < len; i++)
            {
                c ^= data[offset + i];
                for (int b = 0; b < 8; b++)
                {
                    if ((c & 0x80) != 0) c = (byte)((c << 1) ^ poly);
                    else c = (byte)(c << 1);
                }
            }
            return c;
        }
    }

    public class Punch
    {
        public int Point;
        public int Cs;   // 0.01 秒為單位
        public Punch(int point, int cs) { Point = point; Cs = cs; }
    }

    public class CardData
    {
        public string CardNo = "";
        public string Name = "";
        public string Unit = "";
        public int Records;
        public int Clear;    // 清除時刻（cs）
        public int Start;    // 起點時刻（cs）
        public int Finish;   // 終點時刻（cs）
        public string Uid = "";
        public bool Complete;
        public List<Punch> Punches = new List<Punch>();

        public static string TimeText(int cs)
        {
            if (cs <= 0) return "--:--:--";
            int h = cs / 360000;
            int r = cs - h * 360000;
            int m = r / 6000;
            r -= m * 6000;
            int s = r / 100;
            int f = r % 100;
            return string.Format("{0:00}:{1:00}:{2:00}.{3:00}", h, m, s, f);
        }

        /// <summary>用時（秒），跨午夜自動 +24h</summary>
        public double ElapsedSeconds()
        {
            if (Start <= 0 || Finish <= 0) return -1;
            int d = Finish - Start;
            if (d < 0) d += 8640000;   // 24h = 8640000 cs
            return d / 100.0;
        }

        public string PunchList()
        {
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < Punches.Count; i++)
            {
                if (i > 0) sb.Append(" ");
                sb.Append(Punches[i].Point);
            }
            return sb.ToString();
        }
    }

    /// <summary>
    /// 主站串口協議：AB BA | len | cmd | 3B | data[len] | CRC
    /// </summary>
    public class ProtocolManager
    {
        public const byte HEAD1 = 0xAB;
        public const byte HEAD2 = 0xBA;
        public const byte CMD_RECORD = 0xA0;      // 主站上傳成績
        public const byte CMD_WRITE_CARD = 0xB4;  // 寫卡（姓名/單位）
        public const byte CMD_MASTER_TYPE = 0xB6; // 改主站類型
        public const byte CMD_CONNECT = 0xB9;     // 主站連接

        public const byte MODE_NORMAL = 0;
        public const byte MODE_OFFLINE = 1;
        public const byte MODE_ONLINE = 2;
        public const byte MODE_NEWCARD = 3;
        public const byte MODE_TIME = 4;

        private readonly List<byte> _buf = new List<byte>(8192);
        private CardData _card;
        private int _total;
        private int _received;

        public event Action<CardData> CardCompleted;
        public event Action<string> LogLine;

        public int DroppedBytes;

        private void Log(string s)
        {
            Action<string> h = LogLine;
            if (h != null) h(s);
        }

        public static byte[] BuildFrame(byte cmd, byte[] data, int len)
        {
            byte[] frame = new byte[len + 8];
            frame[0] = HEAD1;
            frame[1] = HEAD2;
            frame[2] = (byte)len;
            frame[3] = cmd;
            frame[4] = 0; frame[5] = 0; frame[6] = 0;      // 隨機數（本工具固定 0）
            if (len > 0 && data != null) Array.Copy(data, 0, frame, 7, len);
            // CRC 範圍：cmd + 3B + data
            frame[len + 7] = Crc.Calc(frame, 3, len + 4, 0xFF, 0xA1);
            return frame;
        }

        public void Feed(byte[] data, int count)
        {
            for (int i = 0; i < count; i++) _buf.Add(data[i]);

            while (true)
            {
                // 找幀頭
                int start = -1;
                for (int i = 0; i + 1 < _buf.Count; i++)
                {
                    if (_buf[i] == HEAD1 && _buf[i + 1] == HEAD2) { start = i; break; }
                }
                if (start < 0)
                {
                    if (_buf.Count > 0) { DroppedBytes += _buf.Count; _buf.Clear(); }
                    return;
                }
                if (start > 0)
                {
                    DroppedBytes += start;
                    _buf.RemoveRange(0, start);
                }

                if (_buf.Count < 3) return;
                int len = _buf[2];
                int total = len + 8;
                if (total > 2048) { _buf.RemoveRange(0, 1); continue; }  // 長度異常，丟 1 byte 重找
                if (_buf.Count < total) return;

                byte[] frame = _buf.GetRange(0, total).ToArray();
                _buf.RemoveRange(0, total);

                byte crc = Crc.Calc(frame, 3, len + 4, 0xFF, 0xA1);
                if (crc != frame[total - 1])
                {
                    Log("CRC 錯誤，丟棄一幀 len=" + len);
                    continue;
                }

                byte cmd = frame[3];
                if (cmd == CMD_RECORD) HandleRecord(frame, len);
            }
        }

        private static int ToInt24(byte[] b, int o)
        {
            return b[o] * 65536 + b[o + 1] * 256 + b[o + 2];
        }

        private static string Gbk(byte[] b, int o, int len)
        {
            if (len <= 0) return "";
            if (o + len > b.Length) len = b.Length - o;
            if (len <= 0) return "";
            try { return Encoding.GetEncoding(936).GetString(b, o, len).Trim('\0', ' '); }
            catch { return ""; }
        }

        private void HandleRecord(byte[] frame, int len)
        {
            if (len < 4) return;
            byte[] d = new byte[len];
            Array.Copy(frame, 7, d, 0, len);

            int num = d[1];

            if (num == 1)
            {
                _card = new CardData();
                _total = d[0];
                _received = 1;
                _card.Records = d[51];

                int plen = d[2];
                _card.CardNo = Gbk(d, 3, plen) + ToInt24(d, 14).ToString().PadLeft(d[13], '0');
                int nlen = d[18];
                _card.Name = Gbk(d, 19, nlen);
                int ulen = d[34];
                _card.Unit = Gbk(d, 35, ulen);
                _card.Clear = ToInt24(d, 56);
                _card.Start = ToInt24(d, 59);
                _card.Finish = ToInt24(d, 62);

                if (_total <= 1) FinishCard();
                return;
            }

            if (_card == null) return;   // 沒收到首包，忽略

            _received++;
            int baseIndex = (num - 2) * 16;
            for (int i = 0; i < 16; i++)
            {
                int o = 2 + i * 4;
                if (o + 3 >= d.Length) break;
                int pt = d[o];
                if (pt == 0xFF) continue;             // 空槽
                int cs = ToInt24(d, o + 1);
                if (cs <= 0) continue;
                _card.Punches.Add(new Punch(pt, cs));
            }

            // 尾包：num == total（最後一包資料區為 4 位元組 UID）
            if (num >= _total) FinishCard();
            else if (_card.Punches.Count >= _card.Records && _card.Records > 0 && _received > 1 && (num - 2) * 16 + 16 >= _card.Records)
            {
                // 已收滿記錄數但仍未收到尾包 → 也視為結束
                FinishCard();
            }
        }

        private void FinishCard()
        {
            if (_card == null) return;
            _card.Complete = true;
            CardData c = _card;
            _card = null;
            _total = 0;
            _received = 0;
            Action<CardData> h = CardCompleted;
            if (h != null) h(c);
        }

        public void Reset()
        {
            _buf.Clear();
            _card = null;
            _total = 0;
            _received = 0;
        }
    }
}
