using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Ports;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace XhTiming
{
    public static class Program
    {
        private static readonly Dictionary<string, string> Args = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private static volatile bool _stop;
        private static readonly List<string> _busyPorts = new List<string>();
        private static SettingsStore _store;
        private static WebServer _web;
        private static MqttPublisher _mqtt;
        private static bool _openedAtStart;
        private static string[] _argv;

        public static int Main(string[] argv)
        {
            _argv = argv;
            try { Console.OutputEncoding = Encoding.UTF8; } catch { }
            try { SetupLog(argv); } catch { }

            int code;
            try
            {
                code = MainCore(argv);
            }
            catch (Exception ex)
            {
                Console.WriteLine();
                Console.WriteLine("!! 程式發生錯誤 !!");
                Console.WriteLine(ex.ToString());
                code = 99;
            }

            // 出錯時停住，讓使用者看得到訊息（雙擊執行時尤其重要）
            if (code != 0 && !Args.ContainsKey("no-pause"))
            {
                Console.WriteLine();
                Console.WriteLine("按任意鍵結束…");
                try { Console.ReadKey(true); } catch { }
            }
            return code;
        }

        /// <summary>用預設瀏覽器打開檔案或網址（失敗不影響主流程）</summary>
        private static string FindEdge()
        {
            string[] cands = new string[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                             @"Microsoft\Edge\Application\msedge.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                             @"Microsoft\Edge\Application\msedge.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                             @"Microsoft\Edge\Application\msedge.exe")
            };
            for (int i = 0; i < cands.Length; i++)
                if (!string.IsNullOrEmpty(cands[i]) && File.Exists(cands[i])) return cands[i];
            return null;
        }

        private static string ResolveTarget(string target, out bool isUrl)
        {
            isUrl = target.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                 || target.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
            if (isUrl) return target;
            string full = Path.GetFullPath(target);
            return File.Exists(full) ? full : null;
        }

        private static void OpenInBrowser(string target)
        {
            if (string.IsNullOrEmpty(target)) return;
            bool isUrl;
            string full = ResolveTarget(target, out isUrl);
            if (full == null) return;

            try
            {
                // 預設＝系統預設瀏覽器（ShellExecute 開「網址」，不是直接跑 firefox.exe）
                // 加 --edge 可強制用 Edge
                string edge = Args.ContainsKey("edge") ? FindEdge() : null;
                if (edge != null)
                {
                    Console.WriteLine("正在開啟（Edge）：" + full);
                    ProcessStartInfo pe = new ProcessStartInfo(edge, "\"" + full + "\"");
                    pe.UseShellExecute = false;
                    Process.Start(pe);
                }
                else
                {
                    Console.WriteLine("正在開啟（預設瀏覽器）：" + full);
                    ProcessStartInfo psi = new ProcessStartInfo(full);
                    psi.UseShellExecute = true;
                    Process.Start(psi);
                }
                if (!isUrl && !full.EndsWith(".url", StringComparison.OrdinalIgnoreCase))
                    Console.WriteLine("（建議按 F11 全螢幕，再拖到投影機）");
            }
            catch (Exception ex)
            {
                Console.WriteLine("（無法自動開啟瀏覽器：" + ex.Message + "）");
                Console.WriteLine("  請手動開啟：" + target);
            }
        }

        /// <summary>
        /// 開啟多個目標：改用「開啟捷徑檔」的方式，
        /// 由 Windows 自己決定怎麼叫預設瀏覽器（等同使用者雙擊捷徑）。
        /// </summary>
        private static void OpenTargets(string[] targets)
        {
            if (targets == null || targets.Length == 0) return;
            for (int i = 0; i < targets.Length; i++)
            {
                if (i > 0) Thread.Sleep(2000);
                OpenInBrowser(targets[i]);
            }
        }

        /// <summary>把主控台輸出同時寫入 bin\lastrun.log（閃退時用來查原因）</summary>
        private static void SetupLog(string[] argv)
        {
            string dir = AppDomain.CurrentDomain.BaseDirectory;
            string path = Path.Combine(dir, "lastrun.log");
            StreamWriter sw = new StreamWriter(path, false, new UTF8Encoding(false));
            sw.AutoFlush = true;
            TextWriter old = Console.Out;
            Console.SetOut(new TeeWriter(old, sw));

            Console.WriteLine("=== XhTiming 啟動 " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " ===");
            Console.WriteLine("工作目錄：" + Directory.GetCurrentDirectory());
            Console.WriteLine("程式位置：" + AppDomain.CurrentDomain.BaseDirectory);
            Console.WriteLine("參數    ：" + (argv == null ? "" : string.Join(" ", argv)));
            Console.WriteLine();
        }

        private static string ExeDir()
        {
            return AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
        }

        /// <summary>依序在 目前目錄 → exe 目錄 → exe 上層目錄 找檔案</summary>
        private static string ResolveFile(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            if (Path.IsPathRooted(name)) return File.Exists(name) ? name : null;

            string[] dirs = new string[]
            {
                Directory.GetCurrentDirectory(),
                ExeDir(),
                Path.GetDirectoryName(ExeDir())
            };
            for (int i = 0; i < dirs.Length; i++)
            {
                if (string.IsNullOrEmpty(dirs[i])) continue;
                string p = Path.Combine(dirs[i], name);
                if (File.Exists(p)) return p;
            }
            return null;
        }

        private static string ResolveFileNear(string name, string nearDir)
        {
            if (string.IsNullOrEmpty(name)) return null;
            if (Path.IsPathRooted(name)) return File.Exists(name) ? name : null;
            if (!string.IsNullOrEmpty(nearDir))
            {
                string p = Path.Combine(nearDir, name);
                if (File.Exists(p)) return p;
            }
            return ResolveFile(name);
        }

        private static int MainCore(string[] argv)
        {
            ParseArgs(argv);
            if (Args.ContainsKey("help") || Args.ContainsKey("h") || Args.ContainsKey("?"))
            {
                PrintHelp();
                return 0;
            }
            if (Args.ContainsKey("ports"))
            {
                string[] names = SerialPort.GetPortNames();
                Console.WriteLine("可用串口：" + (names.Length == 0 ? "（無）" : string.Join(", ", names)));
                return 0;
            }
            if (Args.ContainsKey("selftest"))
                return SelfTest.Run();
            if (Args.ContainsKey("probe"))
                return ProbePorts();
            if (Args.ContainsKey("listen"))
                return Listen();
            if (Args.ContainsKey("web"))
                return RunWeb();

            return RunLive();
        }

        private static void ParseArgs(string[] argv)
        {
            for (int i = 0; i < argv.Length; i++)
            {
                string a = argv[i];
                if (!a.StartsWith("-")) continue;
                string key = a.TrimStart('-');
                string val = "1";
                int eq = key.IndexOf('=');
                if (eq >= 0) { val = key.Substring(eq + 1); key = key.Substring(0, eq); }
                else if (i + 1 < argv.Length && !argv[i + 1].StartsWith("-")) { val = argv[i + 1]; i++; }
                Args[key] = val;
            }
        }

        private static string Arg(string key, string def)
        {
            string v;
            if (Args.TryGetValue(key, out v)) return v;
            return def;
        }

        /// <summary>只啟動設定網頁（改順序/名單用），不連接主站</summary>
        private static int RunWeb()
        {
            string cfgPath = ResolveFile(Arg("config", "race.ini"));
            if (cfgPath == null)
            {
                Console.WriteLine("找不到 race.ini，請在工具資料夾執行");
                return 2;
            }
            string baseDir = Path.GetDirectoryName(Path.GetFullPath(cfgPath));
            string rosterPath = ResolveFileNear(Arg("roster", "roster.csv"), baseDir);
            RaceConfig cfg = RaceConfig.Load(cfgPath);
            Roster roster = rosterPath != null ? Roster.Load(rosterPath) : new Roster();
            string htmlPath = Path.Combine(baseDir, "公告.html");

            int wp = 8765;
            int.TryParse(Arg("webport", "8765"), out wp);
            _store = new SettingsStore(cfgPath, rosterPath ?? Path.Combine(baseDir, "roster.csv"), htmlPath, cfg, roster);
            _web = new WebServer(_store, wp);
            _store.RestartRequested += delegate { DoRestart(null, baseDir, htmlPath); };
            if (!_web.Start())
            {
                Console.WriteLine("設定網頁啟動失敗（端口被佔用？）");
                return 3;
            }

            Console.WriteLine("================================================");
            Console.WriteLine(" 設定網頁已啟動");
            Console.WriteLine(" " + _web.Url);
            Console.WriteLine(" 可修改：路線順序、賽制、時限、名單（上傳/下載）");
            Console.WriteLine(" 按 Ctrl+C 結束");
            Console.WriteLine("================================================");

            if (!Args.ContainsKey("no-open"))
                OpenInBrowser(_web.Url);

            Console.CancelKeyPress += delegate(object s, ConsoleCancelEventArgs e)
            {
                e.Cancel = true;
                _stop = true;
            };
            while (!_stop) Thread.Sleep(300);
            _web.Stop();
            return 0;
        }

        private static int RunLive()
        {
            string cfgPath = ResolveFile(Arg("config", "race.ini"));
            if (cfgPath == null)
            {
                Console.WriteLine("找不到設定檔 race.ini");
                Console.WriteLine();
                Console.WriteLine("已搜尋：");
                Console.WriteLine("  1. " + Directory.GetCurrentDirectory());
                Console.WriteLine("  2. " + ExeDir());
                Console.WriteLine("  3. " + Path.GetDirectoryName(ExeDir()));
                Console.WriteLine();
                Console.WriteLine("處理方式（任一種）：");
                Console.WriteLine("  a) 改用「啟動.bat」雙擊執行（會自動切到工具資料夾）");
                Console.WriteLine("  b) 在命令列指定完整路徑：XhTiming.exe --config \"D:\\...\\race.ini\"");
                return 2;
            }

            string baseDir = Path.GetDirectoryName(Path.GetFullPath(cfgPath));
            string rosterPath = ResolveFileNear(Arg("roster", "roster.csv"), baseDir);

            RaceConfig cfg = RaceConfig.Load(cfgPath);
            Roster roster = rosterPath != null ? Roster.Load(rosterPath) : new Roster();
            IRaceFormat fmt = FormatFactory.Create(cfg.FormatKey);

            Scoreboard board = new Scoreboard();
            board.RaceName = cfg.RaceName;
            board.FormatName = fmt.Name;
            string policy = Arg("policy", "best").ToLowerInvariant();
            if (policy == "latest") board.Policy = ReplacePolicy.Latest;
            else if (policy == "first") board.Policy = ReplacePolicy.First;
            else board.Policy = ReplacePolicy.Best;

            string outDir = Arg("out", baseDir);
            if (!Directory.Exists(outDir)) Directory.CreateDirectory(outDir);
            string csvPath = Path.Combine(outDir, "成績.csv");
            string htmlPath = Path.Combine(outDir, "公告.html");
            bool refresh = Arg("refresh", "1") != "0";

            // 啟動本地設定網頁（可改順序 / 名單）
            if (!Args.ContainsKey("no-web"))
            {
                int wp = 8765;
                int.TryParse(Arg("webport", "8765"), out wp);
                _store = new SettingsStore(cfgPath, rosterPath ?? "roster.csv", htmlPath, cfg, roster);
                _store.RestartRequested += delegate { DoRestart(board, outDir, htmlPath); };
                _store.ClearRequested += delegate { ClearRecords(board, csvPath, htmlPath, refresh); };
                _web = new WebServer(_store, wp);
                if (_web.Start())
                {
                    Console.WriteLine("設定網頁： " + _web.Url + "（在瀏覽器開啟，可改順序與名單）");

                    // 不再產生 .url 捷徑：.url 是 Internet Shortcut，放在 Downloads 底下
                    // 每次雙擊都會被 Windows 的「檔案下載－安全性警告」攔一次。
                    // 直接用 http 網址開最乾淨（不會有檔案下載警告）。
                    bool batchMode = Args.ContainsKey("demo") || Args.ContainsKey("mkreplay") || Args.ContainsKey("replay");
                    if (!Args.ContainsKey("no-open") && !batchMode)
                    {
                        board.WriteHtml(htmlPath, refresh);
                        if (Args.ContainsKey("open-settings-only"))
                        {
                            Console.WriteLine("正在開啟設定網頁…");
                            OpenTargets(new string[] { _web.Url });
                        }
                        else
                        {
                            // 只自動開主畫面（公告頁）；設定頁由主畫面的「⚙ 設定」按鈕開啟
                            Console.WriteLine("正在開啟公告頁（主畫面）…");
                            OpenTargets(new string[] { _web.Url + "results" });
                        }
                        _openedAtStart = true;
                    }
                }
                else
                    Console.WriteLine("（設定網頁啟動失敗，可加 --no-web 略過）");
            }

            // 遠端播送（MQTT）
            StartMqtt(cfg, board);

            if (Args.ContainsKey("mkreplay"))
            {
                Demo.WriteReplay(Arg("mkreplay", "demo.bin"), cfg.Course);
                return 0;
            }
            if (Args.ContainsKey("demo"))
            {
                Console.WriteLine("【演示模式】使用內建假資料，不需要硬體");
                Demo.Run(cfg, roster, fmt, board, csvPath, htmlPath, refresh);
                if (!Args.ContainsKey("no-open")) OpenInBrowser(htmlPath);
                if (_mqtt != null)
                {
                    _mqtt.PublishNow();
                    Console.WriteLine("已送出遠端播送（等待連線）…");
                    for (int i = 0; i < 100 && !_mqtt.Connected; i++) Thread.Sleep(100);
                    Thread.Sleep(800);
                }
                return 0;
            }

            Console.WriteLine("================ 特殊賽制計時工具 ================");
            Console.WriteLine("設定檔  ：" + Path.GetFullPath(cfgPath));
            Console.WriteLine("賽事    ：" + cfg.RaceName);
            Console.WriteLine("賽制    ：" + fmt.Name + "  (" + fmt.Key + ")");
            Console.WriteLine("路線    ：" + Join(cfg.Course));
            Console.WriteLine("名單    ：" + roster.All.Count + " 人  " +
                              (rosterPath != null ? rosterPath : "（找不到 roster.csv，將全部顯示為名單外）"));
            Console.WriteLine("限制    ：" + (cfg.Options.LimitMinutes > 0 ? cfg.Options.LimitMinutes + " 分鐘" : "無") +
                              "，錯打罰時 " + cfg.Options.PenaltyPerErrorSec + " 秒/次");
            Console.WriteLine("輸出    ：" + Path.GetFullPath(csvPath));
            Console.WriteLine("公告頁  ：" + Path.GetFullPath(htmlPath) + "（瀏覽器開，全螢幕投屏）");
            Console.WriteLine("================================================");

            ProtocolManager pm = new ProtocolManager();
            pm.LogLine += delegate(string s) { Console.WriteLine("  [協議] " + s); };
            pm.CardCompleted += delegate(CardData card) { OnCard(card, cfg, roster, fmt, board, csvPath, htmlPath, refresh); };

            string replay = Arg("replay", "");
            if (replay.Length > 0)
            {
                Console.WriteLine("重播模式：" + replay);
                byte[] all = File.ReadAllBytes(replay);
                int chunk = 64;
                for (int i = 0; i < all.Length; i += chunk)
                {
                    int n = Math.Min(chunk, all.Length - i);
                    byte[] part = new byte[n];
                    Array.Copy(all, i, part, 0, n);
                    pm.Feed(part, n);
                }
                Console.WriteLine("重播完成，共 " + board.Rows.Count + " 筆。");
                board.WriteCsv(csvPath);
                board.WriteHtml(htmlPath, false);
                return 0;
            }

            string port = Arg("port", "");
            int baud = 115200;
            int.TryParse(Arg("baud", "115200"), out baud);

            if (port.Length == 0)
            {
                int attempts = 10;
                int.TryParse(Arg("retry", "10"), out attempts);
                if (attempts < 1) attempts = 1;

                Console.WriteLine();
                Console.WriteLine("自動偵測主站中（逐一測試可用串口，最多 " + attempts + " 輪）…");
                port = AutoDetectWithRetry(attempts);

                if (port == null)
                {
                    Console.WriteLine();
                    if (_busyPorts.Count > 0)
                    {
                        Console.WriteLine("主站應該在 " + string.Join("、", _busyPorts.ToArray()) +
                                          "，但該端口被其他程式佔用。");
                        Console.WriteLine("請關閉「成統」或「煋火工具箱」後再執行本工具。");
                        Console.WriteLine("（若比賽需要同時使用成統，請準備第二台主站）");
                    }
                    else
                    {
                        Console.WriteLine("找不到主站。請確認：");
                        Console.WriteLine("  1. USB 線已插好（要能傳資料的線，不是純充電線）");
                        Console.WriteLine("  2. 已安裝 CH341SER 驅動（裝置管理員要看到 USB-SERIAL CH340）");
                        Console.WriteLine("  3. 成統 / 煋火工具箱已關閉（串口不能被其他程式佔用）");
                        Console.WriteLine("  4. 主站電量足夠（或插著 USB 供電）");
                        Console.WriteLine("  5. 主站已開機（可用指卡刷一下喚醒）");
                    }
                    Console.WriteLine();
                    Console.WriteLine("也可以手動指定端口：XhTiming.exe --port COM5");
                    Console.WriteLine("查看所有端口：    XhTiming.exe --ports");

                    // 讓使用者直接挑一個端口（雙擊執行時不必打指令）
                    port = InteractivePickPort();
                    if (port == null) return 3;
                    Console.WriteLine();
                    Console.WriteLine("改用端口：" + port + "（手動選擇）");
                }
            }
            else
            {
                Console.WriteLine("端口    ：" + port + "（手動指定）");
            }

            // 波特率：沒指定就自動試（協議文件沒寫主站波特率）
            bool baudGiven = Args.ContainsKey("baud") && int.TryParse(Arg("baud", ""), out baud);
            if (baudGiven) baud = int.Parse(Arg("baud", "115200"));
            if (!baudGiven)
            {
                if (_detectedBaud > 0)
                {
                    baud = _detectedBaud;
                    Console.WriteLine("波特率  ：" + baud + "（自動偵測）");
                }
                else
                {
                    Console.WriteLine();
                    Console.WriteLine("偵測波特率（逐一嘗試，約需 10 秒）…");
                    int found = DetectBaud(port);
                    if (found > 0)
                    {
                        _detectedBaud = found;
                        baud = found;
                        Console.WriteLine("波特率  ：" + baud + " ★");
                    }
                    else
                    {
                        Console.WriteLine("   全部沒有回應，先以 115200 嘗試。");
                    }
                }
            }
            else
            {
                Console.WriteLine("波特率  ：" + baud + "（手動指定）");
            }

            SerialPort sp;
            try
            {
                sp = new SerialPort(port, baud, Parity.None, 8, StopBits.One);
                sp.ReadTimeout = 300;
                sp.WriteTimeout = 1000;
                sp.DtrEnable = true;
                sp.RtsEnable = true;
                sp.Open();
                Thread.Sleep(150);
            }
            catch (Exception ex)
            {
                Console.WriteLine();
                Console.WriteLine("打不開串口 " + port + "：" + ex.Message);
                Console.WriteLine("目前可用串口：" + string.Join(", ", SerialPort.GetPortNames()));
                Console.WriteLine("檢查：① 裝置管理員是否有 USB-SERIAL CH340 ② 端口是否被成統/工具箱佔用 ③ 是否用 --port 指定了正確端口");
                return 3;
            }

            Console.WriteLine("已連線 " + port + " @ " + baud + "，切換主站為「聯機」模式…");
            try
            {
                byte[] f = ProtocolManager.BuildFrame(ProtocolManager.CMD_MASTER_TYPE,
                    new byte[] { ProtocolManager.MODE_ONLINE }, 1);
                sp.Write(f, 0, f.Length);
            }
            catch (Exception ex) { Console.WriteLine("送模式指令失敗：" + ex.Message); }

            // 連上後先確認主站有沒有回話
            bool heard = false;
            try
            {
                DateTime end = DateTime.Now.AddMilliseconds(1500);
                while (DateTime.Now < end)
                {
                    if (sp.BytesToRead > 0) { heard = true; break; }
                    Thread.Sleep(50);
                }
            }
            catch { }

            if (heard)
            {
                Console.WriteLine("主站有回應，通訊正常。");
            }
            else
            {
                Console.WriteLine();
                Console.WriteLine("⚠ 主站沒有回應（1.5 秒內收不到任何資料）");
                Console.WriteLine("   1. 這個端口可能不是主站 —— 成統佔用的那個才是");
                Console.WriteLine("   2. 主站在休眠 → 用指卡刷一下喚醒它");
                Console.WriteLine("   3. USB 線只供電 → 換一條能傳資料的線");
                Console.WriteLine("   4. 波特率不對 → 試 --baud 9600 或 57600");
                Console.WriteLine("   仍會繼續等待刷卡；若拍卡有反應就代表沒問題。");
            }

            Console.CancelKeyPress += delegate(object s, ConsoleCancelEventArgs e)
            {
                e.Cancel = true;
                _stop = true;
            };

            board.StatusText = "已連線 " + port;
            board.WriteHtml(htmlPath, refresh);
            if (!Args.ContainsKey("no-open") && !_openedAtStart) OpenInBrowser(htmlPath);
            Console.WriteLine("等待刷卡…（按 Ctrl+C 結束並保存）");

            byte[] buf = new byte[4096];
            while (!_stop)
            {
                try
                {
                    int btr = sp.BytesToRead;
                    if (btr <= 0) { Thread.Sleep(20); continue; }
                    int n = sp.Read(buf, 0, Math.Min(buf.Length, btr));
                    if (n > 0) pm.Feed(buf, n);
                }
                catch (TimeoutException) { }
                catch (Exception ex)
                {
                    Console.WriteLine("串口讀取異常：" + ex.Message);
                    Thread.Sleep(500);
                }
            }

            try { sp.Close(); } catch { }
            board.WriteCsv(csvPath);
            board.WriteHtml(htmlPath, false);
            Console.WriteLine();
            Console.WriteLine("已保存：" + Path.GetFullPath(csvPath));
            return 0;
        }

        private static void OnCard(CardData card, RaceConfig cfg, Roster roster, IRaceFormat fmt,
                                   Scoreboard board, string csvPath, string htmlPath, bool refresh)
        {
            // 網頁改過設定/名單時，這裡即時套用新的（已讀過的成績不重算）
            if (_store != null)
            {
                cfg = _store.Config;
                roster = _store.Roster;
                try { fmt = FormatFactory.Create(cfg.FormatKey); } catch { }
            }

            ResultRow row = new ResultRow();
            row.CardNo = card.CardNo;
            row.ReadAt = DateTime.Now;
            row.StartText = CardData.TimeText(card.Start);
            row.FinishText = CardData.TimeText(card.Finish);
            row.PunchText = card.PunchList();

            Participant p = roster.Find(card.CardNo);
            if (p != null)
            {
                row.Matched = true;
                row.Name = p.Name;
                row.Unit = p.Unit;
                row.Group = p.Group;
                row.Bib = p.Bib;
            }
            else if (card.Name.Length > 0)
            {
                row.Name = card.Name;
                row.Unit = card.Unit;
            }

            EvalResult ev = fmt.Evaluate(cfg.Course, card, cfg.Options);
            row.Valid = ev.Valid;
            row.Reason = ev.Reason;
            row.Seconds = ev.Seconds;
            row.PenaltySec = ev.PenaltySec;
            row.Score = ev.Score;

            bool changed = board.Add(row);

            Console.WriteLine();
            Console.WriteLine("■ " + DateTime.Now.ToString("HH:mm:ss") + "  " + row.CardNo +
                              (row.Name.Length > 0 ? "  " + row.Name : "  （名單未匹配）"));
            Console.WriteLine("   打點：" + (row.PunchText.Length > 0 ? row.PunchText : "（無）"));
            Console.WriteLine("   用時：" + row.FinalText +
                              (row.PenaltySec > 0 ? "（含罰時 +" + row.PenaltySec + "s）" : "") +
                              "   " + (row.Valid ? "有效" : "無效 - " + row.Reason));
            if (!row.Matched) Console.WriteLine("   ⚠ 卡號不在名單中，請確認是否已錄卡或卡號前綴不一致");

            if (changed)
            {
                board.WriteCsv(csvPath);
                board.WriteHtml(htmlPath, refresh);
                board.PrintConsoleTop(5);
                if (_mqtt != null) _mqtt.PublishNow();
            }
        }

        private static void StartMqtt(RaceConfig cfg, Scoreboard board)
        {
            if (_mqtt != null) { try { _mqtt.Stop(); } catch { } _mqtt = null; }
            if (cfg == null || !cfg.Mqtt.Enabled) return;
            _mqtt = new MqttPublisher(
                cfg.Mqtt,
                delegate { return RemoteJson.BuildBoardJson(_store != null ? _store.Config : cfg, board); },
                delegate(string s) { Console.WriteLine("  [MQTT] " + s); });
            _mqtt.Start();
            Console.WriteLine("遠端播送： " + cfg.Mqtt.Broker + ":" + cfg.Mqtt.Port + "   主題 " + _mqtt.Topic);
        }

        private static void ClearRecords(Scoreboard board, string csvPath, string htmlPath, bool refresh)
        {
            try
            {
                board.Clear();
                board.WriteCsv(csvPath);
                board.WriteHtml(htmlPath, refresh);
                if (_mqtt != null) _mqtt.PublishNow();
                Console.WriteLine();
                Console.WriteLine("★ 已清除所有記錄（" + DateTime.Now.ToString("HH:mm:ss") + "）");
            }
            catch (Exception ex)
            {
                Console.WriteLine("清除記錄失敗：" + ex.Message);
            }
        }

        private static string BuildRestartArgs()
        {
            if (_argv == null || _argv.Length == 0) return "";
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < _argv.Length; i++)
            {
                if (i > 0) sb.Append(' ');
                string a = _argv[i] ?? "";
                if (a.IndexOf(' ') >= 0) sb.Append('"').Append(a).Append('"');
                else sb.Append(a);
            }
            return sb.ToString();
        }

        /// <summary>由設定頁的「現在重啟」觸發：暫存目前記錄 → 關閉伺服器 → 啟動新程式 → 結束舊程式</summary>
        private static void DoRestart(Scoreboard board, string outDir, string htmlPath)
        {
            try
            {
                if (board != null)
                {
                    string snapDir = Path.Combine(outDir, "暫存");
                    if (!Directory.Exists(snapDir)) Directory.CreateDirectory(snapDir);
                    string snap = Path.Combine(snapDir, "成績_" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".csv");
                    board.WriteCsv(snap);
                    Console.WriteLine("重啟前已儲存紀錄：" + snap);
                }

                try { if (_web != null) _web.Stop(); } catch { }
                try { if (_mqtt != null) _mqtt.Stop(); } catch { }

                string exe = Process.GetCurrentProcess().MainModule.FileName;
                ProcessStartInfo psi = new ProcessStartInfo(exe, BuildRestartArgs());
                psi.UseShellExecute = false;
                psi.WorkingDirectory = Path.GetDirectoryName(Path.GetDirectoryName(exe));
                Process.Start(psi);
                Console.WriteLine("正在重新啟動…");
                Thread.Sleep(400);
                Environment.Exit(99);
            }
            catch (Exception ex)
            {
                Console.WriteLine("重啟失敗：" + ex.Message);
            }
        }

        /// <summary>原始資料監聽：顯示所有收到的位元組，用來確認波特率與協議是否相符</summary>
        private static int Listen()
        {
            string port = Arg("port", "");
            string[] names = SerialPort.GetPortNames();
            Array.Sort(names, CompareCom);

            if (port.Length == 0)
            {
                if (names.Length == 0)
                {
                    Console.WriteLine("找不到任何串口。");
                    return 1;
                }
                port = names[names.Length - 1];
                Console.WriteLine("未指定 --port，使用 " + port);
                Console.WriteLine("可用端口：" + string.Join(", ", names));
            }

            int baud;
            if (!int.TryParse(Arg("baud", ""), out baud)) baud = 0;
            if (baud <= 0) baud = 115200;

            SerialPort sp = new SerialPort(port, baud, Parity.None, 8, StopBits.One);
            sp.ReadTimeout = 300;
            sp.DtrEnable = true;
            sp.RtsEnable = true;
            try { sp.Open(); }
            catch (Exception ex)
            {
                Console.WriteLine("打不開 " + port + "：" + ex.Message);
                if (IsBusyError(ex)) Console.WriteLine("→ 端口被其他程式佔用（成統/煋火工具箱）");
                return 3;
            }

            Console.WriteLine("================================================");
            Console.WriteLine(" 監聽模式  " + port + " @ " + baud);
            Console.WriteLine(" 請刷卡或讓主站動作，畫面會印出收到的原始位元組");
            Console.WriteLine(" 正常資料會以 AB BA 開頭；若看到大量亂碼 → 波特率不對");
            Console.WriteLine(" 按 Ctrl+C 結束");
            Console.WriteLine("================================================");

            ProtocolManager pm = new ProtocolManager();
            pm.CardCompleted += delegate(CardData c)
            {
                Console.WriteLine("   ▶ 解析出卡片 " + c.CardNo + " 打點：" + c.PunchList());
            };

            byte[] buf = new byte[4096];
            DateTime lastPrompt = DateTime.Now;
            while (true)
            {
                try
                {
                    int n = sp.BytesToRead;
                    if (n <= 0)
                    {
                        if ((DateTime.Now - lastPrompt).TotalSeconds > 10)
                        {
                            lastPrompt = DateTime.Now;
                            Console.WriteLine("   …等待中（" + DateTime.Now.ToString("HH:mm:ss") + "）");
                        }
                        Thread.Sleep(30);
                        continue;
                    }
                    int r = sp.Read(buf, 0, Math.Min(n, buf.Length));
                    StringBuilder sb = new StringBuilder();
                    for (int i = 0; i < r; i++) sb.Append(buf[i].ToString("X2")).Append(' ');
                    Console.WriteLine(DateTime.Now.ToString("HH:mm:ss.fff") + "  " + r + "B  " + sb.ToString().Trim());
                    pm.Feed(buf, r);
                }
                catch (TimeoutException) { }
                catch (Exception ex)
                {
                    Console.WriteLine("讀取錯誤：" + ex.Message);
                    Thread.Sleep(300);
                }
            }
        }

        /// <summary>逐個串口送「連接」指令，看哪一個有回應（找出主站用哪個 COM）</summary>
        private static int ProbePorts()
        {
            string[] names = SerialPort.GetPortNames();
            Array.Sort(names, CompareCom);
            if (names.Length == 0)
            {
                Console.WriteLine("找不到任何串口。先確認 USB 線與 CH341SER 驅動。");
                return 1;
            }

            int found = 0;
            Console.WriteLine("逐個測試串口（每個最多 2.5 秒）…");
            Console.WriteLine();

            for (int i = 0; i < names.Length; i++)
            {
                string p = names[i];
                Console.Write("  " + p + "  ");
                string r = TryInit(p);
                Console.WriteLine(r);
                if (r.StartsWith("★")) found++;
            }

            Console.WriteLine();
            if (found == 0)
            {
                Console.WriteLine("沒有任何串口回話。可能原因：");
                Console.WriteLine("  1. 主站沒接／USB 線只供電（換一條資料線）");
                Console.WriteLine("  2. 主站電量太低（先插 USB 供電或換電池）");
                Console.WriteLine("  3. 串口正被成統或工具箱佔用（先關掉）");
                return 1;
            }
            Console.WriteLine("請用偵測到的端口啟動，例如：");
            Console.WriteLine("  bin\\XhTiming.exe --port COM5");
            return 0;
        }

        /// <summary>偵測失敗時，讓使用者直接輸入端口編號（雙擊執行也能用）</summary>
        private static string InteractivePickPort()
        {
            string[] names = SerialPort.GetPortNames();
            if (names.Length == 0) return null;
            Array.Sort(names, CompareCom);

            Console.WriteLine();
            Console.WriteLine("請選擇端口（直接按 Enter 用最後一個）：");
            for (int i = 0; i < names.Length; i++)
                Console.WriteLine("  " + (i + 1) + ") " + names[i]);
            Console.Write("> ");

            string line;
            try { line = Console.ReadLine(); } catch { return null; }
            if (line == null) return null;
            line = line.Trim();
            if (line.Length == 0) return names[names.Length - 1];

            int n;
            if (int.TryParse(line, out n) && n >= 1 && n <= names.Length) return names[n - 1];
            Console.WriteLine("（輸入無效，結束）");
            return null;
        }

        private static int _detectedBaud;

        /// <summary>在指定波特率下開端口並送指令，看有沒有回應（含 DTR/RTS 開啟）</summary>
        private static string TryOneBaud(string port, int baud, out bool busy)
        {
            busy = false;
            string result = null;
            bool busyLocal = false;
            Thread t = new Thread(delegate()
            {
                SerialPort sp = null;
                try
                {
                    sp = new SerialPort(port, baud, Parity.None, 8, StopBits.One);
                    sp.ReadTimeout = 250;
                    sp.WriteTimeout = 400;
                    sp.DtrEnable = true;
                    sp.RtsEnable = true;
                    sp.Open();
                    Thread.Sleep(150);              // 等 CH340 穩定
                    sp.DiscardInBuffer();

                    byte[] f6 = ProtocolManager.BuildFrame(ProtocolManager.CMD_MASTER_TYPE,
                        new byte[] { ProtocolManager.MODE_ONLINE }, 1);
                    sp.Write(f6, 0, f6.Length);

                    int got = WaitBytes(sp, 700);
                    if (got == 0)
                    {
                        byte[] f9 = ProtocolManager.BuildFrame(ProtocolManager.CMD_CONNECT, new byte[0], 0);
                        sp.Write(f9, 0, f9.Length);
                        got = WaitBytes(sp, 700);
                    }
                    result = got > 0 ? "★ 有回應" : "無回應";
                }
                catch (Exception ex)
                {
                    busyLocal = IsBusyError(ex);
                    result = busyLocal ? "被佔用（其他程式開著）" : "無法使用（" + ex.Message + "）";
                }
                finally
                {
                    try { if (sp != null) sp.Close(); } catch { }
                }
            });
            t.IsBackground = true;
            t.Start();
            bool done = t.Join(2600);
            busy = busyLocal;
            if (!done) return "逾時";
            return result != null ? result : "無回應";
        }

        private static int WaitBytes(SerialPort sp, int ms)
        {
            DateTime end = DateTime.Now.AddMilliseconds(ms);
            while (DateTime.Now < end)
            {
                if (sp.BytesToRead > 0) return sp.BytesToRead;
                Thread.Sleep(30);
            }
            return 0;
        }

        /// <summary>逐一嘗試常見波特率，回傳有回應的那個（0 = 都沒有）</summary>
        private static int DetectBaud(string port)
        {
            int[] bauds = new int[] { 115200, 57600, 38400, 19200, 9600, 230400 };
            for (int i = 0; i < bauds.Length; i++)
            {
                Console.Write("    試 " + bauds[i] + " … ");
                bool busy;
                string r = TryOneBaud(port, bauds[i], out busy);
                Console.WriteLine(r);
                if (r.StartsWith("★")) return bauds[i];
                if (busy) return 0;
            }
            return 0;
        }

        /// <summary>快速偵測（只用 115200，供自動找端口用）</summary>
        private static string TryInit(string port)
        {
            bool busy;
            return TryOneBaud(port, 115200, out busy);
        }

        /// <summary>判斷是否為「端口被其他程式佔用」</summary>
        private static bool IsBusyError(Exception ex)
        {
            if (ex is UnauthorizedAccessException) return true;
            string m = ex.Message == null ? "" : ex.Message;
            return m.Contains("拒絕存取") || m.Contains("拒绝访问")
                || m.Contains("Access is denied") || m.Contains("access denied");
        }

        /// <summary>自動找出主站端口，找不到就每 3 秒重試（適合雙擊即用）</summary>
        private static string AutoDetectWithRetry(int attempts)
        {
            _busyPorts.Clear();

            for (int a = 0; a < attempts; a++)
            {
                string[] names = SerialPort.GetPortNames();
                Array.Sort(names, CompareCom);

                if (names.Length == 0)
                {
                    Console.WriteLine("   （沒有任何串口）");
                }
                else
                {
                    for (int i = 0; i < names.Length; i++)
                    {
                        string r = TryInit(names[i]);
                        Console.WriteLine("   測試 " + names[i] + " … " + r);
                        if (r.StartsWith("★"))
                        {
                            Console.WriteLine();
                            Console.WriteLine("★ 已找到主站：" + names[i] + "（已切換為聯機模式）");
                            return names[i];
                        }
                        if (r.Contains("被佔用") && !_busyPorts.Contains(names[i]))
                            _busyPorts.Add(names[i]);
                    }
                }

                // 有端口被佔用 → 幾乎可以確定那就是主站（被成統開著）
                if (_busyPorts.Count > 0)
                {
                    Console.WriteLine();
                    Console.WriteLine("⚠ " + string.Join("、", _busyPorts.ToArray()) +
                                      " 正被其他程式佔用 —— 這幾乎就是主站。");
                    Console.WriteLine("   → 請先關閉「成統」或「煋火工具箱」，再重新執行。");
                    Console.WriteLine("   （一個串口同時間只能給一個程式使用）");
                    return null;
                }

                if (a < attempts - 1)
                {
                    Console.WriteLine("   未找到主站（" + (a + 1) + "/" + attempts + "），3 秒後重試…");
                    Console.WriteLine("   請確認：USB 線已插好在主站、成統已關閉、必要時按一下主站電源");
                    Thread.Sleep(3000);
                }
            }
            return null;
        }

        private static int CompareCom(string a, string b)
        {
            int na = 0, nb = 0;
            int.TryParse(System.Text.RegularExpressions.Regex.Replace(a ?? "", @"\D", ""), out na);
            int.TryParse(System.Text.RegularExpressions.Regex.Replace(b ?? "", @"\D", ""), out nb);
            return na.CompareTo(nb);
        }

        private static string Join(int[] a)
        {
            if (a == null || a.Length == 0) return "（未設定）";
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < a.Length; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(a[i]);
            }
            return sb.ToString();
        }

        private static void PrintHelp()
        {
            Console.WriteLine("特殊賽制計時工具 v1.0");
            Console.WriteLine();
            Console.WriteLine("用法：");
            Console.WriteLine("  XhTiming --config race.ini --roster roster.csv --port COM3 --out .");
            Console.WriteLine();
            Console.WriteLine("參數：");
            Console.WriteLine("  --config <檔>   賽事設定（預設 race.ini）");
            Console.WriteLine("  --roster <檔>   名單 CSV（卡號,姓名,單位,組別,號碼布）");
            Console.WriteLine("  --port <COM>    主站串口（不指定＝自動偵測）");
            Console.WriteLine("  --retry <次>    自動偵測重試輪數（預設 10，每輪間隔 3 秒）");
            Console.WriteLine("  --baud <數>     波特率（預設 115200）");
            Console.WriteLine("  --out <目錄>    輸出目錄（預設＝設定檔所在資料夾）");
            Console.WriteLine("  --policy <x>    重複讀卡策略：best(預設)/latest/first");
            Console.WriteLine("  --refresh <0|1> 公告頁自動刷新（預設 1）");
            Console.WriteLine("  --no-open       不要自動開啟瀏覽器");
            Console.WriteLine("  --open-settings-only  只開設定網頁（預設兩個都開）");
            Console.WriteLine("  --edge          強制用 Edge 開啟（預設用系統預設瀏覽器）");
            Console.WriteLine("  --demo          假資料演示（不需硬體）");
            Console.WriteLine("  --replay <檔>   重播已錄製的串口資料（無硬體測試）");
            Console.WriteLine("  --ports         列出可用串口");
            Console.WriteLine("  --probe         逐個串口測試，找出主站");
            Console.WriteLine("  --listen        原始資料監聽（印出收到的位元組）");
            Console.WriteLine("  --web           只開設定網頁（改順序/名單，不接主站）");
            Console.WriteLine("  --webport <port> 設定網頁端口（預設 8765）");
            Console.WriteLine("  --no-web        不啟動設定網頁");
            Console.WriteLine("  --selftest      執行內建自我測試");
            Console.WriteLine("  --no-pause      出錯時不停住（腳本用）");
            Console.WriteLine();
            Console.WriteLine("最簡單的用法：雙擊「啟動.bat」");
        }
    }
}

namespace XhTiming
{
    /// <summary>同時輸出到主控台與檔案的 TextWriter</summary>
    public class TeeWriter : TextWriter
    {
        private readonly TextWriter _a;
        private readonly TextWriter _b;

        public TeeWriter(TextWriter a, TextWriter b) { _a = a; _b = b; }

        public override Encoding Encoding { get { return _a.Encoding; } }

        public override void Write(char c)
        {
            _a.Write(c);
            try { _b.Write(c); } catch { }
        }

        public override void Write(string s)
        {
            _a.Write(s);
            try { _b.Write(s); } catch { }
        }

        public override void WriteLine(string s)
        {
            _a.WriteLine(s);
            try { _b.WriteLine(s); } catch { }
        }

        public override void WriteLine()
        {
            _a.WriteLine();
            try { _b.WriteLine(); } catch { }
        }

        public override void Flush()
        {
            _a.Flush();
            try { _b.Flush(); } catch { }
        }
    }
}
