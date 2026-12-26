using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Printing;
using System.IO;
using System.Linq;
using System.Management;
using System.Security.AccessControl;
using System.Security.Principal;
using System.ServiceProcess;
using System.Threading;
using System.Windows.Forms;

namespace PrinterKantor
{
    /// Langkah-langkah nyata di Windows, terpisah dari tampilan.
    static class Work
    {
        public const string AppExe = "PrinterKantor.exe", SvcExe = "PrinterKantorService.exe";
        const string RuleTcp = "Printer Kantor (cetak)", RuleUdp = "Printer Kantor (pencarian)";
        public static string Here { get { return AppDomain.CurrentDomain.BaseDirectory; } }
        public static string PaketIni { get { return Path.Combine(Here, "paket.ini"); } }
        public static string InstallDir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PrinterKantor"); } }

        static int Run(string exe, string args, bool must)
        {
            var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, exe), args)
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true });
            string o = p.StandardOutput.ReadToEnd(); p.WaitForExit();
            if (must && p.ExitCode != 0) throw new InvalidOperationException(exe + " gagal (kode " + p.ExitCode + "): " + o.Trim());
            return p.ExitCode;
        }

        public static ServiceController Service(string name = Const.ServiceName)
        {
            return ServiceController.GetServices().FirstOrDefault(s => s.ServiceName.Equals(name, StringComparison.OrdinalIgnoreCase));
        }
        public static bool HasService() { return Service() != null || Service(Const.ClientService) != null; }
        static void StopService(ServiceController s)
        {
            if (s.Status == ServiceControllerStatus.Stopped) return;
            try { s.Stop(); } catch (InvalidOperationException) { }
            s.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(30));
        }
        static void StartService(string name)
        {
            using (var s = new ServiceController(name))
            {
                if (s.Status != ServiceControllerStatus.Running && s.Status != ServiceControllerStatus.StartPending) s.Start();
                s.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(30));
            }
        }
        static void DropService(string name)
        {
            using (var s = Service(name))
            {
                if (s == null) return;
                StopService(s);
                Run("sc.exe", "delete " + name, true);
            }
            for (int i = 0; i < 20 && Service(name) != null; i++) Thread.Sleep(250);
        }
        /// Mengganti program layanan. Layanan yang sedang jalan dihentikan dulu, lalu dinyalakan lagi.
        public static void PutServiceExe(string from)
        {
            var again = new List<string>();
            foreach (var n in new[] { Const.ServiceName, Const.ClientService })
                using (var s = Service(n))
                    if (s != null && s.Status != ServiceControllerStatus.Stopped) { StopService(s); again.Add(n); }
            try
            {
                Directory.CreateDirectory(InstallDir);
                string to = Path.Combine(InstallDir, SvcExe);
                for (int i = 0; ; i++)
                    try { File.Copy(from, to, true); break; }
                    catch (IOException) { if (i == 10) throw; Thread.Sleep(500); } // proses lama belum benar-benar tertutup
            }
            finally { again.ForEach(StartService); }
        }
        static void EnsureSpooler()
        {
            using (var s = new ServiceController("Spooler"))
            {
                if (s.Status == ServiceControllerStatus.Running) return;
                Run("sc.exe", "config Spooler start= auto", false);
                if (s.Status == ServiceControllerStatus.Stopped) s.Start();
                s.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(30));
            }
        }

        // ---------- PC INDUK ----------
        public static void HostOn(string printer, bool noSleep, Action<string> log)
        {
            log("Memeriksa layanan cetak Windows...");
            EnsureSpooler();
            var drv = Spool.Driver(printer);
            log("Driver: " + drv.Name);
            HostOff(m => { });

            string port = PortOwner();
            if (port != null) throw new InvalidOperationException(port);

            log("Memasang layanan Printer Kantor...");
            Directory.CreateDirectory(Const.LogDir);
            PutServiceExe(Path.Combine(Here, SvcExe));
            var acl = Directory.GetAccessControl(Const.LogDir);
            acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.LocalServiceSid, null), FileSystemRights.Modify,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            Directory.SetAccessControl(Const.LogDir, acl);
            Ini.Write(Const.HostIni, "printer", printer, "driver", drv.Name);

            string exe = Path.Combine(InstallDir, SvcExe);
            Run("sc.exe", "create " + Const.ServiceName + " binPath= \"\\\"" + exe + "\\\"\" start= auto depend= Spooler obj= \"NT AUTHORITY\\LocalService\" DisplayName= \"Printer Kantor\"", true);
            Run("sc.exe", "failure " + Const.ServiceName + " reset= 86400 actions= restart/5000/restart/15000/restart/60000", false);

            log("Membuka firewall untuk jaringan kantor saja...");
            Run("netsh.exe", "advfirewall firewall add rule name=\"" + RuleTcp + "\" dir=in action=allow protocol=TCP localport=" + Const.PrintPort + " remoteip=localsubnet profile=any program=\"" + exe + "\"", true);
            Run("netsh.exe", "advfirewall firewall add rule name=\"" + RuleUdp + "\" dir=in action=allow protocol=UDP localport=" + Const.FindPort + " remoteip=localsubnet profile=any program=\"" + exe + "\"", true);

            if (noSleep) { log("Mencegah PC tidur saat dicolok listrik..."); Run("powercfg.exe", "/change standby-timeout-ac 0", false); }

            log("Menyalakan layanan...");
            StartService(Const.ServiceName);
            var h = Finder.Find("127.0.0.1", 3000).FirstOrDefault();
            if (h == null) throw new InvalidOperationException("Layanan menyala tetapi tidak menjawab. Lihat " + Const.LogDir);
            log("Status printer: " + h.Status);
        }

        static string PortOwner()
        {
            var used = System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(e => e.Port == Const.PrintPort);
            return used ? "Port " + Const.PrintPort + " sudah dipakai program lain di PC ini. Tutup program itu dulu." : null;
        }

        public static void HostOff(Action<string> log)
        {
            log("Menghentikan layanan...");
            DropService(Const.ServiceName);
            Run("netsh.exe", "advfirewall firewall delete rule name=\"" + RuleTcp + "\"", false);
            Run("netsh.exe", "advfirewall firewall delete rule name=\"" + RuleUdp + "\"", false);
        }

        public static string MakePackage(string parent, Action<string> log)
        {
            string printer = Ini.Read(Const.HostIni).Get("printer");
            if (printer == "") throw new InvalidOperationException("Aktifkan PC induk dulu.");
            var drv = Spool.Driver(printer);
            if (drv.Inf == "" || !File.Exists(drv.Inf)) throw new InvalidOperationException("File driver tidak ditemukan di PC ini. Pasang ulang driver Epson, lalu coba lagi.");
            string dir = Path.Combine(parent, "PaketPrinterKantor"), dd = Path.Combine(dir, "driver");
            if (Path.GetFullPath(dir).TrimEnd('\\').Equals(Path.GetFullPath(Here).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Pilih folder lain; folder itu sedang dipakai aplikasi ini.");
            if (Directory.Exists(dd)) Directory.Delete(dd, true);
            Directory.CreateDirectory(dir);
            log("Menyalin aplikasi...");
            foreach (var f in new[] { AppExe, AppExe + ".config", SvcExe, SvcExe + ".config", "BACA-DULU.txt" })
                if (File.Exists(Path.Combine(Here, f))) File.Copy(Path.Combine(Here, f), Path.Combine(dir, f), true);
            log("Menyalin driver " + drv.Name + "...");
            CopyDir(Path.GetDirectoryName(drv.Inf), dd);
            Ini.Write(Path.Combine(dir, "paket.ini"), "induk", Environment.MachineName, "ip", Finder.LocalIps().FirstOrDefault() ?? "",
                "printer", printer, "driver", drv.Name, "inf", Path.GetFileName(drv.Inf));
            return dir;
        }
        static void CopyDir(string a, string b)
        {
            Directory.CreateDirectory(b);
            foreach (var f in Directory.GetFiles(a)) File.Copy(f, Path.Combine(b, Path.GetFileName(f)), true);
            foreach (var d in Directory.GetDirectories(a)) CopyDir(d, Path.Combine(b, Path.GetFileName(d)));
        }

        // ---------- PC KLIEN ----------
        public static string QueueName(string printer) { return printer + Follower.Suffix; }

        public static void Connect(HostInfo h, bool makeDefault, IntPtr hwnd, Action<string> log)
        {
            log("Memeriksa layanan cetak Windows...");
            EnsureSpooler();
            log("Menyambung ke " + h.Name + " (" + h.Ip + ")...");
            if (!Finder.CanConnect(h.Ip, h.Port, 5000))
                throw new InvalidOperationException("PC induk ditemukan, tetapi jalur cetak (port " + h.Port + ") tertutup. Periksa firewall atau antivirus di PC induk.");

            if (Spool.DriverInstalled(h.Driver)) log("Driver sudah ada.");
            else
            {
                var p = Ini.Read(PaketIni);
                string inf = Path.Combine(Here, "driver", Path.GetFileName(p.Get("inf")));
                if (p.Get("inf") == "" || !File.Exists(inf) || !p.Get("driver").Equals(h.Driver, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Driver \"" + h.Driver + "\" belum ada di PC ini. Jalankan aplikasi dari folder PaketPrinterKantor yang dibuat di PC induk.");
                log("Memasang driver (bisa 1-2 menit)...");
                Spool.InstallDriver(inf, h.Driver, hwnd);
            }

            string port = TcpPort.Name(h.Ip, h.Port), q = QueueName(h.Printer), loc = "PC induk: " + h.Name;
            log("Membuat jalur ke printer...");
            TcpPort.Make(h.Ip, h.Port);
            if (Spool.Exists(q)) { log("Memperbarui printer yang sudah ada..."); Spool.SetPort(q, port, loc); }
            else { log("Menambahkan printer..."); Spool.Add(q, h.Driver, port, loc); }
            log("Memasang pemantau IP PC induk...");
            FollowOn(q, h.Name);
            if (makeDefault) { log("Menjadikan printer utama..."); Spool.MakeDefault(q); }
            log("Status printer: " + h.Status);
        }

        // Pemantau IP PC induk di PC klien.
        static void FollowOn(string queue, string host)
        {
            Directory.CreateDirectory(Const.LogDir);
            var d = Ini.Read(Const.ClientIni); d[queue] = host;
            Ini.Write(Const.ClientIni, d.SelectMany(x => new[] { x.Key, x.Value }).ToArray());
            PutServiceExe(Path.Combine(Here, SvcExe));
            using (var s = Service(Const.ClientService))
                if (s == null)
                {
                    Run("sc.exe", "create " + Const.ClientService + " binPath= \"\\\"" + Path.Combine(InstallDir, SvcExe) + "\\\" klien\" start= auto depend= Spooler DisplayName= \"Printer Kantor (Klien)\"", true);
                    Run("sc.exe", "failure " + Const.ClientService + " reset= 86400 actions= restart/5000/restart/15000/restart/60000", false);
                }
            StartService(Const.ClientService);
        }
        public static void RemoveClient()
        {
            DropService(Const.ClientService);
            OurQueues().ForEach(Spool.Delete);
            File.Delete(Const.ClientIni);
        }

        public static List<string> OurQueues()
        {
            return PrinterSettings.InstalledPrinters.Cast<string>().Where(n =>
            { try { return Spool.Port(n).StartsWith("PK_"); } catch { return false; } }).ToList();
        }

        public static void TestPage(string queue)
        {
            using (var d = new PrintDocument())
            {
                d.PrinterSettings.PrinterName = queue;
                d.PrintController = new StandardPrintController();
                d.DocumentName = "Tes Printer Kantor";
                d.PrintPage += (s, e) =>
                {
                    using (var f1 = new Font("Arial", 22, FontStyle.Bold)) using (var f2 = new Font("Arial", 12))
                    {
                        float x = e.MarginBounds.Left, y = e.MarginBounds.Top;
                        e.Graphics.DrawString("Tes cetak berhasil", f1, Brushes.Black, x, y);
                        e.Graphics.DrawString("Printer: " + queue + "\nDari PC: " + Environment.MachineName + "\nWaktu: " + DateTime.Now.ToString("dd-MM-yyyy HH:mm:ss"), f2, Brushes.Black, x, y + 60);
                        var c = new[] { Brushes.Cyan, Brushes.Magenta, Brushes.Yellow, Brushes.Black };
                        for (int i = 0; i < 4; i++) e.Graphics.FillRectangle(c[i], x + i * 90, y + 150, 80, 40);
                    }
                };
                d.Print();
            }
        }
    }

    class MainForm : Form
    {
        static readonly Color Ink = Color.FromArgb(28, 38, 48), Soft = Color.FromArgb(92, 104, 116), Accent = Color.FromArgb(0, 104, 118),
            Good = Color.FromArgb(24, 122, 62), Bad = Color.FromArgb(180, 40, 30);
        readonly Panel home = new Panel(), host = new Panel(), client = new Panel();
        readonly TextBox log = new TextBox();
        readonly Label result = new Label();
        readonly ComboBox cbPrinter = new ComboBox(), cbHost = new ComboBox();
        readonly CheckBox ckSleep = new CheckBox(), ckDefault = new CheckBox();
        readonly TextBox tbIp = new TextBox();
        readonly Label hostState = new Label();
        readonly LinkLabel update = new LinkLabel();
        bool busy;

        public MainForm()
        {
            Text = "Printer Kantor"; Font = new Font("Segoe UI", 10f); BackColor = Color.White; ForeColor = Ink;
            AutoScaleDimensions = new SizeF(96, 96); AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(560, 632); FormBorderStyle = FormBorderStyle.FixedSingle; MaximizeBox = false; StartPosition = FormStartPosition.CenterScreen;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            foreach (var p in new[] { home, host, client }) { p.SetBounds(0, 0, 560, 400); p.Visible = false; Controls.Add(p); }
            result.SetBounds(24, 404, 512, 44); result.Font = new Font("Segoe UI", 10f, FontStyle.Bold); Controls.Add(result);
            log.SetBounds(24, 452, 512, 136); log.Multiline = true; log.ReadOnly = true; log.ScrollBars = ScrollBars.Vertical;
            log.BackColor = Color.FromArgb(245, 247, 248); log.BorderStyle = BorderStyle.FixedSingle; log.Font = new Font("Segoe UI", 9f); Controls.Add(log);

            update.SetBounds(24, 598, 512, 24); update.LinkColor = Accent; update.Font = new Font("Segoe UI", 9f);
            update.Text = "Versi " + Updater.Current.ToString(3) + "  |  Cek update"; update.LinkClicked += (s, e) => Update(); Controls.Add(update);

            // Beranda
            Title(home, "Printer Kantor", "PC ini dipakai sebagai apa?", false);
            Btn(home, "PC Induk\r\nPrinter tercolok USB di PC ini", 24, 110, 512, 84, true, () => Show(host));
            Btn(home, "PC Klien\r\nPC ini ingin mencetak ke printer di PC lain", 24, 208, 512, 84, false, () => Show(client));
            Lbl(home, "Mulai dari PC induk. Setelah itu buat paket klien dan jalankan paketnya di PC lain.", 24, 312, 512, 48, Soft);

            // Induk
            Title(host, "PC Induk", "PC ini harus menyala saat orang lain mencetak.", true);
            Lbl(host, "Printer yang dibagikan", 24, 100, 300, 22, Ink);
            cbPrinter.SetBounds(24, 124, 512, 28); cbPrinter.DropDownStyle = ComboBoxStyle.DropDownList; host.Controls.Add(cbPrinter);
            ckSleep.Text = "Cegah PC ini tidur saat dicolok listrik"; ckSleep.Checked = true; ckSleep.SetBounds(24, 160, 512, 26); host.Controls.Add(ckSleep);
            Btn(host, "1. Aktifkan PC induk", 24, 198, 250, 44, true, HostOn);
            Btn(host, "2. Buat paket klien", 286, 198, 250, 44, true, MakePackage);
            Btn(host, "Tes cetak", 24, 254, 160, 36, false, () => Test(cbPrinter.Text));
            Btn(host, "Buka catatan", 200, 254, 160, 36, false, OpenLog);
            Btn(host, "Matikan berbagi", 376, 254, 160, 36, false, HostOff);
            hostState.SetBounds(24, 306, 512, 84); hostState.ForeColor = Soft; host.Controls.Add(hostState);

            // Klien
            Title(client, "PC Klien", "Pastikan PC induk menyala dan memakai WiFi yang sama.", true);
            Lbl(client, "Printer yang ditemukan", 24, 100, 300, 22, Ink);
            cbHost.SetBounds(24, 124, 392, 28); cbHost.DropDownStyle = ComboBoxStyle.DropDownList; client.Controls.Add(cbHost);
            Btn(client, "Cari", 426, 122, 110, 32, false, Search);
            Lbl(client, "Tidak ketemu? Isi IP PC induk:", 24, 168, 230, 24, Soft);
            tbIp.SetBounds(256, 165, 160, 28); client.Controls.Add(tbIp);
            Btn(client, "Cek IP", 426, 163, 110, 32, false, SearchIp);
            ckDefault.Text = "Jadikan printer utama di PC ini"; ckDefault.Checked = true; ckDefault.SetBounds(24, 204, 512, 26); client.Controls.Add(ckDefault);
            Btn(client, "Pasang / perbaiki printer", 24, 240, 512, 48, true, Install);
            Btn(client, "Tes cetak", 24, 300, 250, 36, false, () => TestClient());
            Btn(client, "Hapus printer dari PC ini", 286, 300, 250, 36, false, Remove);
            Lbl(client, "Kalau IP PC induk berubah, PC ini menyesuaikan sendiri dalam beberapa menit.", 24, 348, 512, 44, Soft);

            Shown += (s, e) => { Show(File.Exists(Work.PaketIni) ? client : home); QuietCheck(); };
            FormClosing += (s, e) => { if (busy && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Say("Tunggu, proses belum selesai.", Bad); } };
        }

        // ----- tampilan -----
        void Lbl(Control p, string t, int x, int y, int w, int h, Color c) { p.Controls.Add(new Label { Text = t, Bounds = new Rectangle(x, y, w, h), ForeColor = c }); }
        void Title(Panel p, string t, string sub, bool back)
        {
            p.Controls.Add(new Label { Text = t, Font = new Font("Segoe UI", 18f, FontStyle.Bold), Bounds = new Rectangle(20, 16, 380, 40) });
            Lbl(p, sub, 24, 60, 512, 24, Soft);
            if (back) Btn(p, "Kembali", 436, 20, 100, 32, false, () => Show(home));
        }
        void Btn(Control p, string t, int x, int y, int w, int h, bool main, Action a)
        {
            var b = new Button { Text = t, Bounds = new Rectangle(x, y, w, h), FlatStyle = FlatStyle.Flat, UseMnemonic = false,
                BackColor = main ? Accent : Color.White, ForeColor = main ? Color.White : Ink };
            b.FlatAppearance.BorderColor = main ? Accent : Color.FromArgb(170, 180, 188);
            b.Click += (s, e) => a();
            p.Controls.Add(b);
        }
        void Show(Panel p)
        {
            foreach (var x in new[] { home, host, client }) x.Visible = x == p;
            log.Visible = p != home; log.Clear(); Say("", Ink);
            if (p == host) LoadHost();
            if (p == client) Search();
        }
        void Say(string s, Color c) { result.Text = s; result.ForeColor = c; }
        void Line(string s) { if (InvokeRequired) BeginInvoke((Action)(() => Line(s))); else log.AppendText(s + Environment.NewLine); }

        void Do(string start, Func<string> work, Action after)
        {
            if (busy) return;
            busy = true; log.Clear(); Say(start, Soft); UseWaitCursor = true;
            home.Enabled = host.Enabled = client.Enabled = false;
            var t = new Thread(() =>
            {
                string msg; Color c = Good;
                try { msg = work(); }
                catch (Exception e) { msg = "Gagal. Penyebabnya ada di bawah."; c = Bad; Line(e.Message); }
                BeginInvoke((Action)(() =>
                {
                    busy = false; UseWaitCursor = false; home.Enabled = host.Enabled = client.Enabled = true;
                    Say(msg, msg.StartsWith("!") ? Bad : c); result.Text = msg.TrimStart('!');
                    if (after != null) after();
                }));
            });
            t.SetApartmentState(ApartmentState.STA); t.IsBackground = true; t.Start();
        }

        // ----- update -----
        void QuietCheck()
        {
            new Thread(() =>
            {
                Updater.CleanOld(Work.Here);
                try
                {
                    var i = Updater.Check();
                    if (i != null) BeginInvoke((Action)(() => { update.Text = "Versi baru " + i.Get("versi") + " tersedia. Klik di sini untuk update."; update.Font = new Font("Segoe UI", 9f, FontStyle.Bold); }));
                }
                catch { } // tanpa internet aplikasi tetap bisa dipakai
            }) { IsBackground = true }.Start();
        }
        new void Update()
        {
            Dictionary<string, string> i = null;
            Do("Mengecek update...", () => { i = Updater.Check(); return i == null ? "Sudah versi terbaru." : "Versi " + i.Get("versi") + " tersedia."; }, () =>
            {
                if (i == null) return;
                if (MessageBox.Show(this, "Pasang versi " + i.Get("versi") + "?\r\n\r\n" + i.Get("catatan"), Text, MessageBoxButtons.YesNo) != DialogResult.Yes) return;
                bool ok = false;
                Do("Memasang update...", () => { Updater.Apply(i, Work.Here, Line); ok = true; return "Update terpasang. Membuka ulang..."; }, () =>
                {
                    if (!ok) return;
                    Process.Start(Path.Combine(Work.Here, Work.AppExe)); Close();
                });
            });
        }

        // ----- induk -----
        void LoadHost()
        {
            cbPrinter.Items.Clear();
            string cur = Ini.Read(Const.HostIni).Get("printer");
            try
            {
                foreach (string n in PrinterSettings.InstalledPrinters)
                {
                    string port; try { port = Spool.Port(n); } catch { continue; }
                    if (!port.StartsWith("USB", StringComparison.OrdinalIgnoreCase) && n != cur) continue;
                    cbPrinter.Items.Add(n);
                }
            }
            catch (Exception e) { Line(e.Message); }
            if (cbPrinter.Items.Count == 0) Say("Printer USB tidak ditemukan. Colokkan dan pasang driver Epson dulu.", Bad);
            else cbPrinter.SelectedIndex = Math.Max(0, cbPrinter.Items.IndexOf(cur));
            HostState();
        }
        void HostState()
        {
            string s = "Berbagi: MATI"; hostState.ForeColor = Soft;
            try
            {
                using (var v = Work.Service())
                    if (v != null && v.Status == ServiceControllerStatus.Running)
                    {
                        s = "Berbagi: AKTIF\r\nIP PC ini: " + string.Join(", ", Finder.LocalIps()) + "\r\nIP boleh berubah. PC klien mengikuti otomatis.";
                        hostState.ForeColor = Good;
                    }
            }
            catch (Exception e) { s = e.Message; }
            hostState.Text = s;
        }
        void HostOn()
        {
            string p = cbPrinter.Text; bool sl = ckSleep.Checked;
            if (p == "") { Say("Pilih printer dulu.", Bad); return; }
            Do("Mengaktifkan...", () => { Work.HostOn(p, sl, Line); return "PC induk aktif. Lanjut ke langkah 2."; }, HostState);
        }
        void HostOff()
        {
            if (MessageBox.Show(this, "PC lain tidak akan bisa mencetak. Lanjutkan?", Text, MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            Do("Mematikan...", () => { Work.HostOff(Line); return "Berbagi printer sudah dimatikan."; }, HostState);
        }
        void MakePackage()
        {
            string dir;
            using (var f = new FolderBrowserDialog { Description = "Simpan paket di mana? Misalnya flashdisk." })
            { if (f.ShowDialog(this) != DialogResult.OK) return; dir = f.SelectedPath; }
            Do("Membuat paket...", () => { string d = Work.MakePackage(dir, Line); Line("Tersimpan di: " + d); return "Paket siap. Salin foldernya ke tiap PC klien, lalu jalankan PrinterKantor.exe."; }, null);
        }
        void OpenLog()
        {
            string f = Path.Combine(Const.LogDir, "induk.log");
            if (File.Exists(f)) Process.Start(Path.Combine(Environment.SystemDirectory, "notepad.exe"), "\"" + f + "\""); else Say("Belum ada catatan.", Soft);
        }
        void Test(string q)
        {
            if (q == "") { Say("Pilih printer dulu.", Bad); return; }
            Do("Mengirim tes cetak...", () => { Work.TestPage(q); return "Tes dikirim. Periksa kertas di printer."; }, null);
        }

        // ----- klien -----
        void Search() { Find(""); }
        void SearchIp()
        {
            System.Net.IPAddress a;
            if (!System.Net.IPAddress.TryParse(tbIp.Text.Trim(), out a) || tbIp.Text.Trim().Split('.').Length != 4) { Say("Isi IP yang benar, misalnya 192.168.1.10", Bad); return; }
            Find(tbIp.Text.Trim());
        }
        void Find(string ip)
        {
            List<HostInfo> r = null;
            Do("Mencari PC induk...", () =>
            {
                r = Finder.Find(ip, 4000);
                if (r.Count == 0)
                {
                    string saved = Ini.Read(Work.PaketIni).Get("ip");
                    if (ip == "" && saved != "") r = Finder.Find(saved, 2000);
                }
                if (r.Count == 0)
                {
                    Line("Periksa di PC induk: PC menyala, status Berbagi: AKTIF, dan memakai WiFi yang sama (bukan WiFi tamu).");
                    Line("Kalau semua benar, matikan \"AP Isolation\" / \"Client Isolation\" di router, dan periksa firewall antivirus di PC induk.");
                    return "!PC induk tidak ditemukan.";
                }
                foreach (var h in r) Line(h.Name + " (" + h.Ip + "): " + h.Status);
                return "Printer ditemukan. Tekan Pasang / perbaiki printer.";
            }, () =>
            {
                cbHost.Items.Clear();
                if (r == null) return;
                cbHost.Items.AddRange(r.ToArray());
                if (r.Count == 0) return;
                string want = Ini.Read(Work.PaketIni).Get("induk");
                cbHost.SelectedIndex = Math.Max(0, r.FindIndex(h => h.Name.Equals(want, StringComparison.OrdinalIgnoreCase)));
            });
        }
        void Install()
        {
            var h = cbHost.SelectedItem as HostInfo; bool def = ckDefault.Checked; IntPtr w = Handle;
            if (h == null) { Say("Tekan Cari dulu.", Bad); return; }
            Do("Memasang...", () =>
            {
                if (h.Name.Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Ini PC induk itu sendiri. Printer sudah bisa dipakai langsung di sini.");
                Work.Connect(h, def, w, Line); return "Printer terpasang. Tekan Tes cetak.";
            }, null);
        }
        void TestClient()
        {
            Do("Mengirim tes cetak...", () =>
            {
                var q = Work.OurQueues();
                if (q.Count == 0) throw new InvalidOperationException("Printer belum terpasang di PC ini.");
                Work.TestPage(q[0]); return "Tes dikirim. Periksa kertas di printer.";
            }, null);
        }
        void Remove()
        {
            if (MessageBox.Show(this, "Hapus printer kantor dari PC ini?", Text, MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            Do("Menghapus...", () => { var q = Work.OurQueues(); Work.RemoveClient(); return q.Count == 0 ? "Tidak ada yang perlu dihapus." : "Printer sudah dihapus."; }, null);
        }
    }

    static class AppMain
    {
        [STAThread]
        static void Main()
        {
            Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
            using (var m = new Mutex(false, "PrinterKantorApp"))
            {
                bool mine;
                try { mine = m.WaitOne(8000); } catch (AbandonedMutexException) { mine = true; } // beri waktu versi lama menutup setelah update
                if (!mine) { MessageBox.Show("Printer Kantor sudah terbuka."); return; }
                if (!Environment.Is64BitOperatingSystem) { MessageBox.Show("Aplikasi ini hanya untuk Windows 64-bit."); return; }
                Application.Run(new MainForm());
            }
        }
    }
}
