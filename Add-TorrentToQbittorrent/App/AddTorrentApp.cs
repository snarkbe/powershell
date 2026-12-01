// Add-TorrentToQbittorrent - native Windows (WinForms) front-end.
// Uploads .torrent files and magnet links to a remote qBittorrent instance via Web API v2.
// Built with the C# 5 compiler shipped with .NET Framework 4.x (see build.ps1),
// so the syntax deliberately avoids C# 6+ features.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: System.Reflection.AssemblyTitle("Add torrent to qBittorrent")]
[assembly: System.Reflection.AssemblyProduct("Add-TorrentToQbittorrent")]
[assembly: System.Reflection.AssemblyVersion("1.0.0.0")]

namespace QbtTorrentAdder
{
    internal static class Program
    {
        private const string MutexName = "Local\\QbtTorrentAdder_SingleInstance";

        internal static string PipeName
        {
            get { return "QbtTorrentAdder_" + Environment.UserName; }
        }

        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        [STAThread]
        private static int Main(string[] args)
        {
            try { SetProcessDPIAware(); } catch { }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            List<string> files = NormalizeArgs(args);

            bool isPrimary;
            using (Mutex mutex = new Mutex(true, MutexName, out isPrimary))
            {
                // Explorer starts one process per selected file: hand them to the running window.
                if (!isPrimary && files.Count > 0 && TryForward(files))
                {
                    return 0;
                }

                MainForm form = new MainForm(files);
                if (isPrimary)
                {
                    StartPipeServer(form);
                }
                Application.Run(form);
                return form.ExitCode;
            }
        }

        private static List<string> NormalizeArgs(string[] args)
        {
            List<string> result = new List<string>();
            foreach (string raw in args)
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                string p = raw.Trim().Trim('"');
                if (!Magnet.IsMagnet(p))
                {
                    try { p = Path.GetFullPath(p); } catch { }
                }
                result.Add(p);
            }
            return result;
        }

        private static bool TryForward(List<string> files)
        {
            try
            {
                using (NamedPipeClientStream client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out))
                {
                    client.Connect(3000);
                    using (StreamWriter writer = new StreamWriter(client, new UTF8Encoding(false)))
                    {
                        foreach (string f in files) writer.WriteLine(f);
                        writer.Flush();
                    }
                }
                return true;
            }
            catch
            {
                return false; // Fall back to opening our own window.
            }
        }

        private static void StartPipeServer(MainForm form)
        {
            Thread t = new Thread(delegate ()
            {
                while (true)
                {
                    try
                    {
                        using (NamedPipeServerStream server = new NamedPipeServerStream(PipeName, PipeDirection.In, 1))
                        {
                            server.WaitForConnection();
                            List<string> received = new List<string>();
                            using (StreamReader reader = new StreamReader(server, Encoding.UTF8))
                            {
                                string line;
                                while ((line = reader.ReadLine()) != null)
                                {
                                    if (!string.IsNullOrWhiteSpace(line)) received.Add(line.Trim());
                                }
                            }
                            if (received.Count > 0 && form.IsHandleCreated && !form.IsDisposed)
                            {
                                form.BeginInvoke((MethodInvoker)delegate { form.AddFiles(received, true); });
                            }
                        }
                    }
                    catch
                    {
                        Thread.Sleep(200);
                    }
                }
            });
            t.IsBackground = true;
            t.Start();
        }
    }

    // ------------------------------------------------------------------ Magnet links

    internal static class Magnet
    {
        public static bool IsMagnet(string s)
        {
            return s != null && s.TrimStart().StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase);
        }

        // Returns the value of the first "key=" parameter of a magnet URI, URL-decoded, or null.
        private static string GetParam(string magnet, string key)
        {
            int q = magnet.IndexOf('?');
            if (q < 0) return null;
            foreach (string part in magnet.Substring(q + 1).Split('&'))
            {
                int eq = part.IndexOf('=');
                if (eq <= 0) continue;
                if (!string.Equals(part.Substring(0, eq), key, StringComparison.OrdinalIgnoreCase)) continue;
                string v = part.Substring(eq + 1).Replace('+', ' ');
                try { v = Uri.UnescapeDataString(v); } catch { }
                return v.Trim();
            }
            return null;
        }

        // Info-hash (btih / btmh) used to recognise the same link added twice.
        public static string Hash(string magnet)
        {
            string xt = GetParam(magnet, "xt");
            if (string.IsNullOrEmpty(xt)) return null;
            int colon = xt.LastIndexOf(':');
            return (colon >= 0 ? xt.Substring(colon + 1) : xt).ToLowerInvariant();
        }

        public static string DisplayName(string magnet)
        {
            string dn = GetParam(magnet, "dn");
            if (!string.IsNullOrEmpty(dn)) return dn;
            string hash = Hash(magnet);
            return string.IsNullOrEmpty(hash) ? "Magnet link" : "Magnet " + hash;
        }

        // Extracts every magnet link from free text (clipboard, dragged text, ...).
        public static List<string> FindAll(string text)
        {
            List<string> result = new List<string>();
            if (string.IsNullOrEmpty(text)) return result;
            int i = 0;
            while ((i = text.IndexOf("magnet:?", i, StringComparison.OrdinalIgnoreCase)) >= 0)
            {
                int end = i;
                while (end < text.Length && !char.IsWhiteSpace(text[end]) && text[end] != '"' && text[end] != '<' && text[end] != '>') end++;
                result.Add(text.Substring(i, end - i));
                i = end;
            }
            return result;
        }
    }

    // ------------------------------------------------------------------ Config

    internal sealed class QbtConfig
    {
        public string Host;
        public int Port;
        public string User;
        public string Password;
        public bool UseHttps;
        public bool IgnoreCert;
        public string SavePath;
        public string Category;
        public bool Paused;
        public bool Sequential;
        public bool FirstLastPiecePrio;
        public bool DeleteAfterAdd = true;
        public int SuccessCloseSeconds = 4;

        public string BaseUrl
        {
            get { return (UseHttps ? "https" : "http") + "://" + Host + ":" + Port; }
        }

        public static string ConfigPath
        {
            get
            {
                string dir = Path.GetDirectoryName(Application.ExecutablePath);
                return Path.Combine(dir, "qBittorrentConfig.json");
            }
        }

        public static QbtConfig Load()
        {
            string path = ConfigPath;
            if (!File.Exists(path))
            {
                throw new Exception("Configuration file not found:\n" + path +
                    "\n\nCopy qBittorrentConfig.sample.json to qBittorrentConfig.json next to the executable and fill it in.");
            }

            Dictionary<string, object> d;
            try
            {
                d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(path));
            }
            catch (Exception ex)
            {
                throw new Exception("Unable to parse " + Path.GetFileName(path) + ": " + ex.Message);
            }
            if (d == null) throw new Exception("Configuration file is empty.");

            QbtConfig c = new QbtConfig();
            c.Host = GetString(d, "qbtHost");
            c.Port = GetInt(d, "qbtPort", 8080);
            c.User = GetString(d, "qbtUser");
            c.Password = GetString(d, "qbtPassword");
            c.UseHttps = GetBool(d, "useHttps", false);
            c.IgnoreCert = GetBool(d, "ignoreCert", false);
            c.SavePath = GetString(d, "savePath");
            c.Category = GetString(d, "category");
            c.Paused = GetBool(d, "paused", false);
            c.Sequential = GetBool(d, "sequential", false);
            c.FirstLastPiecePrio = GetBool(d, "firstLastPiecePrio", false);
            c.DeleteAfterAdd = GetBool(d, "deleteAfterAdd", true);
            c.SuccessCloseSeconds = GetInt(d, "successCloseSeconds", 4);

            if (string.IsNullOrWhiteSpace(c.Host)) throw new Exception("'qbtHost' is not configured.");
            if (string.IsNullOrWhiteSpace(c.User)) throw new Exception("'qbtUser' is not configured.");
            if (string.IsNullOrWhiteSpace(c.Password)) throw new Exception("'qbtPassword' is not configured.");
            if (c.Port <= 0 || c.Port > 65535) throw new Exception("'qbtPort' must be between 1 and 65535 (current: " + c.Port + ").");
            return c;
        }

        private static string GetString(Dictionary<string, object> d, string key)
        {
            object v;
            return d.TryGetValue(key, out v) && v != null ? Convert.ToString(v).Trim() : null;
        }

        private static int GetInt(Dictionary<string, object> d, string key, int def)
        {
            object v;
            if (!d.TryGetValue(key, out v) || v == null) return def;
            try { return Convert.ToInt32(v); } catch { return def; }
        }

        private static bool GetBool(Dictionary<string, object> d, string key, bool def)
        {
            object v;
            if (!d.TryGetValue(key, out v) || v == null) return def;
            try { return Convert.ToBoolean(v); } catch { return def; }
        }
    }

    // ------------------------------------------------------------------ API client

    internal enum AddOutcome { Added, AlreadyPresent }

    internal sealed class QbtClient : IDisposable
    {
        private readonly QbtConfig cfg;
        private readonly HttpClient http;
        private bool loggedIn;

        public QbtClient(QbtConfig cfg)
        {
            this.cfg = cfg;
            ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072 /* Tls12 */ | SecurityProtocolType.Tls;
            if (cfg.IgnoreCert)
            {
                ServicePointManager.ServerCertificateValidationCallback = delegate { return true; };
            }
            HttpClientHandler handler = new HttpClientHandler();
            handler.CookieContainer = new CookieContainer();
            handler.UseCookies = true;
            http = new HttpClient(handler);
            http.Timeout = TimeSpan.FromSeconds(30);
            http.DefaultRequestHeaders.UserAgent.ParseAdd("QbtTorrentAdder/1.0");
        }

        private async Task LoginAsync()
        {
            FormUrlEncodedContent content = new FormUrlEncodedContent(new[]
            {
                new KeyValuePair<string, string>("username", cfg.User),
                new KeyValuePair<string, string>("password", cfg.Password)
            });
            HttpResponseMessage resp = await http.PostAsync(cfg.BaseUrl + "/api/v2/auth/login", content);
            string body = (await resp.Content.ReadAsStringAsync()).Trim();

            if (resp.StatusCode == HttpStatusCode.Forbidden)
                throw new Exception("qBittorrent refused the login (HTTP 403). Your IP may be banned after too many failed attempts.");
            if (!resp.IsSuccessStatusCode)
                throw new Exception("Login failed (HTTP " + (int)resp.StatusCode + ").");
            if (body == "Fails.")
                throw new Exception("Login failed: wrong username or password.");
            loggedIn = true;
        }

        public async Task<AddOutcome> AddAsync(string source)
        {
            bool isMagnet = Magnet.IsMagnet(source);
            byte[] data = isMagnet ? null : File.ReadAllBytes(source);
            if (!loggedIn) await LoginAsync();

            HttpResponseMessage resp = await PostTorrentAsync(source, data);
            if (resp.StatusCode == HttpStatusCode.Forbidden)
            {
                // Session expired: log in again once and retry.
                loggedIn = false;
                await LoginAsync();
                resp = await PostTorrentAsync(source, data);
            }

            string body = (await resp.Content.ReadAsStringAsync()).Trim();
            int code = (int)resp.StatusCode;

            if (code == 200)
            {
                if (body.Length == 0 || body == "Ok.") return AddOutcome.Added;
                if (body == "Fails.") throw new Exception(isMagnet
                    ? "qBittorrent rejected the magnet link (invalid link or already present)."
                    : "qBittorrent rejected the torrent (invalid file or already present).");
                try
                {
                    Dictionary<string, object> json = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(body);
                    int ok = json.ContainsKey("success_count") ? Convert.ToInt32(json["success_count"]) : 0;
                    int ko = json.ContainsKey("failure_count") ? Convert.ToInt32(json["failure_count"]) : 0;
                    if (ok >= 1 && ko == 0) return AddOutcome.Added;
                }
                catch { }
                throw new Exception("Unexpected response from qBittorrent: " + body);
            }
            if (code == 409) return AddOutcome.AlreadyPresent;
            if (code == 415) throw new Exception(isMagnet
                ? "qBittorrent says this is not a valid magnet link (HTTP 415)."
                : "qBittorrent says this is not a valid torrent file (HTTP 415). The file was kept.");
            throw new Exception("Upload failed (HTTP " + code + ")" + (body.Length > 0 ? ": " + body : "."));
        }

        private Task<HttpResponseMessage> PostTorrentAsync(string source, byte[] data)
        {
            MultipartFormDataContent form = new MultipartFormDataContent();
            if (data == null)
            {
                form.Add(new StringContent(source), "urls"); // magnet link
            }
            else
            {
                ByteArrayContent file = new ByteArrayContent(data);
                file.Headers.ContentType = new MediaTypeHeaderValue("application/x-bittorrent");
                form.Add(file, "torrents", Path.GetFileName(source));
            }

            if (!string.IsNullOrWhiteSpace(cfg.SavePath)) form.Add(new StringContent(cfg.SavePath), "savepath");
            if (!string.IsNullOrWhiteSpace(cfg.Category)) form.Add(new StringContent(cfg.Category), "category");
            string paused = cfg.Paused ? "true" : "false";
            form.Add(new StringContent(paused), "paused");   // qBittorrent 4.x
            form.Add(new StringContent(paused), "stopped");  // qBittorrent 5.x
            form.Add(new StringContent(cfg.Sequential ? "true" : "false"), "sequentialDownload");
            form.Add(new StringContent(cfg.FirstLastPiecePrio ? "true" : "false"), "firstLastPiecePrio");

            return http.PostAsync(cfg.BaseUrl + "/api/v2/torrents/add", form);
        }

        public void Dispose()
        {
            http.Dispose();
        }
    }

    // ------------------------------------------------------------------ UI

    internal sealed class MainForm : Form
    {
        private static readonly Color OkColor = Color.FromArgb(16, 124, 16);
        private static readonly Color WarnColor = Color.FromArgb(157, 93, 0);
        private static readonly Color ErrColor = Color.FromArgb(196, 43, 28);

        private readonly Queue<ListViewItem> queue = new Queue<ListViewItem>();
        private readonly HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private readonly Label header;
        private readonly Label hint;
        private readonly ListView list;
        private readonly ProgressBar progress;
        private readonly Label status;
        private readonly Button closeButton;
        private readonly Button registerButton;
        private readonly Button configButton;
        private readonly Button webUiButton;
        private readonly System.Windows.Forms.Timer countdownTimer;

        private QbtConfig config;
        private string configError;
        private QbtClient client;
        private bool busy;
        private bool anyFailure;
        private int countdown;

        public int ExitCode { get; private set; }

        public MainForm(List<string> files)
        {
            Text = "Add torrent to qBittorrent";
            Font = SystemFonts.MessageBoxFont;
            AutoScaleMode = AutoScaleMode.Dpi;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(620, 300);
            MinimumSize = new Size(420, 240);
            AllowDrop = true;
            KeyPreview = true;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            TableLayoutPanel root = new TableLayoutPanel();
            root.Dock = DockStyle.Fill;
            root.Padding = new Padding(12);
            root.ColumnCount = 1;
            root.RowCount = 6;
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Controls.Add(root);

            header = new Label();
            header.AutoSize = true;
            header.Font = new Font(Font.FontFamily, Font.Size * 1.25f, FontStyle.Regular);
            header.Margin = new Padding(0, 0, 0, 2);
            root.Controls.Add(header, 0, 0);

            hint = new Label();
            hint.AutoSize = true;
            hint.ForeColor = SystemColors.GrayText;
            hint.Margin = new Padding(0, 0, 0, 8);
            root.Controls.Add(hint, 0, 1);

            list = new ListView();
            list.Dock = DockStyle.Fill;
            list.View = View.Details;
            list.FullRowSelect = true;
            list.HeaderStyle = ColumnHeaderStyle.Nonclickable;
            list.ShowItemToolTips = true;
            list.Columns.Add("Torrent", 300);
            list.Columns.Add("Status", 260);
            list.Resize += delegate { FitColumns(); };
            list.DoubleClick += delegate { ShowSelectedDetails(); };
            root.Controls.Add(list, 0, 2);

            progress = new ProgressBar();
            progress.Dock = DockStyle.Fill;
            progress.Style = ProgressBarStyle.Marquee;
            progress.MarqueeAnimationSpeed = 30;
            progress.Height = 6;
            progress.Margin = new Padding(0, 6, 0, 0);
            progress.Visible = false;
            root.Controls.Add(progress, 0, 3);

            // Status gets its own line so long messages never push the buttons off-screen.
            status = new Label();
            status.AutoSize = false;
            status.AutoEllipsis = true;
            status.Dock = DockStyle.Fill;
            status.Height = Font.Height + 6;
            status.TextAlign = ContentAlignment.MiddleLeft;
            status.Margin = new Padding(0, 6, 0, 0);
            root.Controls.Add(status, 0, 4);

            // Buttons are right-aligned and wrap to a new line instead of being clipped.
            FlowLayoutPanel buttons = new FlowLayoutPanel();
            buttons.Dock = DockStyle.Fill;
            buttons.AutoSize = true;
            buttons.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            buttons.FlowDirection = FlowDirection.RightToLeft;
            buttons.WrapContents = true;
            buttons.Margin = new Padding(0, 6, 0, 0);
            root.Controls.Add(buttons, 0, 5);

            closeButton = MakeButton("Close");
            closeButton.Click += delegate { Close(); };
            buttons.Controls.Add(closeButton);
            CancelButton = closeButton;

            webUiButton = MakeButton("Open WebUI");
            webUiButton.Click += delegate { OpenWebUi(); };
            buttons.Controls.Add(webUiButton);

            registerButton = MakeButton("Associate .torrent && magnet");
            registerButton.Click += delegate { RegisterAssociation(); };
            buttons.Controls.Add(registerButton);

            configButton = MakeButton("Edit config");
            configButton.Click += delegate { OpenConfig(); };
            buttons.Controls.Add(configButton);

            countdownTimer = new System.Windows.Forms.Timer();
            countdownTimer.Interval = 1000;
            countdownTimer.Tick += delegate { CountdownTick(); };

            DragEnter += delegate (object s, DragEventArgs e)
            {
                e.Effect = ExtractSources(e.Data).Count > 0 ? DragDropEffects.Copy : DragDropEffects.None;
            };
            DragDrop += delegate (object s, DragEventArgs e)
            {
                AddFiles(ExtractSources(e.Data), true);
            };
            KeyDown += delegate (object s, KeyEventArgs e)
            {
                if ((e.Control && e.KeyCode == Keys.V) || (e.Shift && e.KeyCode == Keys.Insert))
                {
                    e.Handled = true;
                    PasteFromClipboard();
                }
            };
            // Any interaction with the window cancels the auto-close.
            list.MouseDown += delegate { StopCountdown(); };

            try { config = QbtConfig.Load(); }
            catch (Exception ex) { configError = ex.Message; }

            header.Text = files.Count > 0 ? "Adding to qBittorrent" : "Add torrent to qBittorrent";
            hint.Text = config != null
                ? "Server: " + config.BaseUrl + (string.IsNullOrEmpty(config.Category) ? "" : "   ·   Category: " + config.Category)
                : "Configuration problem — see below.";
            status.Text = files.Count > 0 ? "" : "Drop .torrent files or magnet links here, or paste a magnet link (Ctrl+V).";

            bool idleMode = files.Count == 0;
            registerButton.Visible = idleMode;
            configButton.Visible = idleMode || config == null;
            webUiButton.Enabled = config != null;

            if (configError != null)
            {
                status.Text = "Configuration error.";
                status.ForeColor = ErrColor;
                anyFailure = true;
                ExitCode = 1;
            }

            Shown += delegate
            {
                if (configError != null)
                {
                    MessageBox.Show(this, configError, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
                AddFiles(files, false);
            };
            FormClosed += delegate
            {
                if (client != null) client.Dispose();
            };
        }

        private Button MakeButton(string text)
        {
            Button b = new Button();
            b.Text = text;
            b.AutoSize = true;
            b.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            b.Padding = new Padding(10, 2, 10, 2);
            b.Margin = new Padding(6, 0, 0, 4);
            return b;
        }

        // Files and/or magnet links carried by a drag-and-drop or clipboard payload.
        private static List<string> ExtractSources(IDataObject data)
        {
            List<string> result = new List<string>();
            if (data == null) return result;
            try
            {
                string[] files = data.GetData(DataFormats.FileDrop) as string[];
                if (files != null) result.AddRange(files);
                if (result.Count == 0)
                {
                    string text = data.GetData(DataFormats.UnicodeText) as string ?? data.GetData(DataFormats.Text) as string;
                    result.AddRange(Magnet.FindAll(text));
                }
            }
            catch { }
            return result;
        }

        private void PasteFromClipboard()
        {
            List<string> sources = new List<string>();
            try { sources = ExtractSources(Clipboard.GetDataObject()); } catch { }
            if (sources.Count == 0)
            {
                if (busy) return;
                status.Text = "The clipboard does not contain a magnet link or .torrent file.";
                status.ForeColor = WarnColor;
                return;
            }
            AddFiles(sources, false);
        }

        private void OpenWebUi()
        {
            StopCountdown();
            if (config == null)
            {
                MessageBox.Show(this, "The WebUI address is unknown because the configuration could not be loaded.",
                    Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            try
            {
                System.Diagnostics.Process.Start(config.BaseUrl + "/");
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Could not open " + config.BaseUrl + ": " + ex.Message, Text,
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void FitColumns()
        {
            int w = list.ClientSize.Width;
            if (w <= 0) return;
            list.Columns[0].Width = (int)(w * 0.55);
            list.Columns[1].Width = w - list.Columns[0].Width - 2;
        }

        public void AddFiles(List<string> files, bool activate)
        {
            if (files == null || files.Count == 0) return;
            StopCountdown();
            header.Text = "Adding to qBittorrent";
            registerButton.Visible = false;

            foreach (string f in files)
            {
                bool isMagnet = Magnet.IsMagnet(f);
                string key = isMagnet ? (Magnet.Hash(f) ?? f) : f;
                if (!seen.Add(key)) continue;
                ListViewItem item = new ListViewItem(isMagnet ? Magnet.DisplayName(f) : Path.GetFileName(f));
                item.Tag = f;
                item.ToolTipText = f;
                item.SubItems.Add("Waiting…");
                list.Items.Add(item);
                queue.Enqueue(item);
            }

            if (activate)
            {
                if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
                Activate();
            }
            ProcessQueue();
        }

        private async void ProcessQueue()
        {
            if (busy) return;
            busy = true;
            progress.Visible = true;
            closeButton.Text = "Close";
            status.ForeColor = SystemColors.ControlText;

            try
            {
                while (queue.Count > 0)
                {
                    ListViewItem item = queue.Dequeue();
                    status.Text = "Uploading " + item.Text + "…";
                    await ProcessOne(item);
                }
            }
            finally
            {
                busy = false;
                progress.Visible = false;
                Finish();
            }
        }

        private async Task ProcessOne(ListViewItem item)
        {
            string path = (string)item.Tag;
            item.EnsureVisible();
            SetItem(item, "Uploading…", SystemColors.ControlText, null);

            if (config == null)
            {
                Fail(item, "Not sent: " + configError);
                return;
            }
            bool isMagnet = Magnet.IsMagnet(path);
            if (!isMagnet && !File.Exists(path))
            {
                Fail(item, "File not found: " + path);
                return;
            }

            try
            {
                if (client == null) client = new QbtClient(config);
                AddOutcome outcome = await client.AddAsync(path);
                string deleteNote = isMagnet ? "" : TryDelete(path);
                if (outcome == AddOutcome.Added)
                    SetItem(item, "Added" + deleteNote, OkColor, null);
                else
                    SetItem(item, "Already in qBittorrent" + deleteNote, WarnColor, null);
            }
            catch (Exception ex)
            {
                Fail(item, Describe(ex));
            }
        }

        private string TryDelete(string path)
        {
            if (!config.DeleteAfterAdd) return "";
            try
            {
                File.Delete(path);
                return "";
            }
            catch (Exception ex)
            {
                return " (could not delete file: " + ex.Message + ")";
            }
        }

        private void Fail(ListViewItem item, string message)
        {
            anyFailure = true;
            ExitCode = 1;
            SetItem(item, message, ErrColor, message);
        }

        private static void SetItem(ListViewItem item, string text, Color color, string details)
        {
            item.SubItems[1].Text = text;
            item.ForeColor = color;
            item.ToolTipText = details == null ? (string)item.Tag : (string)item.Tag + "\n\n" + details;
        }

        private static string Describe(Exception ex)
        {
            if (ex is TaskCanceledException) return "Timed out contacting qBittorrent.";
            Exception inner = ex;
            while (inner.InnerException != null) inner = inner.InnerException;
            if (ex is HttpRequestException)
                return "Cannot reach qBittorrent: " + inner.Message;
            return inner.Message;
        }

        private void ShowSelectedDetails()
        {
            if (list.SelectedItems.Count == 0) return;
            ListViewItem item = list.SelectedItems[0];
            MessageBox.Show(this, (string)item.Tag + "\n\n" + item.SubItems[1].Text, Text,
                MessageBoxButtons.OK, item.ForeColor == ErrColor ? MessageBoxIcon.Error : MessageBoxIcon.Information);
        }

        private void Finish()
        {
            if (list.Items.Count == 0) return;

            int ok = list.Items.Cast<ListViewItem>().Count(i => i.ForeColor == OkColor || i.ForeColor == WarnColor);
            int total = list.Items.Count;

            if (anyFailure)
            {
                status.Text = (total - ok) + " of " + total + " failed. Double-click a row for details.";
                status.ForeColor = ErrColor;
                configButton.Visible = true;
                System.Media.SystemSounds.Hand.Play();
                return;
            }

            status.Text = total == 1 ? "Done." : "All " + total + " torrents sent.";
            status.ForeColor = OkColor;
            if (config != null && config.SuccessCloseSeconds > 0)
            {
                countdown = config.SuccessCloseSeconds;
                closeButton.Text = "Close (" + countdown + ")";
                countdownTimer.Start();
            }
        }

        private void CountdownTick()
        {
            countdown--;
            if (countdown <= 0)
            {
                countdownTimer.Stop();
                Close();
                return;
            }
            closeButton.Text = "Close (" + countdown + ")";
        }

        private void StopCountdown()
        {
            if (!countdownTimer.Enabled) return;
            countdownTimer.Stop();
            closeButton.Text = "Close";
        }

        private void OpenConfig()
        {
            string path = QbtConfig.ConfigPath;
            try
            {
                if (File.Exists(path))
                {
                    System.Diagnostics.Process.Start("notepad.exe", "\"" + path + "\"");
                }
                else
                {
                    System.Diagnostics.Process.Start("explorer.exe", "\"" + Path.GetDirectoryName(path) + "\"");
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        // ---- File association (per user, no admin rights needed)

        private const string ProgId = "QbtTorrentAdder.torrent";
        private const string MagnetProgId = "QbtTorrentAdder.magnet";
        private const string CapabilitiesKey = @"Software\QbtTorrentAdder\Capabilities";

        [DllImport("shell32.dll")]
        private static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);

        private void RegisterAssociation()
        {
            string exe = Application.ExecutablePath;
            try
            {
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(@"Software\Classes\" + ProgId))
                {
                    k.SetValue("", "Torrent file");
                }
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(@"Software\Classes\" + ProgId + @"\DefaultIcon"))
                {
                    k.SetValue("", "\"" + exe + "\",0");
                }
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(@"Software\Classes\" + ProgId + @"\shell\open\command"))
                {
                    k.SetValue("", "\"" + exe + "\" \"%1\"");
                }
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(@"Software\Classes\.torrent"))
                {
                    k.SetValue("", ProgId);
                }
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(@"Software\Classes\.torrent\OpenWithProgids"))
                {
                    k.SetValue(ProgId, new byte[0], RegistryValueKind.None);
                }

                // magnet: protocol. The ProgId is what "Default apps" offers; the plain "magnet" key
                // is what Windows uses when no default handler has been chosen yet.
                RegisterMagnetClass(@"Software\Classes\" + MagnetProgId, exe);
                RegisterMagnetClass(@"Software\Classes\magnet", exe);

                // Makes the app appear in Settings > Apps > Default apps.
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(CapabilitiesKey))
                {
                    k.SetValue("ApplicationName", "Add torrent to qBittorrent");
                    k.SetValue("ApplicationDescription", "Sends .torrent files and magnet links to qBittorrent.");
                }
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(CapabilitiesKey + @"\FileAssociations"))
                {
                    k.SetValue(".torrent", ProgId);
                }
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(CapabilitiesKey + @"\URLAssociations"))
                {
                    k.SetValue("magnet", MagnetProgId);
                }
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(@"Software\RegisteredApplications"))
                {
                    k.SetValue("QbtTorrentAdder", CapabilitiesKey);
                }
                SHChangeNotify(0x08000000 /* SHCNE_ASSOCCHANGED */, 0, IntPtr.Zero, IntPtr.Zero);

                MessageBox.Show(this,
                    "Registered for your user account (.torrent files and magnet links).\n\n" +
                    "If another app was already chosen as the default, Windows keeps that choice. In that case:\n\n" +
                    "• .torrent: right-click a .torrent file → Open with → Choose another app → select " +
                    "\"Add torrent to qBittorrent\" and tick \"Always\".\n\n" +
                    "• magnet: Settings → Apps → Default apps → search for \"MAGNET\" and pick " +
                    "\"Add torrent to qBittorrent\".",
                    Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Could not register the association: " + ex.Message, Text,
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private static void RegisterMagnetClass(string keyPath, string exe)
        {
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(keyPath))
            {
                k.SetValue("", "URL:Magnet link");
                k.SetValue("URL Protocol", "");
            }
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(keyPath + @"\DefaultIcon"))
            {
                k.SetValue("", "\"" + exe + "\",0");
            }
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(keyPath + @"\shell\open\command"))
            {
                k.SetValue("", "\"" + exe + "\" \"%1\"");
            }
        }
    }
}
