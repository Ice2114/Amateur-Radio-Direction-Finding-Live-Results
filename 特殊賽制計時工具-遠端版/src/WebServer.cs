using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace XhTiming
{
    /// <summary>
    /// 極簡 HTTP 伺服器（只用 TcpListener，不需要系統管理員權限）
    /// GET  /              設定頁（改順序、改名單）
    /// POST /save          儲存賽事設定 → race.ini
    /// POST /roster        儲存名單 → roster.csv
    /// GET  /roster.csv    下載名單
    /// GET  /template.csv  下載名單範本
    /// GET  /results       公告頁
    /// </summary>
    public class WebServer
    {
        private TcpListener _listener;
        private Thread _thread;
        private volatile bool _running;
        private readonly SettingsStore _store;

        public int Port { get; private set; }
        public string Url { get { return "http://127.0.0.1:" + Port + "/"; } }

        public WebServer(SettingsStore store, int preferredPort)
        {
            _store = store;
            Port = preferredPort;
        }

        public bool Start()
        {
            for (int p = Port; p < Port + 12; p++)
            {
                try
                {
                    TcpListener l = new TcpListener(IPAddress.Loopback, p);
                    l.Start();
                    _listener = l;
                    Port = p;
                    _running = true;
                    _thread = new Thread(AcceptLoop);
                    _thread.IsBackground = true;
                    _thread.Start();
                    return true;
                }
                catch { }
            }
            return false;
        }

        public void Stop()
        {
            _running = false;
            try { if (_listener != null) _listener.Stop(); } catch { }
        }

        private void AcceptLoop()
        {
            while (_running)
            {
                try
                {
                    TcpClient c = _listener.AcceptTcpClient();
                    ThreadPool.QueueUserWorkItem(delegate(object o) { Handle((TcpClient)o); }, c);
                }
                catch { break; }
            }
        }

        private static int FindHeaderEnd(byte[] b, int total)
        {
            for (int i = 0; i + 3 < total; i++)
                if (b[i] == 13 && b[i + 1] == 10 && b[i + 2] == 13 && b[i + 3] == 10) return i;
            return -1;
        }

        private void Handle(TcpClient client)
        {
            try
            {
                using (client)
                using (NetworkStream ns = client.GetStream())
                {
                    ns.ReadTimeout = 4000;
                    byte[] buf = new byte[131072];
                    int total = 0;
                    int headerEnd = -1;

                    while (total < buf.Length)
                    {
                        int n = ns.Read(buf, total, buf.Length - total);
                        if (n <= 0) break;
                        total += n;
                        headerEnd = FindHeaderEnd(buf, total);
                        if (headerEnd >= 0) break;
                    }
                    if (headerEnd < 0) return;

                    string head = Encoding.ASCII.GetString(buf, 0, headerEnd);
                    string[] lines = head.Split(new string[] { "\r\n" }, StringSplitOptions.None);
                    string[] first = lines[0].Split(' ');
                    string method = first.Length > 0 ? first[0].ToUpperInvariant() : "";
                    string path = first.Length > 1 ? first[1] : "/";

                    int contentLength = 0;
                    for (int i = 1; i < lines.Length; i++)
                    {
                        if (lines[i].StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                        {
                            int.TryParse(lines[i].Substring(15).Trim(), out contentLength);
                        }
                    }

                    int bodyStart = headerEnd + 4;
                    int have = total - bodyStart;
                    if (have < 0) have = 0;
                    if (contentLength > 4 * 1024 * 1024) contentLength = 0;

                    MemoryStream body = new MemoryStream();
                    if (have > 0) body.Write(buf, bodyStart, have);
                    while (body.Length < contentLength)
                    {
                        int n = ns.Read(buf, 0, buf.Length);
                        if (n <= 0) break;
                        body.Write(buf, 0, n);
                    }
                    string bodyText = Encoding.UTF8.GetString(body.ToArray());

                    if (method == "GET")
                    {
                        if (path == "/" || path.StartsWith("/?")) SendHtml(ns, Page());
                        else if (path == "/results")
                        {
                            if (File.Exists(_store.HtmlPath)) SendFile(ns, _store.HtmlPath, "text/html; charset=utf-8", false);
                            else SendHtml(ns, "<p>尚未產生公告頁（比賽還沒開始讀卡）</p>");
                        }
                        else if (path.StartsWith("/roster.csv")) SendCsv(ns, _store.RosterText());
                        else if (path.StartsWith("/template.csv")) SendCsv(ns, _store.RosterTemplate());
                        else if (path.StartsWith("/viewer"))
                        {
                            string vp = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(_store.ConfigPath)), "viewer.html");
                            if (File.Exists(vp)) SendFile(ns, vp, "text/html; charset=utf-8", false);
                            else Send404(ns);
                        }
                        else Send404(ns);
                    }
                    else if (method == "POST" && path == "/save")
                    {
                        Dictionary<string, string> form = ParseForm(bodyText);
                        bool restart = false;
                        string rv;
                        if (form.TryGetValue("restart", out rv) && rv == "1") restart = true;
                        HandleSave(form);
                        if (restart)
                        {
                            SendHtml(ns, "<!DOCTYPE html><html><head><meta charset=\"utf-8\"><title>重新啟動</title></head>" +
                                         "<body style=\"font-family:sans-serif;padding:40px;text-align:center\"><h2>設定已儲存</h2>" +
                                         "<p>正在重新啟動程式，請稍候…</p></body></html>");
                            Thread t = new Thread(delegate()
                            {
                                Thread.Sleep(700);
                                if (_store != null) _store.RequestRestart();
                            });
                            t.IsBackground = true;
                            t.Start();
                        }
                        else Redirect(ns, "/");
                    }
                    else if (method == "POST" && path == "/clear")
                    {
                        if (_store != null) _store.RequestClear();
                        SendHtml(ns, "<!DOCTYPE html><html><head><meta charset=\"utf-8\"><title>已清除</title></head>" +
                                     "<body style=\"font-family:sans-serif;padding:40px;text-align:center\"><h2>已清除所有記錄</h2>" +
                                     "<p><a href=\"/\">返回設定頁</a></p></body></html>");
                    }
                    else if (method == "POST" && path == "/roster")
                    {
                        Dictionary<string, string> f = ParseForm(bodyText);
                        string csv;
                        if (f.TryGetValue("csv", out csv)) _store.SaveRosterText(csv);
                        Redirect(ns, "/");
                    }
                    else Send404(ns);
                }
            }
            catch { }
        }

        private void HandleSave(Dictionary<string, string> f)
        {
            RaceConfig old = _store.Config;
            RaceConfig cfg = new RaceConfig();
            cfg.RaceName = Get(f, "name", old.RaceName);
            cfg.FormatKey = Get(f, "format", old.FormatKey);

            // 注意：設定頁有兩個表單（賽事設定、遠端播送），各自只送出自己那一半。
            // 沒送出的欄位要保留舊值，否則儲存遠端設定會把 course 清空。
            if (f.ContainsKey("course"))
            {
                int[] parsed = RaceConfig.ParseCourse(f["course"]);
                cfg.Course = parsed.Length > 0 ? parsed : old.Course;
            }
            else
            {
                cfg.Course = old.Course;
            }

            cfg.Options.LimitMinutes = GetInt(f, "limit_min", old.Options.LimitMinutes);
            cfg.Options.RequireStart = GetBool(f, "require_start", old.Options.RequireStart);
            cfg.Options.RequireFinish = GetBool(f, "require_finish", old.Options.RequireFinish);
            cfg.Options.PenaltyPerErrorSec = GetInt(f, "penalty_per_error_sec", old.Options.PenaltyPerErrorSec);
            cfg.Options.PenaltyStartMinute = GetInt(f, "penalty_start_minute", old.Options.PenaltyStartMinute);
            cfg.Options.PenaltyPerMinute = GetInt(f, "penalty_per_minute", old.Options.PenaltyPerMinute);
            cfg.Options.Prices = old.Options.Prices;
            cfg.Raw = old.Raw;

            // 遠端播送設定：只有 MQTT 表單才更新；賽事設定表單不會動到它
            bool mqttForm = f.ContainsKey("mqtt_broker") || f.ContainsKey("mqtt_room") || f.ContainsKey("mqtt_port");
            cfg.Mqtt = new MqttConfig();
            if (mqttForm)
            {
                // checkbox 未勾選時不會送出，所以用 ContainsKey 判斷
                cfg.Mqtt.Enabled = f.ContainsKey("mqtt_enabled");
                cfg.Mqtt.Broker = Get(f, "mqtt_broker", old.Mqtt.Broker);
                cfg.Mqtt.Port = GetInt(f, "mqtt_port", old.Mqtt.Port);
                cfg.Mqtt.Room = Get(f, "mqtt_room", old.Mqtt.Room);
                cfg.Mqtt.Prefix = Get(f, "mqtt_prefix", old.Mqtt.Prefix);
                cfg.Mqtt.HeartbeatSeconds = GetInt(f, "mqtt_heartbeat", old.Mqtt.HeartbeatSeconds);
                cfg.Mqtt.IncludeName = f.ContainsKey("mqtt_include_name");
                cfg.Mqtt.IncludeUnit = f.ContainsKey("mqtt_include_unit");
            }
            else
            {
                cfg.Mqtt.Enabled = old.Mqtt.Enabled;
                cfg.Mqtt.Broker = old.Mqtt.Broker;
                cfg.Mqtt.Port = old.Mqtt.Port;
                cfg.Mqtt.Room = old.Mqtt.Room;
                cfg.Mqtt.Prefix = old.Mqtt.Prefix;
                cfg.Mqtt.HeartbeatSeconds = old.Mqtt.HeartbeatSeconds;
                cfg.Mqtt.IncludeName = old.Mqtt.IncludeName;
                cfg.Mqtt.IncludeUnit = old.Mqtt.IncludeUnit;
            }

            _store.SaveConfig(cfg);
        }

        private static string Get(Dictionary<string, string> f, string k, string def)
        {
            string v;
            if (f.TryGetValue(k, out v)) return v;
            return def;
        }

        private static int GetInt(Dictionary<string, string> f, string k, int def)
        {
            string v;
            int n;
            if (f.TryGetValue(k, out v) && int.TryParse(v, out n)) return n;
            return def;
        }

        private static bool GetBool(Dictionary<string, string> f, string k, bool def)
        {
            string v;
            if (!f.TryGetValue(k, out v)) return def;
            v = v.Trim().ToLowerInvariant();
            if (v == "1" || v == "true" || v == "on" || v == "yes") return true;
            if (v == "0" || v == "false" || v == "no") return false;
            return def;
        }

        private static Dictionary<string, string> ParseForm(string body)
        {
            Dictionary<string, string> d = new Dictionary<string, string>(StringComparer.Ordinal);
            if (string.IsNullOrEmpty(body)) return d;
            string[] pairs = body.Replace("+", " ").Split('&');
            for (int i = 0; i < pairs.Length; i++)
            {
                if (pairs[i].Length == 0) continue;
                int eq = pairs[i].IndexOf('=');
                string k = eq < 0 ? pairs[i] : pairs[i].Substring(0, eq);
                string v = eq < 0 ? "" : pairs[i].Substring(eq + 1);
                try { k = WebUtility.UrlDecode(k); v = WebUtility.UrlDecode(v); } catch { }
                d[k] = v;
            }
            return d;
        }

        // ---------------- 回應 ----------------

        private static void SendHtml(NetworkStream ns, string html)
        {
            Send(ns, "200 OK", "text/html; charset=utf-8", Encoding.UTF8.GetBytes(html), null);
        }

        private static void SendCsv(NetworkStream ns, string csv)
        {
            // 加 BOM 讓 Excel 正確辨識中文
            byte[] body = Encoding.UTF8.GetPreamble();
            byte[] content = Encoding.UTF8.GetBytes(csv ?? "");
            byte[] all = new byte[body.Length + content.Length];
            Array.Copy(body, 0, all, 0, body.Length);
            Array.Copy(content, 0, all, body.Length, content.Length);
            Send(ns, "200 OK", "text/csv; charset=utf-8", all, "attachment; filename=\"roster.csv\"");
        }

        private static void SendFile(NetworkStream ns, string path, string mime, bool attachment)
        {
            byte[] b = File.ReadAllBytes(path);
            Send(ns, "200 OK", mime, b, null);
        }

        private static void Send404(NetworkStream ns)
        {
            Send(ns, "404 Not Found", "text/html; charset=utf-8", Encoding.UTF8.GetBytes("<p>404</p>"), null);
        }

        private static void Redirect(NetworkStream ns, string to)
        {
            string head = "HTTP/1.1 302 Found\r\nLocation: " + to + "\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";
            byte[] b = Encoding.ASCII.GetBytes(head);
            ns.Write(b, 0, b.Length);
        }

        private static void Send(NetworkStream ns, string status, string mime, byte[] body, string disposition)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("HTTP/1.1 ").Append(status).Append("\r\n");
            sb.Append("Content-Type: ").Append(mime).Append("\r\n");
            sb.Append("Content-Length: ").Append(body.Length).Append("\r\n");
            sb.Append("Cache-Control: no-store\r\n");
            if (disposition != null) sb.Append("Content-Disposition: ").Append(disposition).Append("\r\n");
            sb.Append("Connection: close\r\n\r\n");
            byte[] head = Encoding.ASCII.GetBytes(sb.ToString());
            ns.Write(head, 0, head.Length);
            ns.Write(body, 0, body.Length);
            ns.Flush();
        }

        // ---------------- 頁面 ----------------

        private string Page()
        {
            RaceConfig c = _store.Config;
            Roster r = _store.Roster;
            string rosterText = _store.RosterText();
            string course = RaceConfigWriter.JoinCourse(c.Course);
            string fmt = c.FormatKey ?? "resync";

            StringBuilder h = new StringBuilder();
            h.Append("<!DOCTYPE html><html lang=\"zh-Hant\"><head><meta charset=\"utf-8\">");
            h.Append("<meta name=\"viewport\" content=\"width=device-width,initial-scale=1\">");
            h.Append("<title>XhTiming 設定</title><style>");
            h.Append("body{font-family:'Microsoft JhengHei','PingFang TC',sans-serif;max-width:860px;margin:24px auto;padding:0 18px;color:#222;background:#f7f8fa;}");
            h.Append("h1{font-size:26px;margin:0 0 6px;}h2{font-size:20px;margin:26px 0 8px;}");
            h.Append(".sub{color:#667;margin-bottom:16px;font-size:14px;}");
            h.Append("fieldset{border:1px solid #d5dae1;border-radius:8px;padding:14px 16px;background:#fff;margin-bottom:14px;}");
            h.Append("label{display:block;font-size:14px;color:#334;margin:10px 0 4px;}");
            h.Append("input[type=text],input[type=number],select,textarea{width:100%;box-sizing:border-box;padding:8px 10px;font-size:15px;border:1px solid #c3cad4;border-radius:6px;font-family:inherit;}");
            h.Append("textarea{font-family:Consolas,monospace;font-size:13px;line-height:1.5;}");
            h.Append("button{margin-top:14px;padding:9px 20px;font-size:15px;border:0;border-radius:6px;background:#1f6feb;color:#fff;cursor:pointer;}");
            h.Append("button:hover{background:#1a5fd0;}");
            h.Append(".link{display:inline-block;margin:8px 14px 0 0;font-size:14px;}");
            h.Append(".hint{font-size:13px;color:#667;margin-top:6px;}");
            h.Append(".badge{display:inline-block;padding:2px 9px;border-radius:10px;background:#e6f0ff;color:#1f4f9a;font-size:13px;}");
            h.Append("</style></head><body>");

            h.Append("<h1>XhTiming 設定</h1>");
            h.Append("<div class=\"sub\">賽事設定、名單：儲存後立即生效。遠端播送（MQTT）：儲存後會詢問是否立即重啟。</div>");

            h.Append("<div class=\"sub\">目前：<span class=\"badge\">" + WebUtility.HtmlEncode(c.RaceName) + "</span>　名單 ")
             .Append(r.All.Count).Append(" 人　<a class=\"link\" href=\"/results\" target=\"_blank\">開啟公告頁</a></div>");

            // ---- 賽事設定 ----
            h.Append("<form method=\"post\" action=\"/save\"><fieldset>");
            h.Append("<h2>賽事設定</h2>");

            h.Append("<label>賽事名稱</label><input type=\"text\" name=\"name\" value=\"")
             .Append(WebUtility.HtmlEncode(c.RaceName)).Append("\">");

            h.Append("<label>賽制</label><select name=\"format\">");
            AddOption(h, "resync", "錯打補打（需回上一站）", fmt);
            AddOption(h, "individual", "個人（嚴格順序）", fmt);
            AddOption(h, "score", "積分（無序）", fmt);
            h.Append("</select>");

            h.Append("<label>路線點位順序（半角逗號分隔）</label>");
            h.Append("<input type=\"text\" name=\"course\" value=\"").Append(WebUtility.HtmlEncode(course))
             .Append("\" placeholder=\"55,56,57,58,59\">");
            h.Append("<div class=\"hint\">就是選手要按順序打的站點號，例如 <code>55,56,57,58,59</code>。</div>");

            h.Append("<label>有效時間（分鐘，0 = 不限）</label><input type=\"number\" name=\"limit_min\" value=\"")
             .Append(c.Options.LimitMinutes).Append("\">");

            h.Append("<label>每次錯打加罰（秒，0 = 不罰）</label><input type=\"number\" name=\"penalty_per_error_sec\" value=\"")
             .Append(c.Options.PenaltyPerErrorSec).Append("\">");

            h.Append("<label>積分賽：超過幾分鐘開始扣分</label><input type=\"number\" name=\"penalty_start_minute\" value=\"")
             .Append(c.Options.PenaltyStartMinute).Append("\">");
            h.Append("<label>積分賽：每分鐘扣幾分</label><input type=\"number\" name=\"penalty_per_minute\" value=\"")
             .Append(c.Options.PenaltyPerMinute).Append("\">");

            h.Append("<input type=\"hidden\" name=\"require_start\" value=\"").Append(c.Options.RequireStart ? "1" : "0").Append("\">");
            h.Append("<input type=\"hidden\" name=\"require_finish\" value=\"").Append(c.Options.RequireFinish ? "1" : "0").Append("\">");

            h.Append("<button type=\"submit\">儲存設定</button>");
            h.Append("</fieldset></form>");

            // ---- 名單 ----
            h.Append("<form method=\"post\" action=\"/roster\"><fieldset>");
            h.Append("<h2>名單（").Append(r.All.Count).Append(" 人）</h2>");
            h.Append("<div class=\"hint\">每行一人，欄位順序：<b>卡號,姓名,單位,組別,號碼布</b>（表頭那行會自動略過）。存檔後立即生效。</div>");
            h.Append("<label>上傳 CSV 檔（選擇後會自動填入下方，再按「儲存名單」）</label>");
            h.Append("<input type=\"file\" accept=\".csv,.txt\" onchange=\"loadFile(this)\">");
            h.Append("<label>名單內容</label>");
            h.Append("<textarea name=\"csv\" rows=\"14\">").Append(WebUtility.HtmlEncode(rosterText)).Append("</textarea>");
            h.Append("<button type=\"submit\">儲存名單</button>");
            h.Append("<div><a class=\"link\" href=\"/roster.csv\">⬇ 下載目前名單</a>");
            h.Append("<a class=\"link\" href=\"/template.csv\">⬇ 下載名單範本</a></div>");
            h.Append("</fieldset></form>");

            h.Append("</fieldset></form>");

            // ---- 遠端播送（MQTT）----
            MqttConfig mq = c.Mqtt;
            string fullTopic = (string.IsNullOrEmpty(mq.Prefix) ? "xh/timing" : mq.Prefix.Trim().TrimEnd('/')) + "/" +
                               (string.IsNullOrEmpty(mq.Room) ? "xh" : mq.Room.Trim());
            h.Append("<form method=\"post\" action=\"/save\" onsubmit=\"return askRestart(this)\"><fieldset>");
            h.Append("<h2>遠端播送（MQTT）</h2>");
            h.Append("<div class=\"hint\">開啟後，成績每次更新都會發到 MQTT，觀眾用 viewer 網頁輸入同一房間代碼即可觀看。<br>");
            h.Append("<b>注意：儲存後會詢問「現在重啟 / 稍後重啟」；選「現在重啟」才會生效。</b><br>");
            h.Append("目前主題：<code>").Append(WebUtility.HtmlEncode(fullTopic)).Append("</code>");
            h.Append("　·　<a class=\"link\" href=\"/viewer?room=").Append(WebUtility.UrlEncode(mq.Room ?? "")).Append("\" target=\"_blank\">本機觀眾頁</a>");
            h.Append("　·　<a class=\"link\" href=\"/results\" target=\"_blank\">公告頁</a></div>");

            h.Append("<input type=\"hidden\" name=\"restart\" value=\"0\">");
            h.Append("<label><input type=\"checkbox\" name=\"mqtt_enabled\" style=\"width:auto\"")
             .Append(mq.Enabled ? " checked" : "").Append("> 啟用遠端播送</label>");
            h.Append("<label>Broker（MQTT 伺服器）</label><input type=\"text\" name=\"mqtt_broker\" value=\"")
             .Append(WebUtility.HtmlEncode(mq.Broker ?? "")).Append("\">");
            h.Append("<label>Port（1883 = 明文 TCP）</label><input type=\"number\" name=\"mqtt_port\" value=\"")
             .Append(mq.Port).Append("\">");
            h.Append("<label>房間代碼（觀眾輸入同一組即可觀看）</label><input type=\"text\" name=\"mqtt_room\" value=\"")
             .Append(WebUtility.HtmlEncode(mq.Room ?? "")).Append("\">");
            h.Append("<label>主題前綴</label><input type=\"text\" name=\"mqtt_prefix\" value=\"")
             .Append(WebUtility.HtmlEncode(mq.Prefix ?? "")).Append("\">");
            h.Append("<label>心跳秒數（沒有新成績時每隔幾秒重送一次）</label><input type=\"number\" name=\"mqtt_heartbeat\" value=\"")
             .Append(mq.HeartbeatSeconds).Append("\">");
            h.Append("<label><input type=\"checkbox\" name=\"mqtt_include_name\" style=\"width:auto\"")
             .Append(mq.IncludeName ? " checked" : "").Append("> 播送姓名</label>");
            h.Append("<label><input type=\"checkbox\" name=\"mqtt_include_unit\" style=\"width:auto\"")
             .Append(mq.IncludeUnit ? " checked" : "").Append("> 播送單位</label>");
            h.Append("<button type=\"submit\">儲存遠端設定</button>");
            h.Append("</fieldset></form>");

            // ---- 危險區：清除所有記錄 ----
            h.Append("<form method=\"post\" action=\"/clear\" onsubmit=\"return confirm('確定要清除所有記錄嗎？\\n這會清空目前所有成績（本機與遠端），無法復原！')\"><fieldset style=\"border-color:#e0b4b4;background:#fff8f8\">");
            h.Append("<h2 style=\"color:#b03030\">清除所有記錄</h2>");
            h.Append("<div class=\"hint\">清空目前成績榜（本機 CSV / 公告頁 / 遠端播送）。清除後無法復原。</div>");
            h.Append("<button type=\"submit\" style=\"background:#c0392b\">清除所有記錄</button>");
            h.Append("</fieldset></form>");

            // ---- 重啟確認彈窗 ----
            h.Append("<div id=\"restartModal\" style=\"display:none;position:fixed;left:0;top:0;right:0;bottom:0;background:rgba(0,0,0,.45);align-items:center;justify-content:center;z-index:99\">");
            h.Append("<div style=\"background:#fff;padding:22px 24px;border-radius:10px;max-width:430px;box-shadow:0 8px 30px rgba(0,0,0,.3)\">");
            h.Append("<div style=\"font-size:18px;font-weight:bold;margin-bottom:8px\">需要重新啟動</div>");
            h.Append("<div style=\"font-size:14px;color:#556;margin-bottom:18px\">這項設定需要重新啟動程式才會生效。<br>要現在重新啟動嗎？</div>");
            h.Append("<button type=\"button\" class=\"btn\" style=\"background:#8e99a8\" onclick=\"restartNow(0)\">稍後重啟</button> ");
            h.Append("<button type=\"button\" class=\"btn\" style=\"background:#e67e22\" onclick=\"restartNow(1)\">現在重啟</button>");
            h.Append("</div></div>");

            h.Append("<script>var pendingForm=null;function askRestart(f){pendingForm=f;document.getElementById('restartModal').style.display='flex';return false;}");
            h.Append("function restartNow(v){document.getElementById('restartModal').style.display='none';if(!pendingForm)return;");
            h.Append("var r=pendingForm.querySelector('input[name=restart]');if(r)r.value=(v?'1':'0');pendingForm.submit();}</script>");

            h.Append("<script>function loadFile(el){var f=el.files[0];if(!f)return;var r=new FileReader();");
            h.Append("r.onload=function(){document.querySelector('textarea[name=csv]').value=r.result;};");
            h.Append("r.readAsText(f,'utf-8');}</script>");
            h.Append("</body></html>");
            return h.ToString();
        }

        private static void AddOption(StringBuilder h, string value, string label, string current)
        {
            h.Append("<option value=\"").Append(value).Append("\"")
             .Append(string.Equals(value, current, StringComparison.OrdinalIgnoreCase) ? " selected" : "")
             .Append(">").Append(label).Append("</option>");
        }
    }
}
