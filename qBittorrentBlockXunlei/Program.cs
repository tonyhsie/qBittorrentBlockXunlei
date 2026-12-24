using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace qBittorrentBlockXunlei
{
    public sealed class QuickEditGuard : IDisposable
    {
        private const uint ENABLE_QUICK_EDIT = 0x0040;
        private const uint ENABLE_EXTENDED_FLAGS = 0x0080;
        private const int STD_INPUT_HANDLE = -10;

        private readonly IntPtr _consoleHandle;
        private readonly uint _originalMode;
        private readonly bool _isModified;
        private bool _isDisposed;

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr GetStdHandle(int nStdHandle);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetConsoleMode(IntPtr hConsoleHandle, out uint lpMode);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetConsoleMode(IntPtr hConsoleHandle, uint dwMode);

        public QuickEditGuard()
        {
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                return;

            _consoleHandle = GetStdHandle(STD_INPUT_HANDLE);
            if (_consoleHandle == IntPtr.Zero || _consoleHandle == new IntPtr(-1))
                return;

            if (!GetConsoleMode(_consoleHandle, out _originalMode))
                return;

            uint newMode = _originalMode;
            newMode &= ~ENABLE_QUICK_EDIT;
            newMode |= ENABLE_EXTENDED_FLAGS;

            if (SetConsoleMode(_consoleHandle, newMode))
            {
                _isModified = true;
            }
        }

        public void Dispose()
        {
            if (_isDisposed || !_isModified)
                return;

            SetConsoleMode(_consoleHandle, _originalMode | ENABLE_EXTENDED_FLAGS);
            _isDisposed = true;
        }
    }

    internal class Program
    {
        [DllImport("kernel32.dll")]
        static extern IntPtr GetConsoleWindow();

        [DllImport("user32.dll")]
        static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        static extern IntPtr GetSystemMenu(IntPtr hWnd, bool bRevert);

        [DllImport("user32.dll")]
        static extern bool DeleteMenu(IntPtr hMenu, uint uPosition, uint uFlags);

        const int SW_HIDE = 0;
        const int SW_SHOW = 5;

        static NotifyIcon niTrayIcon;
        static bool bConsoleVisible = true;

        // 將 Guard 提升為類別層級的靜態欄位，讓外部事件函式也能存取
        static QuickEditGuard _quickEditGuard;

        static readonly string sVersion = "v261224";

        static readonly Encoding eOutput = Console.OutputEncoding;

        // 時間相關常數
        static readonly int iPauseBeforeExitMs = 3000;
        static double dLoopIntervalSeconds = 10;

        // 進度檢查單位 (bytes)
        static readonly long lProgressCheckBoundarySize = 30 * 1024 * 1024;

        static HttpClient client;

        static readonly string sAuth_login = "/api/v2/auth/login";
        static readonly string sApp_webapiVersion = "/api/v2/app/webapiVersion";
        static readonly string sApp_setPreferences = "/api/v2/app/setPreferences";
        static readonly string sSync_maindata = "/api/v2/sync/maindata";
        static readonly string sTorrentsTrackers = "/api/v2/torrents/trackers?hash=";
        static readonly string sTorrentsProperties = "/api/v2/torrents/properties?hash=";
        static readonly string sSync_torrentPeers = "/api/v2/sync/torrentPeers?hash=";
        static readonly string sTransfer_banpeers = "/api/v2/transfer/banPeers";

        // responseBody, /api/v2/sync/maindata
        static readonly string sFullUpdateText = "\"full_update\":";
        static readonly string sTorrentsObjectText = "\"torrents\":{";
        static readonly string sNameFieldText = "\"name\":\"";
        static readonly string sUpspeedFieldText = "\"upspeed\":";

        // trackersBody, /api/v2/torrents/trackers?hash=
        static readonly string sStatusFieldText = "\"status\":";
        static readonly string sUrlFieldText = "\"url\":";

        // propertiesBody, /api/v2/torrents/properties?hash=
        static readonly string sPieceSizeFieldText = "\"piece_size\":";
        static readonly string sTotalSizeFieldText = "\"total_size\":";

        // peersBody, /api/v2/sync/torrentPeers?hash=
        static readonly string sTorrentPeersStartText = "{\"full_update\":";
        static readonly string sPeersObjectText = "\"peers\":{";
        static readonly string sClientFieldText = "\"client\":";
        static readonly string sCountryCodeFieldText = "\"country_code\":";
        static readonly string sDownloadedFieldText = "\"downloaded\":";
        static readonly string sFlagsFieldText = "\"flags\":\"";
        static readonly string sPortFieldText = "\"port\":";
        static readonly string sProgressFieldText = "\"progress\":";
        static readonly string sUploadedFieldText = "\"uploaded\":";

        static readonly List<string> lsLeechClients = new List<string>() { "-XL", "Xunlei", "XunLei", "7.", "aria2", "Xfplay", "dandanplay", "FDM", "go.torrent", "Mozilla", "github.com/anacrolix/torrent (devel) (anacrolix/torrent unknown)", "dt/torrent/", "Taipei-Torrent dev", "trafficConsume", "hp/torrent/", "BitComet 1.92", "BitComet 1.98", "xm/torrent/", "flashget", "FlashGet", "StellarPlayer", "Gopeed", "MediaGet", "aD/", "ADM", "coc_coc_browser", "FileCroc", "filecxx", "Folx", "seanime (devel) (anacrolix/torrent", "HitomiDownloader", "gateway (devel) (anacrolix/torrent", "offline-download", "QQDownload", "git.woa.com", "iLivid" };
        static readonly List<string> lsAncientClients = new List<string>() { "TorrentStorm", "Azureus 1.", "Azureus 2.", "Azureus 3.", "Deluge 0.", "Deluge 1.0", "Deluge 1.1", "qBittorrent 0.", "qBittorrent 1.", "qBittorrent 2.", "Transmission 0.", "Transmission 1.", "BitComet 0.", "µTorrent 1.", "uTorrent 1.", "μTorrent 1." };

        static void CCEHandler(object sender, ConsoleCancelEventArgs args)
        {
            // 程式退出時清理系統列圖示
            if (niTrayIcon != null)
            {
                niTrayIcon.Visible = false;
                niTrayIcon.Dispose();
            }

            if ((sender != null) || (args != null))
                Console.WriteLine(Environment.NewLine + "Ctrl-C is pressed!");

            // 在結束前呼叫 Dispose() 還原快速編輯模式（使用 ?. 避免 null 例外）
            _quickEditGuard?.Dispose();

            Console.OutputEncoding = eOutput;
            Thread.Sleep(iPauseBeforeExitMs);
            Environment.Exit(0);
        }

        [STAThread]
        static void Main(string[] args)
        {
            bool bStartInTray = true;
            List<string> lsFilteredArgs = new List<string>();

            foreach (var arg in args)
            {
                if (arg.Equals("/notray", StringComparison.OrdinalIgnoreCase) || arg.Equals("-notray", StringComparison.OrdinalIgnoreCase))
                    bStartInTray = false;
                else
                    lsFilteredArgs.Add(arg);
            }

            bool bRunInTerminal = Environment.UserInteractive && !Console.IsOutputRedirected;
            if (bRunInTerminal)
            {
                Console.Title = "qBittorrentBlockXunlei " + sVersion;
                Console.OutputEncoding = Encoding.UTF8;
            }

            // 初始化並交由 using 區塊管理生命週期
            using (_quickEditGuard = new QuickEditGuard())
            {
                Console.CancelKeyPress += new ConsoleCancelEventHandler(CCEHandler);

                // 系統列模式
                if (bStartInTray)
                {
                    // 禁用 Console 的「關閉」按鈕
                    DisableCloseButton();

                    // 隱藏 Console
                    var handle = GetConsoleWindow();
                    ShowWindow(handle, SW_HIDE);
                    bConsoleVisible = false;

                    // 初始化系統列圖示
                    InitialTrayIcon();

                    // 在背景執行
                    Task.Run(async () =>
                    {
                        try
                        {
                            await RunMainLoopAsync(lsFilteredArgs.ToArray(), bRunInTerminal);
                        }
                        catch (Exception ex)
                        {
                            ShowErrorMessage("Fatal Error: " + ex.Message);
                        }
                    });

                    // 啟動訊息迴圈，保持圖示運作
                    Application.Run();
                }
                // 原有的 Console 模式
                else
                {
                    RunMainLoopAsync(lsFilteredArgs.ToArray(), bRunInTerminal).GetAwaiter().GetResult();
                }
            }
        }

        // 繪製正常圖示 (深紅色圓形背景，白色 Q 字)
        static Icon CreateNormalIcon()
        {
            int iSize = 32;
            Bitmap bmp = new Bitmap(iSize, iSize);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;

                Rectangle rectBackground = new Rectangle(0, 0, iSize - 1, iSize - 1);
                using (Brush brush = new SolidBrush(Color.DarkRed))
                {
                    g.FillEllipse(brush, rectBackground);
                }
                using (Pen penBorder = new Pen(Color.Red, 1))
                {
                    g.DrawEllipse(penBorder, rectBackground);
                }
                using (Pen penWhite = new Pen(Color.White, 3.5f))
                {
                    g.DrawEllipse(penWhite, 7, 7, 17, 17);

                    penWhite.StartCap = LineCap.Round;
                    penWhite.EndCap = LineCap.Round;

                    g.DrawLine(penWhite, 18, 20, 24, 26);
                }
            }
            return Icon.FromHandle(bmp.GetHicon());
        }

        // 繪製錯誤圖示 (白色圓形背景，紅色 X 字)
        static Icon CreateErrorIcon()
        {
            int iSize = 32;
            Bitmap bmp = new Bitmap(iSize, iSize);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;

                Rectangle rectBackground = new Rectangle(0, 0, iSize - 1, iSize - 1);
                using (Brush brush = new SolidBrush(Color.White))
                {
                    g.FillEllipse(brush, rectBackground);
                }
                using (Pen penBorder = new Pen(Color.Red, 1))
                {
                    g.DrawEllipse(penBorder, rectBackground);
                }
                using (Pen penRed = new Pen(Color.Red, 3.5f))
                {
                    penRed.StartCap = LineCap.Round;
                    penRed.EndCap = LineCap.Round;

                    // 畫交叉線 (位置參考 Q 字的大小調整)
                    g.DrawLine(penRed, 9, 9, 23, 23);
                    g.DrawLine(penRed, 23, 9, 9, 23);
                }
            }
            return Icon.FromHandle(bmp.GetHicon());
        }

        // 顯示錯誤狀態：切換圖示並秀出錯誤
        static void ShowErrorMessage(string errorMessage)
        {
            Console.WriteLine("[ERROR] : " + errorMessage);

            if (niTrayIcon != null)
            {
                // 切換為錯誤圖示
                niTrayIcon.Icon = CreateErrorIcon();

                // 更新 Tooltip (限制長度以免崩潰)
                string title = "Error: " + errorMessage;
                if (title.Length >= 63)
                    title = title.Substring(0, 60) + "...";
                niTrayIcon.Text = title;
            }
            else
            {
                // 如果不是 Tray 模式，直接退出
                CCEHandler(null, null);
            }
        }

        // 初始化系統列圖示
        static void InitialTrayIcon()
        {
            niTrayIcon = new NotifyIcon
            {
                Text = "qBittorrentBlockXunlei",
                Icon = CreateNormalIcon(),
                Visible = true
            };

            niTrayIcon.MouseClick += (s, e) =>
            {
                if (e.Button == MouseButtons.Left)
                    ToggleConsoleWindow();
            };

            // 建立右鍵選單
            ContextMenuStrip cmsMenu = new ContextMenuStrip();

            ToolStripMenuItem tsmiToggle = new ToolStripMenuItem("Show/Hide");
            tsmiToggle.Click += (s, e) => ToggleConsoleWindow();

            ToolStripMenuItem tsmiExit = new ToolStripMenuItem("Exit");
            tsmiExit.Click += (s, e) => CCEHandler(null, null);

            cmsMenu.Items.Add(tsmiToggle);
            cmsMenu.Items.Add(new ToolStripSeparator());
            cmsMenu.Items.Add(tsmiExit);

            niTrayIcon.ContextMenuStrip = cmsMenu;
        }

        // 禁用 Console 的關閉按鈕
        static void DisableCloseButton()
        {
            IntPtr hConsole = GetConsoleWindow();
            IntPtr hMenu = GetSystemMenu(hConsole, false);
            if (hMenu != IntPtr.Zero)
                DeleteMenu(hMenu, 0xF060, 0x00000000);
        }

        // 切換 Console 視窗顯示/隱藏
        static void ToggleConsoleWindow()
        {
            var handle = GetConsoleWindow();
            if (bConsoleVisible)
            {
                ShowWindow(handle, SW_HIDE);
                bConsoleVisible = false;
            }
            else
            {
                ShowWindow(handle, SW_SHOW);
                SetForegroundWindow(handle);
                bConsoleVisible = true;
            }
        }

        static async Task RunMainLoopAsync(string[] args, bool bRunInTerminal)
        {
            bool bRemoteServer = false;
            bool bIgnoreCertificate = false;

            string sTargetServer = "http://localhost:";
            string sTargetPort = "";
            string sTargetUsername = "";
            string sTargetPassword = "";

            // 讀取參數
            if (args.Length > 0)
            {
                int iArgumentIndex = 0;

                // 尝试 Uri 解析
                if (Uri.TryCreate(args[0], UriKind.Absolute, out Uri targetUri))
                {
                    if ((targetUri.Port > 0) && (targetUri.Port <= 65535))
                    {
                        sTargetPort = targetUri.Port.ToString();
                        sTargetServer = targetUri.Scheme + "://" + targetUri.Host + ":" + sTargetPort;
                        if (targetUri.AbsolutePath != "/")
                        {
                            sTargetServer += targetUri.AbsolutePath;
                        }

                        if (args.Length >= 3)
                        {
                            sTargetUsername = args[1];
                            sTargetPassword = args[2];
                            bRemoteServer = true;
                            iArgumentIndex = 3;
                        }
                        else
                        {
                            iArgumentIndex = 1;
                        }
                    }
                    else
                    {
                        ShowErrorMessage("illegal server address: " + args[0]);
                        if (niTrayIcon != null)
                            return;
                    }
                }
                else
                {
                    int iColonIndex = args[0].IndexOf(':');

                    if (iColonIndex != -1)
                    {
                        // 例如 127.0.0.1:8080
                        sTargetPort = args[0].Substring(iColonIndex + 1);
                        if ((args.Length >= 3) && int.TryParse(sTargetPort, out int j) && (j > 0) && (j <= 65535))
                        {
                            sTargetServer = "http://" + args[0];
                            sTargetUsername = args[1];
                            sTargetPassword = args[2];
                            bRemoteServer = true;

                            iArgumentIndex += 3;
                        }
                        else
                        {
                            ShowErrorMessage("illegal server address: " + args[0]);
                            if (niTrayIcon != null)
                                return;
                        }
                    }
                    else if (int.TryParse(args[0], out int k) && (k > 0) && (k <= 65535))
                    {
                        // 纯端口：本机 http://localhost:port
                        sTargetPort = args[0];
                        sTargetServer += sTargetPort;

                        iArgumentIndex += 1;
                    }
                }

                for (int i = iArgumentIndex; i < args.Length; ++i)
                {
                    if (args[i].Equals("/i", StringComparison.OrdinalIgnoreCase) || args[i].Equals("-i", StringComparison.OrdinalIgnoreCase))
                    {
                        if (((i + 1) < args.Length) && double.TryParse(args[i + 1], out double d) && (d >= 1))
                        {
                            dLoopIntervalSeconds = d;

                            i += 1;
                            Console.WriteLine("loop interval: " + dLoopIntervalSeconds + " sec.");
                        }
                        else
                        {
                            Console.WriteLine("illegal loop interval argument!");
                        }
                    }
                    else if (args[i].Equals("/insecure", StringComparison.OrdinalIgnoreCase) || args[i].Equals("-insecure", StringComparison.OrdinalIgnoreCase))
                    {
                        // 忽略 HTTPS 证书错误
                        bIgnoreCertificate = true;
                        Console.WriteLine("WARNING: ignore TLS certificate errors is ENABLED.");
                    }
                }
            }

            if (sTargetPort == "")
            {
                string sWebUI = @"WebUI";
                string sPort = "Port=";
                string sAppDataDir = Environment.GetEnvironmentVariable("APPDATA");
                if (sAppDataDir != null)
                {
                    string sQbittorrentIniFile = Path.Combine(sAppDataDir, "qBittorrent\\qBittorrent.ini");
                    if (File.Exists(sQbittorrentIniFile))
                    {
                        string sQbittorrentIniContent = File.ReadAllText(sQbittorrentIniFile, Encoding.UTF8);
                        int iStartIndex = sQbittorrentIniContent.IndexOf(sWebUI);
                        if (iStartIndex >= 0)
                        {
                            iStartIndex += sWebUI.Length;
                            iStartIndex = sQbittorrentIniContent.IndexOf(sPort, iStartIndex);
                            if (iStartIndex >= 0)
                            {
                                iStartIndex += sPort.Length;
                                sTargetPort = sQbittorrentIniContent.Substring(iStartIndex, sQbittorrentIniContent.IndexOf('\n', iStartIndex) - iStartIndex).Trim();
                                if (int.TryParse(sTargetPort, out int i) && (i > 0) && (i <= 65535))
                                    sTargetServer += sTargetPort;
                                else
                                    sTargetPort = "";
                            }
                        }
                    }
                }
            }

            // 取得 port number
            while (sTargetPort == "")
            {
                ShowErrorMessage("Configuration Error: Port not detected!");

                Console.Write("Port Number = ");
                args = Console.ReadLine().Split(' ');
                if ((args.Length > 0) && int.TryParse(args[0], out int i) && (i > 0) && (i <= 65535))
                {
                    sTargetPort = args[0];
                    sTargetServer += sTargetPort;
                }
            }

            if (bRunInTerminal)
            {
                Console.Title += "          " + sTargetServer;
            }
            Console.WriteLine("server address:\t\t" + sTargetServer);

            HttpClientHandler handler;
            if (bIgnoreCertificate)
            {
                handler = new HttpClientHandler
                {
                    ServerCertificateCustomValidationCallback = (message, cert, chain, errors) => true
                };
            }
            else
            {
                handler = new HttpClientHandler();
            }
            client = new HttpClient(handler);

            if (bRemoteServer)
            {
                try
                {
                    (await client.PostAsync(sTargetServer + sAuth_login, new FormUrlEncodedContent(new Dictionary<string, string>() { { "username", sTargetUsername }, { "password", sTargetPassword } }))).EnsureSuccessStatusCode();
                }
                catch (Exception ex)
                {
                    bool bCertError = false;

                    Exception inner = ex;
                    while (inner != null)
                    {
                        if (inner is WebException webEx && webEx.Status == WebExceptionStatus.TrustFailure)
                        {
                            bCertError = true;
                            break;
                        }
                        inner = inner.InnerException;
                    }

                    ShowErrorMessage("Login failed: " + sTargetServer);
                    if (bCertError)
                        Console.WriteLine("TLS error. Try use /insecure to ignore.");

                    if (niTrayIcon != null)
                        return;
                }
            }

            TimeSpan tsLoopInterval = TimeSpan.FromSeconds(dLoopIntervalSeconds);

            // 取得 WebAPI 版本
            string responseBody = "";
            while (responseBody == "")
            {
                try
                {
                    responseBody = await client.GetStringAsync(sTargetServer + sApp_webapiVersion);
                }
                catch (Exception ex)
                {
                    bool bCertError = false;

                    Exception inner = ex;
                    while (inner != null)
                    {
                        if (inner is WebException webEx && webEx.Status == WebExceptionStatus.TrustFailure)
                        {
                            bCertError = true;
                            break;
                        }
                        inner = inner.InnerException;
                    }

                    Console.WriteLine("Can't connect to qBittorrent WebUI, wait " + dLoopIntervalSeconds + " sec. to reconnect!");
                    if (bCertError)
                        Console.WriteLine("TLS error. Try use /insecure to ignore.");

                    Thread.Sleep(tsLoopInterval);
                }
            }

            // WebAPI 版本需 >= 2.3
            {
                string[] saVersion = responseBody.Split('.');
                if ((saVersion.Length < 2) || !int.TryParse(saVersion[0], out int iMajorVersion) || (iMajorVersion < 2) || !int.TryParse(saVersion[1], out int iMinorVersion) || ((iMajorVersion == 2) && (iMinorVersion < 3)))
                {
                    ShowErrorMessage("Version Error: qBittorrent >= 2.3 required.");
                    if (niTrayIcon != null)
                        return;
                }
            }

            DateTime dtLastResetTime = DateTime.Now;
            Console.WriteLine(dtLastResetTime + ", Reset banned IPs!");
            await client.PostAsync(sTargetServer + sApp_setPreferences, new FormUrlEncodedContent(new Dictionary<string, string>() { { "json", "{\"banned_IPs\":\"\"}" } }));

            string sDecimalFormat = "#0.###";

            Dictionary<string, bool> dPublicTorrents = new Dictionary<string, bool>();
            Dictionary<string, long> dTorrentSizes = new Dictionary<string, long>();
            Dictionary<string, long> dTorrentPieceSizes = new Dictionary<string, long>();
            Dictionary<string, Dictionary<string, decimal>> dTorrentPeerProgresses = new Dictionary<string, Dictionary<string, decimal>>();
            HashSet<string> hsActiveTorrents = new HashSet<string>();
            HashSet<string> hsBannedNetworks = new HashSet<string>();
            Dictionary<string, HashSet<string>> dBannedPeerNetworks = new Dictionary<string, HashSet<string>>();

            StringBuilder sbBanPeers = new StringBuilder();

            while (true)
            {
                try
                {
                    DateTime dtLoopStartTime = DateTime.Now;

                    TimeSpan tsDuration = dtLoopStartTime - dtLastResetTime;
                    if (tsDuration.Days >= 1)
                    {
                        dtLastResetTime = dtLoopStartTime;
                        Console.WriteLine(dtLastResetTime + ", Reset banned IPs, reset interval: " + tsDuration.TotalDays + " days");
                        hsBannedNetworks.Clear();
                        foreach (string sNetwork in dBannedPeerNetworks.Keys)
                            dBannedPeerNetworks[sNetwork].Clear();
                        dBannedPeerNetworks.Clear();
                        foreach (string sTorrentHash in dTorrentPeerProgresses.Keys)
                            dTorrentPeerProgresses[sTorrentHash].Clear();
                        dTorrentPeerProgresses.Clear();
                        await client.PostAsync(sTargetServer + sApp_setPreferences, new FormUrlEncodedContent(new Dictionary<string, string>() { { "json", "{\"banned_IPs\":\"\"}" } }));
                    }

                    // 取得 torrent hash
                    responseBody = "";
                    while (responseBody == "")
                    {
                        try
                        {
                            if (bRemoteServer)
                                (await client.PostAsync(sTargetServer + sAuth_login, new FormUrlEncodedContent(new Dictionary<string, string>() { { "username", sTargetUsername }, { "password", sTargetPassword } }))).EnsureSuccessStatusCode();
                            responseBody = await client.GetStringAsync(sTargetServer + sSync_maindata);
                        }
                        catch
                        {
                            Console.WriteLine("Can't connect to qBittorrent WebUI, wait " + dLoopIntervalSeconds + " sec. to reconnect!");
                            Thread.Sleep(tsLoopInterval);
                        }
                    }

                    int iResponseStartIndex = responseBody.IndexOf(sTorrentsObjectText);
                    int iResponseEndIndex;
                    if ((iResponseStartIndex == -1) || !responseBody.Substring(0, iResponseStartIndex).Contains(sFullUpdateText))
                        throw new Exception("Can't get torrents info!");

                    int iTorrentCount = 0;
                    int iPublicTorrentCount = 0;

                    iResponseStartIndex += sTorrentsObjectText.Length;
                    while (iResponseStartIndex != -1)
                    {
                        ++iResponseStartIndex;
                        iResponseEndIndex = responseBody.IndexOf('"', iResponseStartIndex);
                        string sTorrentHash = responseBody.Substring(iResponseStartIndex, iResponseEndIndex - iResponseStartIndex);
                        ++iTorrentCount;

                        iResponseStartIndex = responseBody.IndexOf(sNameFieldText, iResponseEndIndex) + sNameFieldText.Length;
                        iResponseEndIndex = responseBody.IndexOf('"', iResponseStartIndex);
                        string sTorrentName = responseBody.Substring(iResponseStartIndex, iResponseEndIndex - iResponseStartIndex);

                        if (!dPublicTorrents.ContainsKey(sTorrentHash))
                        {
                            string trackersBody = await client.GetStringAsync(sTargetServer + sTorrentsTrackers + sTorrentHash);

                            // BT (非 PT): 啟用 DHT 或 Tracker 數 > 3
                            int iTrackersIndex = trackersBody.IndexOf("[DHT]");
                            bool bDhtEnabled = trackersBody[trackersBody.LastIndexOf(sStatusFieldText, iTrackersIndex) + sStatusFieldText.Length] != '0';
                            if (bDhtEnabled)
                            {
                                dPublicTorrents[sTorrentHash] = true;
                            }
                            else
                            {
                                // 排除 [DHT]、[PeX]、[LSD]
                                int iTrackersCount = -3;
                                iTrackersIndex = trackersBody.IndexOf(sUrlFieldText);
                                while (iTrackersIndex != -1)
                                {
                                    ++iTrackersCount;
                                    iTrackersIndex = trackersBody.IndexOf(sUrlFieldText, iTrackersIndex + sUrlFieldText.Length);
                                }
                                dPublicTorrents[sTorrentHash] = iTrackersCount > 3;
                            }

                            if (dPublicTorrents[sTorrentHash])
                            {
                                string propertiesBody = await client.GetStringAsync(sTargetServer + sTorrentsProperties + sTorrentHash);

                                int iPropertiesStartIndex = propertiesBody.IndexOf(sPieceSizeFieldText) + sPieceSizeFieldText.Length;
                                int iPropertiesEndIndex = propertiesBody.IndexOf(',', iPropertiesStartIndex);
                                dTorrentPieceSizes[sTorrentHash] = long.Parse(propertiesBody.Substring(iPropertiesStartIndex, iPropertiesEndIndex - iPropertiesStartIndex));

                                iPropertiesStartIndex = propertiesBody.IndexOf(sTotalSizeFieldText, iPropertiesEndIndex) + sTotalSizeFieldText.Length;
                                iPropertiesEndIndex = propertiesBody.IndexOf(',', iPropertiesStartIndex);
                                dTorrentSizes[sTorrentHash] = long.Parse(propertiesBody.Substring(iPropertiesStartIndex, iPropertiesEndIndex - iPropertiesStartIndex));
                            }
                        }

                        // 取得 peers (僅限於 BT 種子)
                        if (dPublicTorrents[sTorrentHash])
                        {
                            ++iPublicTorrentCount;

                            hsActiveTorrents.Add(sTorrentHash);
                            if (!dTorrentPeerProgresses.ContainsKey(sTorrentHash))
                                dTorrentPeerProgresses[sTorrentHash] = new Dictionary<string, decimal>();
                            Dictionary<string, decimal> dPeerInitialProgresses = dTorrentPeerProgresses[sTorrentHash];

                            Dictionary<string, HashSet<string>> dPeerNetworks = new Dictionary<string, HashSet<string>>();
                            Dictionary<string, string> dPeerToClients = new Dictionary<string, string>();

                            string peersBody = await client.GetStringAsync(sTargetServer + sSync_torrentPeers + sTorrentHash);

                            int iPeersStartIndex = peersBody.IndexOf(sPeersObjectText);
                            int iPeersEndIndex;
                            if ((iPeersStartIndex == -1) || !peersBody.StartsWith(sTorrentPeersStartText))
                                throw new Exception("Can't get peers list!");

                            iPeersStartIndex += sPeersObjectText.Length;
                            while (iPeersStartIndex != -1)
                            {
                                ++iPeersStartIndex;
                                iPeersEndIndex = peersBody.IndexOf('"', iPeersStartIndex);

                                // 無 peer
                                if (iPeersEndIndex - iPeersStartIndex == 1)
                                    break;

                                string sPeer = peersBody.Substring(iPeersStartIndex, iPeersEndIndex - iPeersStartIndex);

                                iPeersStartIndex = peersBody.IndexOf(sClientFieldText, iPeersEndIndex) + sClientFieldText.Length + 1;
                                iPeersEndIndex = peersBody.IndexOf(',', iPeersStartIndex) - 1;
                                string sClient = peersBody.Substring(iPeersStartIndex, iPeersEndIndex - iPeersStartIndex);

                                iPeersStartIndex = peersBody.IndexOf(sCountryCodeFieldText, iPeersEndIndex) + sCountryCodeFieldText.Length + 1;
                                iPeersEndIndex = peersBody.IndexOf(',', iPeersStartIndex) - 1;
                                string sCountryCode = peersBody.Substring(iPeersStartIndex, iPeersEndIndex - iPeersStartIndex);

                                iPeersStartIndex = peersBody.IndexOf(sDownloadedFieldText, iPeersEndIndex) + sDownloadedFieldText.Length;
                                iPeersEndIndex = peersBody.IndexOf(',', iPeersStartIndex);
                                long lDownloaded = long.Parse(peersBody.Substring(iPeersStartIndex, iPeersEndIndex - iPeersStartIndex));

                                iPeersStartIndex = peersBody.IndexOf(sFlagsFieldText, iPeersEndIndex) + sFlagsFieldText.Length;
                                iPeersEndIndex = peersBody.IndexOf('"', iPeersStartIndex);
                                string sFlags = peersBody.Substring(iPeersStartIndex, iPeersEndIndex - iPeersStartIndex);

                                iPeersStartIndex = peersBody.IndexOf(sPortFieldText, iPeersEndIndex) + sPortFieldText.Length;
                                iPeersEndIndex = peersBody.IndexOf(",", iPeersStartIndex);
                                int iPort = int.Parse(peersBody.Substring(iPeersStartIndex, iPeersEndIndex - iPeersStartIndex));

                                iPeersStartIndex = peersBody.IndexOf(sProgressFieldText, iPeersEndIndex) + sProgressFieldText.Length;
                                iPeersEndIndex = peersBody.IndexOf(",", iPeersStartIndex);
                                decimal dmProgress = decimal.Parse(peersBody.Substring(iPeersStartIndex, iPeersEndIndex - iPeersStartIndex), System.Globalization.NumberStyles.AllowDecimalPoint | System.Globalization.NumberStyles.AllowExponent);

                                iPeersStartIndex = peersBody.IndexOf(sUploadedFieldText, iPeersEndIndex) + sUploadedFieldText.Length;
                                iPeersEndIndex = peersBody.IndexOf('}', iPeersStartIndex);
                                long lUploaded = long.Parse(peersBody.Substring(iPeersStartIndex, iPeersEndIndex - iPeersStartIndex));

                                // 找下一個 peer：先找每個 peer 最後一欄 uploaded，再看結尾字串是 "}," 或 "}}"
                                iPeersStartIndex = iPeersEndIndex + 1;
                                if (peersBody[iPeersStartIndex] == ',')
                                    ++iPeersStartIndex;
                                else
                                    iPeersStartIndex = -1;

                                // 判斷是否要 ban 該 peer
                                bool bBanPeer = false;

                                // 判斷 peer 所屬的 network
                                string sNetwork = "";
                                {
                                    char cIpGroupSeparator = '.';
                                    sNetwork = sPeer;
                                    if (sPeer.StartsWith("[::ffff:"))
                                        sNetwork = sNetwork.Substring("[::ffff:".Length);
                                    else if (sPeer[0] == '[')
                                        cIpGroupSeparator = ':';
                                    int iIndex = 0;
                                    for (int i = 0; i < 3; ++i)
                                        iIndex = sNetwork.IndexOf(cIpGroupSeparator, iIndex) + 1;
                                    sNetwork = sNetwork.Substring(0, iIndex);

                                    // 該網段已被 ban
                                    if (hsBannedNetworks.Contains(sNetwork))
                                    {
                                        Console.WriteLine("Banned - Same Network Clients: " + sPeer);
                                        bBanPeer = true;
                                    }
                                    else
                                    {
                                        if (!dPeerNetworks.ContainsKey(sNetwork))
                                            dPeerNetworks[sNetwork] = new HashSet<string>();
                                        dPeerNetworks[sNetwork].Add(sPeer);
                                        dPeerToClients[sPeer] = sClient;
                                    }
                                }

                                // 客戶端名稱只允許 ASCII 可顯示字元、'µ'、'μ'
                                if (!bBanPeer)
                                {
                                    foreach (char c in sClient)
                                    {
                                        if ((c < 0x20) || ((c > 0x7E) && (c != 0xB5) && (c != 0x03BC)))
                                        {
                                            Console.WriteLine("Banned - Weird Client:   " + sClient + ", " + sPeer);
                                            bBanPeer = true;
                                            break;
                                        }
                                    }
                                }

                                // 對方回報的進度是 0 或 對方未曾上傳過
                                if (!bBanPeer && ((dmProgress == 0) || ((lDownloaded == 0) && (dmProgress != 1))))
                                {
                                    if (sClient != "")
                                    {
                                        // 詭異客戶端
                                        if ((sClient.Length < 4) || (sClient[2] == ' ') || sClient.StartsWith("Unknown"))
                                        {
                                            Console.WriteLine("Banned - Weird Client:   " + sClient + ", " + sPeer);
                                            bBanPeer = true;
                                        }
                                        else
                                        {
                                            foreach (string sLeechClient in lsLeechClients)
                                            {
                                                // 吸血客戶端
                                                if (sClient.StartsWith(sLeechClient))
                                                {
                                                    Console.WriteLine("Banned - Leech Client:   " + sClient + ", " + sPeer);
                                                    bBanPeer = true;
                                                    break;
                                                }
                                            }

                                            if (!bBanPeer)
                                            {
                                                foreach (string sAncientClient in lsAncientClients)
                                                {
                                                    // 上古客戶端
                                                    if (sClient.StartsWith(sAncientClient))
                                                    {
                                                        Console.WriteLine("Banned - Ancient Client: " + sClient + ", " + sPeer);
                                                        bBanPeer = true;
                                                        break;
                                                    }
                                                }
                                            }
                                        }
                                    }
                                }

                                if (!bBanPeer && (sFlags.IndexOf('U') != -1) && (dTorrentSizes[sTorrentHash] > 0))
                                {
                                    // 上傳量 > 種子實際大小
                                    if (lUploaded > (dTorrentSizes[sTorrentHash] + 2 * dTorrentPieceSizes[sTorrentHash]))
                                    {
                                        Console.WriteLine("Banned - Uploaded " + ((decimal)lUploaded / 1024 / 1024).ToString(sDecimalFormat) + " MB > Torrent size " + ((decimal)dTorrentSizes[sTorrentHash] / 1024 / 1024).ToString(sDecimalFormat) + " MB: " + sClient + ", " + sPeer);
                                        bBanPeer = true;
                                    }
                                    // 上傳了 10 MB 後，對方回報的進度仍為 0
                                    else if ((dmProgress == 0) && (lUploaded > 10 * 1024 * 1024) && (lUploaded > (2 * dTorrentPieceSizes[sTorrentHash])))
                                    {
                                        Console.WriteLine("Banned - Uploaded > 10 MB & Progress = 0%: " + sClient + ", " + sPeer);
                                        bBanPeer = true;
                                    }
                                    // 記錄各 peer 最初的進度
                                    else if (!dPeerInitialProgresses.ContainsKey(sPeer))
                                    {
                                        decimal dmInitialProgress = dmProgress - (decimal)lUploaded / dTorrentSizes[sTorrentHash];
                                        if (dmInitialProgress < 0)
                                            dmInitialProgress = 0;
                                        dPeerInitialProgresses[sPeer] = dmInitialProgress;
                                    }
                                    // 現在進度 < 最初進度
                                    else if (dmProgress < dPeerInitialProgresses[sPeer])
                                    {
                                        Console.WriteLine("Banned - Progress = " + (dmProgress * 100).ToString(sDecimalFormat) + "% < initial = " + (dPeerInitialProgresses[sPeer] * 100).ToString(sDecimalFormat) + "%: " + sClient + ", " + sPeer);
                                        bBanPeer = true;
                                    }
                                    // 預估進度 > 對方回報的進度，預估進度 = (上傳量 - 容許誤差) / 種子實際大小
                                    else if ((dTorrentSizes[sTorrentHash] > lProgressCheckBoundarySize) && ((lUploaded - lProgressCheckBoundarySize) > (dTorrentSizes[sTorrentHash] * (dmProgress - dPeerInitialProgresses[sPeer]))))
                                    {
                                        Console.WriteLine("Banned - Uploaded = " + ((decimal)lUploaded * 100 / dTorrentSizes[sTorrentHash]).ToString(sDecimalFormat) + "% > Progress = " + ((dmProgress - dPeerInitialProgresses[sPeer]) * 100).ToString(sDecimalFormat) + "%: " + sClient + ", " + sPeer);
                                        bBanPeer = true;
                                    }
                                }

                                if (bBanPeer)
                                {
                                    sbBanPeers.Append(sPeer + "|");

                                    if (!hsBannedNetworks.Contains(sNetwork))
                                    {
                                        if (!dBannedPeerNetworks.ContainsKey(sNetwork))
                                            dBannedPeerNetworks[sNetwork] = new HashSet<string>();
                                        dBannedPeerNetworks[sNetwork].Add(sPeer);
                                        // 同一網段下有 5 個不同 IP 連線都被 ban 了
                                        if (dBannedPeerNetworks[sNetwork].Count == 5)
                                        {
                                            Console.WriteLine("Banned - Network: " + sNetwork + "*" + ((sNetwork[0] == '[') ? "]" : ""));
                                            hsBannedNetworks.Add(sNetwork);
                                            dBannedPeerNetworks[sNetwork].Clear();
                                            dBannedPeerNetworks.Remove(sNetwork);
                                            dPeerNetworks[sNetwork].Clear();
                                            dPeerNetworks.Remove(sNetwork);
                                        }
                                    }
                                }
                            }

                            foreach (string sNetwork in new List<string>(dPeerNetworks.Keys))
                            {
                                // 同一網段下有 >= 5 個不同 IP 連線
                                if (dPeerNetworks[sNetwork].Count >= 5)
                                {
                                    Console.WriteLine("Banned - Network: " + sNetwork + "*" + ((sNetwork[0] == '[') ? "]" : ""));
                                    hsBannedNetworks.Add(sNetwork);
                                    foreach (string sPeer in dPeerNetworks[sNetwork])
                                    {
                                        Console.WriteLine("Banned - Same Network Clients: " + dPeerToClients[sPeer] + (dPeerToClients[sPeer].Length > 0 ? ", " : "") + sPeer);
                                        sbBanPeers.Append(sPeer + "|");
                                    }
                                }
                                dPeerNetworks[sNetwork].Clear();
                            }
                            dPeerNetworks.Clear();

                            // 某些情況下，有可能 "種子實際大小 = -1"，移除種子相關紀錄，待下一輪重新檢測
                            if (dTorrentSizes[sTorrentHash] <= 0)
                            {
                                dPublicTorrents.Remove(sTorrentHash);
                                dTorrentSizes.Remove(sTorrentHash);
                                dTorrentPieceSizes.Remove(sTorrentHash);
                                dTorrentPeerProgresses[sTorrentHash].Clear();
                                dTorrentPeerProgresses.Remove(sTorrentHash);
                            }
                        }

                        // 找下一個 torrent hash：先找每個 torrent 最後一欄 upspeed，再看結尾字串是 "}," 或 "}}"
                        iResponseStartIndex = responseBody.IndexOf(sUpspeedFieldText, iResponseEndIndex);
                        if (iResponseStartIndex != -1)
                        {
                            iResponseStartIndex = responseBody.IndexOf('}', iResponseStartIndex) + 1;
                            if (responseBody[iResponseStartIndex] == ',')
                                ++iResponseStartIndex;
                            else
                                iResponseStartIndex = -1;
                        }
                    }

                    if (sbBanPeers.Length > 0)
                    {
                        sbBanPeers.Remove(sbBanPeers.Length - 1, 1);

                        await client.PostAsync(sTargetServer + sTransfer_banpeers, new FormUrlEncodedContent(new Dictionary<string, string>() { { "peers", sbBanPeers.ToString() } }));

                        sbBanPeers.Clear();
                    }

                    // 移除非作用中的種子
                    foreach (string sTorrentHash in new List<string>(dTorrentSizes.Keys))
                    {
                        if (!hsActiveTorrents.Contains(sTorrentHash))
                        {
                            dPublicTorrents.Remove(sTorrentHash);
                            dTorrentSizes.Remove(sTorrentHash);
                            dTorrentPieceSizes.Remove(sTorrentHash);
                            dTorrentPeerProgresses[sTorrentHash].Clear();
                            dTorrentPeerProgresses.Remove(sTorrentHash);
                        }
                    }
                    hsActiveTorrents.Clear();

                    DateTime dtLoopEndTime = DateTime.Now;
                    tsDuration = dtLoopEndTime - dtLoopStartTime;
                    Console.WriteLine(dtLoopEndTime + ", all/pt/bt: " + iTorrentCount + "/" + (iTorrentCount - iPublicTorrentCount) + "/" + iPublicTorrentCount + ", interval: " + dLoopIntervalSeconds + " sec., cost: " + tsDuration.TotalSeconds + " sec.");

                    TimeSpan tsSleep = tsLoopInterval - (DateTime.Now - dtLoopStartTime);
                    if (tsSleep > TimeSpan.Zero)
                        Thread.Sleep(tsSleep);
                }
                catch (Exception ex)
                {
                    do
                    {
                        Console.WriteLine(ex.Message + "\t" + DateTime.Now);
                        ex = ex.InnerException;
                    } while (ex != null);
                    Thread.Sleep(iPauseBeforeExitMs);
                }
            }
        }
    }
}
