using System;
using System.Collections.Generic;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace XhTiming
{
    /// <summary>產生給觀眾端的 JSON（整張榜單）</summary>
    public static class RemoteJson
    {
        public static string Esc(string s)
        {
            if (s == null) return "";
            StringBuilder sb = new StringBuilder(s.Length + 8);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                switch (c)
                {
                    case '\\': sb.Append("\\\\"); break;
                    case '"': sb.Append("\\\""); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 32) sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            return sb.ToString();
        }

        public static string BuildBoardJson(RaceConfig cfg, Scoreboard board)
        {
            MqttConfig m = cfg.Mqtt;
            StringBuilder sb = new StringBuilder();
            sb.Append("{\"type\":\"board\"");
            sb.Append(",\"event\":\"").Append(Esc(cfg.RaceName)).Append("\"");
            sb.Append(",\"format\":\"").Append(Esc(board.FormatName)).Append("\"");
            sb.Append(",\"room\":\"").Append(Esc(m.Room)).Append("\"");
            sb.Append(",\"updated\":\"").Append(DateTime.Now.ToString("HH:mm:ss")).Append("\"");

            int valid = 0;
            for (int i = 0; i < board.Rows.Count; i++) if (board.Rows[i].Valid) valid++;
            sb.Append(",\"total\":").Append(board.Rows.Count);
            sb.Append(",\"valid\":").Append(valid);
            sb.Append(",\"rows\":[");

            int count = 0;
            for (int i = 0; i < board.Rows.Count && count < 120; i++, count++)
            {
                ResultRow r = board.Rows[i];
                if (count > 0) sb.Append(',');
                sb.Append("{\"rank\":").Append(r.Rank);
                sb.Append(",\"bib\":\"").Append(Esc(r.Bib.Length > 0 ? r.Bib : r.CardNo)).Append("\"");
                sb.Append(",\"name\":\"").Append(Esc(m.IncludeName ? r.Name : "")).Append("\"");
                sb.Append(",\"unit\":\"").Append(Esc(m.IncludeUnit ? r.Unit : "")).Append("\"");
                sb.Append(",\"time\":\"").Append(Esc(r.FinalText)).Append("\"");
                sb.Append(",\"valid\":").Append(r.Valid ? "true" : "false");
                sb.Append(",\"reason\":\"").Append(Esc(r.Reason)).Append("\"");
                sb.Append("}");
            }
            sb.Append("]}");
            return sb.ToString();
        }
    }

    /// <summary>極簡 MQTT 3.1.1 publish 客戶端（只用 TcpClient，無外部庫）</summary>
    public class MqttPublisher
    {
        private readonly string _host;
        private readonly int _port;
        private readonly string _topic;
        private readonly string _clientId;
        private readonly int _heartbeatMs;
        private readonly Func<string> _payloadProvider;
        private readonly Action<string> _log;

        private TcpClient _tcp;
        private NetworkStream _ns;
        private volatile bool _running;
        private volatile bool _connected;
        private volatile bool _pending;
        private Thread _thread;
        private DateTime _lastPublish = DateTime.MinValue;
        private string _lastPayload;
        private DateTime _lastPing = DateTime.MinValue;
        private DateTime _lastTry = DateTime.MinValue;
        private readonly object _writeLock = new object();

        public bool Connected { get { return _connected; } }
        public string Topic { get { return _topic; } }

        public MqttPublisher(MqttConfig cfg, Func<string> payloadProvider, Action<string> log)
        {
            _host = string.IsNullOrEmpty(cfg.Broker) ? "broker.emqx.io" : cfg.Broker.Trim();
            _port = cfg.Port > 0 ? cfg.Port : 1883;
            string prefix = string.IsNullOrEmpty(cfg.Prefix) ? "xh/timing" : cfg.Prefix.Trim().TrimEnd('/');
            _topic = prefix + "/" + (string.IsNullOrEmpty(cfg.Room) ? "xh" : cfg.Room.Trim());
            _clientId = "xhtiming-" + Guid.NewGuid().ToString("N").Substring(0, 10);
            _heartbeatMs = Math.Max(2, cfg.HeartbeatSeconds) * 1000;
            _payloadProvider = payloadProvider;
            _log = log;
        }

        public void Start()
        {
            if (_running) return;
            _running = true;
            _thread = new Thread(Loop);
            _thread.IsBackground = true;
            _thread.Start();
        }

        public void Stop()
        {
            _running = false;
            Disconnect();
        }

        /// <summary>呼叫後由背景執行緒於下一次迴圈送出</summary>
        public void PublishNow()
        {
            _pending = true;
        }

        private void Log(string s)
        {
            Action<string> h = _log;
            if (h != null) h(s);
        }

        private void Loop()
        {
            while (_running)
            {
                try
                {
                    if (!_connected)
                    {
                        if ((DateTime.Now - _lastTry).TotalMilliseconds < 2000) { Thread.Sleep(100); continue; }
                        _lastTry = DateTime.Now;
                        Connect();
                        if (_connected)
                        {
                            Log("已連線 " + _host + ":" + _port + "，主題 " + _topic);
                            _pending = true;
                        }
                        else
                        {
                            Thread.Sleep(1500);
                            continue;
                        }
                    }

                    if (_pending)
                    {
                        _pending = false;
                        SendCurrent();
                    }
                    else if ((DateTime.Now - _lastPublish).TotalMilliseconds >= _heartbeatMs)
                    {
                        SendCurrent();
                    }

                    if ((DateTime.Now - _lastPing).TotalSeconds >= 30)
                    {
                        _lastPing = DateTime.Now;
                        WriteRaw(new byte[] { 0xC0, 0x00 });
                    }

                    NetworkStream ns = _ns;
                    if (ns != null && ns.DataAvailable)
                    {
                        byte[] tmp = new byte[512];
                        int n = ns.Read(tmp, 0, tmp.Length);
                        if (n <= 0) Disconnect();
                    }

                    Thread.Sleep(50);
                }
                catch (Exception ex)
                {
                    Log("迴圈錯誤：" + ex.Message);
                    Disconnect();
                    Thread.Sleep(500);
                }
            }
        }

        private void SendCurrent()
        {
            try
            {
                string payload = _payloadProvider != null ? _payloadProvider() : null;
                if (payload == null) return;
                byte[] body = Encoding.UTF8.GetBytes(payload);
                byte[] topic = EncodeString(_topic);
                int remain = topic.Length + body.Length;

                List<byte> pkt = new List<byte>(remain + 6);
                pkt.Add(0x30);
                pkt.AddRange(EncodeVarInt(remain));
                pkt.AddRange(topic);
                pkt.AddRange(body);

                WriteRaw(pkt.ToArray());
                _lastPublish = DateTime.Now;
                if (payload != _lastPayload)
                {
                    _lastPayload = payload;
                    Log("已發送成績榜單（" + body.Length + " bytes）");
                }
            }
            catch (Exception ex)
            {
                Log("發送失敗：" + ex.Message);
                Disconnect();
            }
        }

        private void WriteRaw(byte[] data)
        {
            lock (_writeLock)
            {
                NetworkStream ns = _ns;
                if (ns == null) throw new InvalidOperationException("not connected");
                ns.Write(data, 0, data.Length);
                ns.Flush();
            }
        }

        private void Connect()
        {
            TcpClient tcp = new TcpClient();
            try
            {
                IAsyncResult ar = tcp.BeginConnect(_host, _port, null, null);
                if (!ar.AsyncWaitHandle.WaitOne(3000))
                {
                    tcp.Close();
                    Log("連線逾時 " + _host + ":" + _port);
                    return;
                }
                tcp.EndConnect(ar);
                tcp.NoDelay = true;
                tcp.ReceiveTimeout = 3000;
                tcp.SendTimeout = 3000;

                NetworkStream ns = tcp.GetStream();
                ns.ReadTimeout = 3000;
                ns.WriteTimeout = 3000;

                byte[] connect = BuildConnect();
                ns.Write(connect, 0, connect.Length);
                ns.Flush();

                // 讀 CONNACK（0x20 0x02 ...）
                byte[] ack = new byte[4];
                int got = ReadExact(ns, ack, 4);
                if (got < 4 || ack[0] != 0x20)
                {
                    tcp.Close();
                    Log("broker 沒有正確回應 CONNACK（got=" + got + "）");
                    return;
                }
                if (ack[3] != 0)
                {
                    tcp.Close();
                    Log("broker 拒絕連線，代碼 " + ack[3]);
                    return;
                }

                _tcp = tcp;
                _ns = ns;
                _connected = true;
                _lastPing = DateTime.Now;
            }
            catch (Exception ex)
            {
                try { tcp.Close(); } catch { }
                _connected = false;
                Log("連線失敗：" + ex.Message);
            }
        }

        private static int ReadExact(NetworkStream ns, byte[] buf, int len)
        {
            int total = 0;
            try
            {
                while (total < len)
                {
                    int n = ns.Read(buf, total, len - total);
                    if (n <= 0) break;
                    total += n;
                }
            }
            catch { }
            return total;
        }

        private byte[] BuildConnect()
        {
            byte[] prot = EncodeString("MQTT");
            byte[] cid = EncodeString(_clientId);
            List<byte> vh = new List<byte>();
            vh.AddRange(prot);
            vh.Add(0x04);      // protocol level 4 (3.1.1)
            vh.Add(0x02);      // clean session
            vh.Add(0x00); vh.Add(0x3C);   // keep alive 60s

            int remain = vh.Count + cid.Length;
            List<byte> pkt = new List<byte>();
            pkt.Add(0x10);
            pkt.AddRange(EncodeVarInt(remain));
            pkt.AddRange(vh);
            pkt.AddRange(cid);
            return pkt.ToArray();
        }

        private void Disconnect()
        {
            lock (_writeLock)
            {
                _connected = false;
                try { if (_ns != null) _ns.Close(); } catch { }
                try { if (_tcp != null) _tcp.Close(); } catch { }
                _ns = null;
                _tcp = null;
            }
        }

        private static byte[] EncodeString(string s)
        {
            byte[] b = Encoding.UTF8.GetBytes(s ?? "");
            byte[] r = new byte[2 + b.Length];
            r[0] = (byte)((b.Length >> 8) & 0xFF);
            r[1] = (byte)(b.Length & 0xFF);
            Array.Copy(b, 0, r, 2, b.Length);
            return r;
        }

        private static byte[] EncodeVarInt(int n)
        {
            List<byte> r = new List<byte>();
            do
            {
                byte d = (byte)(n % 128);
                n = n / 128;
                if (n > 0) d |= 128;
                r.Add(d);
            } while (n > 0);
            return r.ToArray();
        }
    }
}
