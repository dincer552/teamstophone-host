using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace TeamToPhone
{
    static class Program
    {
        static TeamsStore store;
        static RelayClient relay;
        static string teamsDir;
        const string DefaultRelayUrl = "wss://teamtophone-relay.dinceryuksek.com";
        const string LegacyRelayUrl = "wss://35.208.151.239.nip.io";
        static string relayUrl = DefaultRelayUrl;
        static string enrollmentToken = "";
        static string hostId = "";
        static string hostCredential = "";
        static string pairId = "";
        static string pairSecret = "";
        static string configPath;

        static Form form;
        static Label lblStatus;
        static Label lblInfo;
        static Label lblHostId;
        static TextBox txtRelayUrl;
        static TextBox txtEnrollment;
        static TextBox txtPairInvite;
        static Button btnConnect;
        static Button btnPair;
        static Thread refreshThread;
        static volatile bool shuttingDown;
        static string relayStatus = "Relay henüz yapılandırılmadı.";

        [STAThread]
        static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            LoadConfig();
            teamsDir = TeamsStore.FindTeamsIndexedDbDir();
            store = new TeamsStore(teamsDir);
            store.Refresh();

            BuildUi();
            refreshThread = new Thread(RefreshLoop);
            refreshThread.IsBackground = true;
            refreshThread.Name = "TeamToPhone Teams refresh";
            refreshThread.Start();

            form.FormClosing += delegate { shuttingDown = true; StopRelay(); };
            if (!string.IsNullOrEmpty(relayUrl) &&
                (!string.IsNullOrEmpty(enrollmentToken) ||
                 (!string.IsNullOrEmpty(hostId) && !string.IsNullOrEmpty(hostCredential))))
            {
                StartRelay();
            }

            Application.Run(form);
        }

        static void LoadConfig()
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TeamToPhone");
            try { Directory.CreateDirectory(dir); } catch { }
            configPath = Path.Combine(dir, "config.ini");

            try
            {
                if (!File.Exists(configPath)) return;
                foreach (string line in File.ReadAllLines(configPath))
                {
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string key = line.Substring(0, eq).Trim();
                    string value = line.Substring(eq + 1).Trim();
                    if (key == "relayUrl") relayUrl = value;
                    else if (key == "enrollmentProtected") enrollmentToken = Unprotect(value);
                    else if (key == "hostId") hostId = value;
                    else if (key == "hostCredentialProtected") hostCredential = Unprotect(value);
                    else if (key == "pairId") pairId = value;
                    else if (key == "pairSecretProtected") pairSecret = Unprotect(value);
                }
            }
            catch { }

            // Migrate only the exact retired public-IP hostname. Preserve Host ID,
            // DPAPI credentials and pairing secrets so the existing Host registration survives.
            if (string.Equals((relayUrl ?? "").TrimEnd('/'), LegacyRelayUrl,
                    StringComparison.OrdinalIgnoreCase))
            {
                relayUrl = DefaultRelayUrl;
                SaveConfig();
            }
        }

        static string Protect(string value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            byte[] clear = Encoding.UTF8.GetBytes(value);
            byte[] encrypted = ProtectedData.Protect(clear, null, DataProtectionScope.CurrentUser);
            return Convert.ToBase64String(encrypted);
        }

        static string Unprotect(string value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            try
            {
                byte[] encrypted = Convert.FromBase64String(value);
                byte[] clear = ProtectedData.Unprotect(encrypted, null, DataProtectionScope.CurrentUser);
                return Encoding.UTF8.GetString(clear);
            }
            catch { return ""; }
        }

        static void SaveConfig()
        {
            try
            {
                string dir = Path.GetDirectoryName(configPath);
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                StringBuilder sb = new StringBuilder();
                sb.Append("relayUrl=").Append(relayUrl ?? "").Append("\r\n");
                if (!string.IsNullOrEmpty(enrollmentToken))
                    sb.Append("enrollmentProtected=").Append(Protect(enrollmentToken)).Append("\r\n");
                if (!string.IsNullOrEmpty(hostId)) sb.Append("hostId=").Append(hostId).Append("\r\n");
                if (!string.IsNullOrEmpty(hostCredential))
                    sb.Append("hostCredentialProtected=").Append(Protect(hostCredential)).Append("\r\n");
                if (!string.IsNullOrEmpty(pairId)) sb.Append("pairId=").Append(pairId).Append("\r\n");
                if (!string.IsNullOrEmpty(pairSecret))
                    sb.Append("pairSecretProtected=").Append(Protect(pairSecret)).Append("\r\n");
                File.WriteAllText(configPath, sb.ToString(), new UTF8Encoding(false));
            }
            catch (Exception ex)
            {
                SetStatus("Ayarlar kaydedilemedi: " + ex.Message);
            }
        }

        static void BuildUi()
        {
            form = new Form();
            form.Text = "TeamToPhone Host";
            form.ClientSize = new Size(560, 455);
            form.FormBorderStyle = FormBorderStyle.FixedSingle;
            form.MaximizeBox = false;
            form.StartPosition = FormStartPosition.CenterScreen;
            form.Font = new Font("Segoe UI", 9f);

            lblStatus = new Label();
            lblStatus.Location = new Point(16, 14);
            lblStatus.Size = new Size(528, 42);
            lblStatus.Text = relayStatus;
            form.Controls.Add(lblStatus);

            Label l1 = new Label();
            l1.Text = "Relay adresi (wss://)";
            l1.Location = new Point(16, 68);
            l1.Size = new Size(528, 18);
            form.Controls.Add(l1);

            txtRelayUrl = new TextBox();
            txtRelayUrl.Location = new Point(16, 88);
            txtRelayUrl.Size = new Size(528, 24);
            txtRelayUrl.Text = relayUrl;
            form.Controls.Add(txtRelayUrl);

            Label l2 = new Label();
            l2.Text = "İlk kayıt anahtarı";
            l2.Location = new Point(16, 124);
            l2.Size = new Size(528, 18);
            form.Controls.Add(l2);

            txtEnrollment = new TextBox();
            txtEnrollment.Location = new Point(16, 144);
            txtEnrollment.Size = new Size(528, 24);
            txtEnrollment.UseSystemPasswordChar = true;
            txtEnrollment.Text = enrollmentToken;
            txtEnrollment.Enabled = string.IsNullOrEmpty(hostCredential);
            form.Controls.Add(txtEnrollment);

            btnConnect = new Button();
            btnConnect.Text = "Ayarları kaydet ve bağlan";
            btnConnect.Location = new Point(16, 180);
            btnConnect.Size = new Size(210, 30);
            btnConnect.Click += delegate
            {
                relayUrl = txtRelayUrl.Text.Trim();
                enrollmentToken = txtEnrollment.Text.Trim();
                Uri check;
                if (!Uri.TryCreate(relayUrl, UriKind.Absolute, out check) ||
                    !string.Equals(check.Scheme, "wss", StringComparison.OrdinalIgnoreCase))
                {
                    MessageBox.Show("Relay adresi wss:// ile başlamalıdır.", "TeamToPhone",
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                if (string.IsNullOrEmpty(hostCredential) && string.IsNullOrEmpty(enrollmentToken))
                {
                    MessageBox.Show("İlk kayıt anahtarı gerekli.", "TeamToPhone",
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                SaveConfig();
                UpdatePairInvite();
                StartRelay();
            };
            form.Controls.Add(btnConnect);

            lblHostId = new Label();
            lblHostId.Location = new Point(16, 222);
            lblHostId.Size = new Size(528, 20);
            lblHostId.Text = string.IsNullOrEmpty(hostId) ? "Host kimliği: henüz alınmadı" : "Host kimliği: " + hostId;
            form.Controls.Add(lblHostId);

            Label pairLabel = new Label();
            pairLabel.Text = "Telefon eşleştirme daveti (yalnızca eşleştireceğiniz telefona aktarın)";
            pairLabel.Location = new Point(16, 250);
            pairLabel.Size = new Size(528, 18);
            form.Controls.Add(pairLabel);

            txtPairInvite = new TextBox();
            txtPairInvite.Location = new Point(16, 272);
            txtPairInvite.Size = new Size(528, 54);
            txtPairInvite.Multiline = true;
            txtPairInvite.ReadOnly = true;
            txtPairInvite.ScrollBars = ScrollBars.Vertical;
            txtPairInvite.Font = new Font("Consolas", 8.5f);
            form.Controls.Add(txtPairInvite);

            btnPair = new Button();
            btnPair.Text = "Yeni eşleştirme anahtarı";
            btnPair.Location = new Point(16, 336);
            btnPair.Size = new Size(190, 30);
            btnPair.Enabled = !string.IsNullOrEmpty(hostId);
            btnPair.Click += delegate
            {
                if (string.IsNullOrEmpty(hostId))
                {
                    MessageBox.Show("Önce Host kaydının tamamlanıp kimlik alması gerekiyor.", "TeamToPhone",
                        MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                pairId = Guid.NewGuid().ToString("N");
                pairSecret = RelayCrypto.NewSecret();
                SaveConfig();
                UpdatePairInvite();
                StartRelay();
                MessageBox.Show("Yeni eşleştirme anahtarı oluşturuldu. Önceki davet artık geçersizdir.",
                    "TeamToPhone", MessageBoxButtons.OK, MessageBoxIcon.Information);
            };
            form.Controls.Add(btnPair);

            Button btnCopyPair = new Button();
            btnCopyPair.Text = "Daveti kopyala";
            btnCopyPair.Location = new Point(214, 336);
            btnCopyPair.Size = new Size(130, 30);
            btnCopyPair.Click += delegate
            {
                try
                {
                    if (!string.IsNullOrEmpty(txtPairInvite.Text))
                        Clipboard.SetText(txtPairInvite.Text);
                }
                catch { }
            };
            form.Controls.Add(btnCopyPair);

            lblInfo = new Label();
            lblInfo.Location = new Point(16, 380);
            lblInfo.Size = new Size(528, 58);
            lblInfo.Text = "Teams kaynağı: WebView2 IndexedDB (salt okunur).\r\n" +
                "Host yalnızca dışarıya doğru TLS/WebSocket bağlantısı açar; gelen internet portu dinlemez.\r\n" +
                "Eşleştirme sırrı Windows DPAPI ile bu Windows hesabına bağlı şifreli saklanır.";
            form.Controls.Add(lblInfo);

            System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
            timer.Interval = 1200;
            timer.Tick += delegate { UpdateUi(); };
            timer.Start();
            UpdatePairInvite();
            UpdateUi();
        }

        static void UpdatePairInvite()
        {
            if (txtPairInvite == null) return;
            if (string.IsNullOrEmpty(hostId) || string.IsNullOrEmpty(pairId) || string.IsNullOrEmpty(pairSecret))
            {
                txtPairInvite.Text = "Önce Host bağlantısını kurun, ardından yeni eşleştirme anahtarı üretin.";
                return;
            }
            txtPairInvite.Text = "TTP1|" + relayUrl + "|" + hostId + "|" + pairId + "|" + pairSecret;
        }

        static void StartRelay()
        {
            StopRelay();
            if (string.IsNullOrEmpty(relayUrl)) return;
            relay = new RelayClient(store, relayUrl, enrollmentToken, hostId, hostCredential, pairId, pairSecret);
            relay.StatusChanged += SetStatus;
            relay.CredentialsReceived += OnCredentialsReceived;
            relay.Start();
            SetStatus("Relay bağlantısı başlatılıyor.");
        }

        static void StopRelay()
        {
            RelayClient old = relay;
            relay = null;
            if (old != null)
            {
                try { old.StatusChanged -= SetStatus; } catch { }
                try { old.CredentialsReceived -= OnCredentialsReceived; } catch { }
                try { old.Dispose(); } catch { }
            }
        }

        static void OnCredentialsReceived(string id, string credential)
        {
            hostId = id ?? "";
            hostCredential = credential ?? "";
            enrollmentToken = "";
            SaveConfig();
            if (form != null && !form.IsDisposed)
            {
                try
                {
                    form.BeginInvoke((MethodInvoker)delegate
                    {
                        txtEnrollment.Text = "";
                        txtEnrollment.Enabled = false;
                        lblHostId.Text = "Host kimliği: " + hostId;
                        if (btnPair != null) btnPair.Enabled = true;
                        UpdatePairInvite();
                    });
                }
                catch { }
            }
        }

        static void SetStatus(string value)
        {
            relayStatus = value ?? "";
            if (form != null && !form.IsDisposed)
            {
                try
                {
                    if (form.InvokeRequired)
                        form.BeginInvoke((MethodInvoker)delegate { lblStatus.Text = relayStatus; });
                    else
                        lblStatus.Text = relayStatus;
                }
                catch { }
            }
        }

        static void RefreshLoop()
        {
            while (!shuttingDown)
            {
                Thread.Sleep(8000);
                if (shuttingDown) break;
                try
                {
                    long before = store.Current.UpdatedAt;
                    if (string.IsNullOrEmpty(teamsDir) || !Directory.Exists(teamsDir))
                    {
                        string found = TeamsStore.FindTeamsIndexedDbDir();
                        if (!string.IsNullOrEmpty(found))
                        {
                            teamsDir = found;
                            store = new TeamsStore(found);
                            store.Refresh();
                            if (relay != null) StartRelay();
                        }
                        else
                        {
                            store.Refresh();
                        }
                    }
                    else
                    {
                        store.Refresh();
                    }

                    long after = store.Current.UpdatedAt;
                    if (after > 0 && after != before)
                    {
                        RelayClient current = relay;
                        if (current != null) current.NotifySnapshotChanged();
                    }
                }
                catch { }
            }
        }

        static void UpdateUi()
        {
            try
            {
                Snapshot snapshot = store.Current;
                string source = string.IsNullOrEmpty(teamsDir)
                    ? "Teams veri klasörü henüz bulunamadı; Teams'i açıp oturum açın."
                    : "Teams önbelleği hazır · " + snapshot.Chats.Count + " sohbet · " +
                      snapshot.TotalMessages + " mesaj";
                if (!string.IsNullOrEmpty(store.LastError)) source += "\r\nOkuma notu: " + store.LastError;
                if (lblInfo != null)
                {
                    lblInfo.Text = source + "\r\nVeri okuma salt okunurdur. Mesaj içeriği uygulama loglarına yazılmaz.";
                }
                if (lblHostId != null && !string.IsNullOrEmpty(hostId))
                    lblHostId.Text = "Host kimliği: " + hostId;
                if (lblStatus != null) lblStatus.Text = relayStatus;
            }
            catch { }
        }
    }
}