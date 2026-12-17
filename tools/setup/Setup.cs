// Atmos Wallpaper — kurulum ve kaldırma (tek kaynak, iki kip).
// Kurulum: gömülü payload.zip (SHA-256 doğrulanır) → %LOCALAPPDATA%\Programs\Atmos, Başlat menüsü + masaüstü kısayolu,
//          "Yüklü uygulamalar" kaydı (HKCU), Uninstall.exe. Yönetici izni gerekmez.
// Kaldırma: payload'suz derlenen Uninstall.exe (ya da /uninstall).
using System;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("Atmos Wallpaper Setup")]
[assembly: AssemblyProduct("Atmos Wallpaper")]
[assembly: AssemblyCompany("yavruetre")]
[assembly: AssemblyCopyright("© 2026 yavruetre")]
[assembly: AssemblyVersion("1.2.0.0")]
[assembly: AssemblyFileVersion("1.2.0.0")]

namespace AtmosSetup
{
    static class S
    {
        public static readonly bool Tr = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "tr";
        public static string T(string tr, string en) { return Tr ? tr : en; }
    }

    static class Program
    {
        public const string AppName = "Atmos Wallpaper";
        public const string Version = "1.2";
        public const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\AtmosWallpaper";
        public const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

        // Atmos'un kurulamayacağı klasörler: kaldırma, kurulum klasörünü içindekilerle birlikte siler; sistemin ya da
        // kullanıcının kendi klasörü (Belgeler, Masaüstü, sürücü kökü…) kurulum klasörü olamaz.
        public static bool ReservedFolder(string dir)
        {
            string[] forbidden = {
                Environment.GetFolderPath(Environment.SpecialFolder.Windows), Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
                Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Environment.GetFolderPath(Environment.SpecialFolder.System),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"), Path.GetPathRoot(dir) };
            return forbidden.Any(f => !string.IsNullOrEmpty(f) && string.Equals(f.TrimEnd('\\'), dir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase));
        }

        // dolu ve Atmos'a ait olmayan klasör (içindekiler kaldırırken silinirdi)
        public static bool ForeignFolder(string dir)
        {
            return Directory.Exists(dir) && Directory.EnumerateFileSystemEntries(dir).Any() && !File.Exists(Path.Combine(dir, "Atmos.exe"));
        }

        [STAThread]
        static int Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            bool hasPayload = Assembly.GetExecutingAssembly().GetManifestResourceInfo("payload.zip") != null;
            if (!hasPayload || args.Any(a => a.Equals("/uninstall", StringComparison.OrdinalIgnoreCase)))
                return Uninstaller.Run(args.Any(a => a.Equals("/quiet", StringComparison.OrdinalIgnoreCase)));
            // test: pencereyi ekrana basmadan görüntü olarak kaydet
            string shot = args.Where(a => a.StartsWith("/shot=", StringComparison.OrdinalIgnoreCase)).Select(a => a.Substring(6)).FirstOrDefault();
            if (shot != null)
            {
                using (var f = new SetupForm())
                {
                    f.StartPosition = FormStartPosition.Manual; f.Location = new Point(-5000, -5000); f.ShowInTaskbar = false;
                    f.Show(); Application.DoEvents();
                    using (var b = new Bitmap(f.Width, f.Height)) { f.DrawToBitmap(b, new Rectangle(0, 0, f.Width, f.Height)); b.Save(shot); }
                }
                return 0;
            }
            bool created;
            using (var m = new Mutex(true, "Atmos_Setup", out created))
            {
                if (!created) return 0;          // kurulum zaten açık
                // sessiz kurulum: /S [/D=klasör] — pencere yok, Atmos açılmaz (BT yöneticileri ve test için)
                if (args.Any(a => a.Equals("/S", StringComparison.OrdinalIgnoreCase)))
                {
                    string dir = args.Where(a => a.StartsWith("/D=", StringComparison.OrdinalIgnoreCase)).Select(a => a.Substring(3)).FirstOrDefault()
                                 ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Atmos");
                    string log = Path.Combine(Path.GetTempPath(), "AtmosSetup.log");
                    try
                    {
                        // sessiz kurulum da pencereli kurulumla aynı denetimden geçer
                        dir = Path.GetFullPath(dir);
                        if (ReservedFolder(dir) || ForeignFolder(dir))
                        {
                            File.AppendAllText(log, DateTime.Now + " REFUSED: not a dedicated folder: " + dir + Environment.NewLine);
                            return 2;
                        }
                        KillAtmos();
                        Installer.Install(dir, true, (p, msg) => { });
                        File.AppendAllText(log, DateTime.Now + " installed to " + dir + Environment.NewLine);
                        return 0;
                    }
                    catch (Exception ex) { File.AppendAllText(log, DateTime.Now + " FAILED: " + ex + Environment.NewLine); return 1; }
                }
                Application.Run(new SetupForm());
            }
            return 0;
        }

        public static void KillAtmos()
        {
            foreach (var p in Process.GetProcessesByName("Atmos"))
            {
                try { p.Kill(); p.WaitForExit(5000); } catch { }
            }
        }

        public static bool AtmosRunning() { return Process.GetProcessesByName("Atmos").Length > 0; }
    }

    // ================= kurulum penceresi =================
    class SetupForm : Form
    {
        readonly TextBox path = new TextBox();
        readonly CheckBox desktop = new CheckBox(), launch = new CheckBox();
        readonly ProgressBar bar = new ProgressBar();
        readonly Label status = new Label();
        readonly Button install = new Button(), cancel = new Button(), browse = new Button();
        bool busy, done;
        static readonly Color Accent = Color.FromArgb(0xD5, 0x50, 0x2A), Ink = Color.FromArgb(0x1C, 0x1A, 0x17), Sub = Color.FromArgb(0x6E, 0x67, 0x5C);

        public SetupForm()
        {
            Text = S.T("Atmos Wallpaper Kurulumu", "Atmos Wallpaper Setup");
            Font = new Font("Segoe UI", 9.75f);
            AutoScaleMode = AutoScaleMode.Font;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false; MinimizeBox = true;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.FromArgb(0xFB, 0xF9, 0xF5);
            ClientSize = new Size(560, 392);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            var logo = new PictureBox { Location = new Point(28, 26), Size = new Size(56, 56), SizeMode = PictureBoxSizeMode.Zoom };
            var ls = Assembly.GetExecutingAssembly().GetManifestResourceStream("logo.png");
            if (ls != null) logo.Image = Image.FromStream(ls);
            var title = new Label { Text = "Atmos Wallpaper", Font = new Font("Segoe UI Semibold", 17f), ForeColor = Ink, AutoSize = true, Location = new Point(96, 24) };
            var sub = new Label { Text = S.T("Canlı derinlik duvar kağıtları · sürüm ", "Live depth wallpapers · version ") + Program.Version, ForeColor = Sub, AutoSize = true, Location = new Point(98, 60) };

            var lp = new Label { Text = S.T("Kurulacağı klasör", "Install folder"), ForeColor = Ink, AutoSize = true, Location = new Point(28, 112) };
            path.Location = new Point(28, 136); path.Size = new Size(410, 26);
            path.Text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Atmos");
            browse.Text = S.T("Değiştir…", "Browse…"); browse.Location = new Point(446, 134); browse.Size = new Size(86, 30);
            browse.Click += (s, e) =>
            {
                using (var d = new FolderBrowserDialog { Description = lp.Text, SelectedPath = path.Text })
                    if (d.ShowDialog(this) == DialogResult.OK) path.Text = Path.Combine(d.SelectedPath, "Atmos");
            };

            desktop.Text = S.T("Masaüstüne kısayol koy", "Create a desktop shortcut"); desktop.Checked = true; desktop.AutoSize = true; desktop.Location = new Point(28, 178);
            launch.Text = S.T("Kurulum bitince Atmos'u aç", "Open Atmos when setup finishes"); launch.Checked = true; launch.AutoSize = true; launch.Location = new Point(28, 204);
            var note = new Label
            {
                Text = S.T("Yalnızca bu kullanıcı için kurulur, yönetici izni istemez. Gerekli alan: yaklaşık 400 MB.\nAtmos Windows açılınca kendiliğinden başlar; Ayarlar'dan kapatılabilir.",
                           "Installs for this user only — no administrator rights needed. Space required: about 400 MB.\nAtmos starts with Windows; you can turn this off in Settings."),
                ForeColor = Sub, Location = new Point(28, 238), Size = new Size(504, 40)
            };

            bar.Location = new Point(28, 292); bar.Size = new Size(504, 8); bar.Visible = false;
            status.Location = new Point(28, 306); status.Size = new Size(504, 22); status.ForeColor = Sub;

            install.Text = S.T("Kur", "Install"); install.Location = new Point(332, 342); install.Size = new Size(110, 34);
            install.FlatStyle = FlatStyle.Flat; install.BackColor = Accent; install.ForeColor = Color.White; install.FlatAppearance.BorderSize = 0;
            install.Font = new Font("Segoe UI Semibold", 9.75f);
            cancel.Text = S.T("İptal", "Cancel"); cancel.Location = new Point(450, 342); cancel.Size = new Size(82, 34);
            install.Click += (s, e) => { if (done) Close(); else Start(); };
            cancel.Click += (s, e) => Close();
            AcceptButton = install; CancelButton = cancel;

            Controls.AddRange(new Control[] { logo, title, sub, lp, path, browse, desktop, launch, note, bar, status, install, cancel });
            FormClosing += (s, e) => { if (busy) e.Cancel = true; };
            Shown += (s, e) => install.Focus();
        }

        void Start()
        {
            string dir;
            try { dir = Path.GetFullPath(path.Text.Trim()); }
            catch { Warn(S.T("Klasör yolu geçersiz.", "The folder path is not valid.")); return; }
            // kendi sisteminin ya da kullanıcı klasörünün köküne kurulmasın (kaldırırken klasör silinir)
            if (Program.ReservedFolder(dir))
            { Warn(S.T("Lütfen Atmos için ayrı bir klasör seç (ör. ...\\Atmos).", "Please choose a dedicated folder for Atmos (e.g. ...\\Atmos).")); return; }
            if (Program.ForeignFolder(dir))
            { Warn(S.T("Bu klasör boş değil. Lütfen boş ya da yeni bir klasör seç.", "This folder is not empty. Please choose an empty or new folder.")); return; }
            if (Program.AtmosRunning())
            {
                if (MessageBox.Show(this, S.T("Atmos şu an açık. Kurulum için kapatılsın mı?", "Atmos is running. Close it to continue?"), Text,
                    MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
                Program.KillAtmos();
            }

            busy = true;
            install.Enabled = cancel.Enabled = browse.Enabled = path.Enabled = desktop.Enabled = launch.Enabled = false;
            bar.Visible = true;
            bool mkDesktop = desktop.Checked, run = launch.Checked;
            var t = new Thread(() =>
            {
                string error = null;
                try { Installer.Install(dir, mkDesktop, (p, msg) => BeginInvoke(new Action(() => { bar.Value = Math.Max(0, Math.Min(100, p)); status.Text = msg; }))); }
                catch (Exception ex) { error = ex.Message; }
                BeginInvoke(new Action(() => Finish(dir, error, run)));
            }) { IsBackground = true };
            t.Start();
        }

        void Finish(string dir, string error, bool run)
        {
            busy = false;
            if (error != null)
            {
                status.Text = S.T("Kurulum tamamlanamadı.", "Setup could not finish.");
                Warn(S.T("Kurulum tamamlanamadı:\n", "Setup could not finish:\n") + error);
                install.Enabled = cancel.Enabled = browse.Enabled = path.Enabled = desktop.Enabled = launch.Enabled = true;
                return;
            }
            done = true;
            bar.Value = 100;
            status.Text = S.T("Atmos kuruldu. Başlat menüsünde ve masaüstünde bulabilirsin.", "Atmos is installed. You'll find it in the Start menu and on your desktop.");
            install.Text = S.T("Bitti", "Done"); install.Enabled = true;
            if (run)
                try { Process.Start(new ProcessStartInfo(Path.Combine(dir, "Atmos.exe")) { WorkingDirectory = dir, UseShellExecute = true }); } catch { }
        }

        void Warn(string msg) { MessageBox.Show(this, msg, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
    }

    // ================= kurulum işleri =================
    static class Installer
    {
        public static void Install(string dir, bool desktopShortcut, Action<int, string> progress)
        {
            var asm = Assembly.GetExecutingAssembly();
            // 1) paket bütünlüğü: derlemede gömülen SHA-256 ile karşılaştır (bozuk indirme kurulmasın)
            progress(0, S.T("Paket doğrulanıyor…", "Verifying package…"));
            string expected;
            using (var r = new StreamReader(asm.GetManifestResourceStream("payload.sha256"))) expected = r.ReadToEnd().Trim();
            string actual;
            using (var s = asm.GetManifestResourceStream("payload.zip"))
            using (var sha = SHA256.Create())
                actual = BitConverter.ToString(sha.ComputeHash(s)).Replace("-", "");
            if (!string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase))
                throw new Exception(S.T("Kurulum dosyası bozuk. Lütfen yeniden indir.", "The setup file is damaged. Please download it again."));

            using (var s = asm.GetManifestResourceStream("payload.zip"))
            using (var zip = new ZipArchive(s, ZipArchiveMode.Read))
            {
                long total = zip.Entries.Sum(e => e.Length);
                // 2) disk alanı
                var drive = new DriveInfo(Path.GetPathRoot(dir));
                if (drive.IsReady && drive.AvailableFreeSpace < total + 100L * 1024 * 1024)
                    throw new Exception(S.T("Diskte yeterli boş alan yok (gereken: ", "Not enough free disk space (needed: ") + (total / 1048576 + 100) + " MB).");

                // 3) dosyaları çıkar (zip içindeki yollar klasör dışına çıkamaz)
                Directory.CreateDirectory(dir);
                string root = Path.GetFullPath(dir).TrimEnd('\\') + "\\";
                long doneBytes = 0; int last = -1;
                var buf = new byte[1 << 20];
                foreach (var e in zip.Entries)
                {
                    string target = Path.GetFullPath(Path.Combine(root, e.FullName));
                    if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new Exception("invalid package path: " + e.FullName);
                    if (e.FullName.EndsWith("/")) { Directory.CreateDirectory(target); continue; }
                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    using (var src = e.Open())
                    using (var dst = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        int n;
                        while ((n = src.Read(buf, 0, buf.Length)) > 0)
                        {
                            dst.Write(buf, 0, n);
                            doneBytes += n;
                            int p = (int)(doneBytes * 90 / Math.Max(1, total));
                            if (p != last) { last = p; progress(p, S.T("Dosyalar kopyalanıyor… ", "Copying files… ") + p * 100 / 90 + "%"); }
                        }
                    }
                }
            }

            // 4) kaldırıcı
            progress(92, S.T("Kısayollar oluşturuluyor…", "Creating shortcuts…"));
            using (var u = asm.GetManifestResourceStream("uninstall.exe"))
            using (var f = new FileStream(Path.Combine(dir, "Uninstall.exe"), FileMode.Create))
                u.CopyTo(f);

            // 5) kısayollar
            string exe = Path.Combine(dir, "Atmos.exe");
            Shortcut.Create(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Atmos Wallpaper.lnk"), exe, dir,
                S.T("Canlı derinlik duvar kağıtları", "Live depth wallpapers"));
            if (desktopShortcut)
                Shortcut.Create(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Atmos Wallpaper.lnk"), exe, dir,
                    S.T("Canlı derinlik duvar kağıtları", "Live depth wallpapers"));

            // 6) "Yüklü uygulamalar" kaydı (yalnızca bu kullanıcı)
            progress(96, S.T("Kaydediliyor…", "Registering…"));
            long kb = Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length) / 1024;
            using (var k = Registry.CurrentUser.CreateSubKey(Program.UninstallKey))
            {
                k.SetValue("DisplayName", Program.AppName);
                k.SetValue("DisplayVersion", Program.Version);
                k.SetValue("Publisher", "yavruetre");
                k.SetValue("DisplayIcon", exe);
                k.SetValue("InstallLocation", dir);
                k.SetValue("UninstallString", "\"" + Path.Combine(dir, "Uninstall.exe") + "\"");
                k.SetValue("QuietUninstallString", "\"" + Path.Combine(dir, "Uninstall.exe") + "\" /quiet");
                k.SetValue("URLInfoAbout", "https://github.com/ismailkaraabc/atmos-wallpaper");
                k.SetValue("HelpLink", "https://x.com/yavruetre_tr");
                k.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"));
                k.SetValue("EstimatedSize", (int)Math.Min(int.MaxValue, kb), RegistryValueKind.DWord);
                k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            }
            progress(100, "");
        }
    }

    static class Shortcut
    {
        // WScript.Shell ile .lnk (Windows'un parçası; ek bileşen gerekmez)
        public static void Create(string lnk, string target, string workDir, string description)
        {
            var t = Type.GetTypeFromProgID("WScript.Shell");
            object shell = Activator.CreateInstance(t);
            try
            {
                object sc = t.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { lnk });
                var st = sc.GetType();
                st.InvokeMember("TargetPath", BindingFlags.SetProperty, null, sc, new object[] { target });
                st.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, sc, new object[] { workDir });
                st.InvokeMember("Description", BindingFlags.SetProperty, null, sc, new object[] { description });
                st.InvokeMember("IconLocation", BindingFlags.SetProperty, null, sc, new object[] { target + ",0" });
                st.InvokeMember("Save", BindingFlags.InvokeMethod, null, sc, null);
                Marshal.FinalReleaseComObject(sc);
            }
            finally { Marshal.FinalReleaseComObject(shell); }
        }
    }

    // ================= kaldırma =================
    static class Uninstaller
    {
        public static int Run(bool quiet)
        {
            string[] args = Environment.GetCommandLineArgs();
            string from = args.Where(a => a.StartsWith("/from=", StringComparison.OrdinalIgnoreCase)).Select(a => a.Substring(6).Trim('"')).FirstOrDefault();
            string self = Application.ExecutablePath;
            if (from == null)
            {
                // kendi klasörünü silebilmek için geçici bir kopyadan çalış (Inno Setup'ın yöntemi); bu kopya işini bitirince çıkar
                string tmp = Path.Combine(Path.GetTempPath(), "AtmosUninstall-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".exe");
                File.Copy(self, tmp, true);
                string dirArg = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
                Process.Start(new ProcessStartInfo(tmp, "\"/from=" + dirArg + "\" /pid=" + Process.GetCurrentProcess().Id + (quiet ? " /quiet" : ""))
                    { UseShellExecute = false, WorkingDirectory = Path.GetTempPath() });
                return 0;
            }
            // asıl kaldırıcı çıkana kadar bekle (dosyası kilitli kalmasın)
            string pidArg = args.Where(a => a.StartsWith("/pid=", StringComparison.OrdinalIgnoreCase)).Select(a => a.Substring(5)).FirstOrDefault();
            int pid;
            if (pidArg != null && int.TryParse(pidArg, out pid))
                try { Process.GetProcessById(pid).WaitForExit(15000); } catch { }
            string dir = from.TrimEnd('\\');
            string registered = null;
            using (var k = Registry.CurrentUser.OpenSubKey(Program.UninstallKey)) if (k != null) registered = k.GetValue("InstallLocation") as string;
            // güvenlik: yalnızca gerçekten Atmos'un kurulu olduğu klasör silinir
            bool ours = registered != null && string.Equals(registered.TrimEnd('\\'), dir, StringComparison.OrdinalIgnoreCase)
                        && File.Exists(Path.Combine(dir, "Atmos.exe")) && Directory.Exists(Path.Combine(dir, "depth"));
            string caption = S.T("Atmos Wallpaper'ı kaldır", "Uninstall Atmos Wallpaper");
            if (!ours)
            {
                if (!quiet) MessageBox.Show(S.T("Atmos'un kurulu olduğu klasör bulunamadı; hiçbir şey silinmedi.", "Couldn't find the Atmos install folder; nothing was removed."),
                    caption, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return 1;
            }
            if (!quiet && MessageBox.Show(S.T("Atmos Wallpaper bilgisayarından kaldırılsın mı?", "Remove Atmos Wallpaper from this computer?"),
                    caption, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return 1;

            Program.KillAtmos();

            // otomatik başlatma: Run girdisi ve Görev Yöneticisi kaydı
            try { using (var k = Registry.CurrentUser.OpenSubKey(Program.RunKey, true)) if (k != null && k.GetValue("Atmos") != null) k.DeleteValue("Atmos"); } catch { }
            try { using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run", true)) if (k != null && k.GetValue("Atmos") != null) k.DeleteValue("Atmos"); } catch { }

            // kısayollar
            foreach (var lnk in new[] {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Atmos Wallpaper.lnk"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Atmos Wallpaper.lnk") })
                try { if (File.Exists(lnk)) File.Delete(lnk); } catch { }

            // kullanıcı verisi: yalnızca sorulursa ve Geri Dönüşüm Kutusu'na
            string data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Atmos");
            if (!quiet && Directory.Exists(data) &&
                MessageBox.Show(S.T("Kitaplığın, indirilen görseller ve ayarlar da silinsin mi?\n(Geri Dönüşüm Kutusu'na taşınır; Hayır dersen bilgisayarında kalır.)",
                                    "Also remove your library, downloaded images and settings?\n(They go to the Recycle Bin; choose No to keep them.)"),
                    caption, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes)
                try { Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(data, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin); } catch { }

            try { Registry.CurrentUser.DeleteSubKeyTree(Program.UninstallKey, false); } catch { }

            // program klasörü (bu kopya geçici klasörden çalıştığı için doğrudan silinebilir; kilitli dosya için birkaç deneme)
            if (Program.ReservedFolder(dir))
            {
                // eski bir sürümle sistem/kullanıcı klasörünün kendisine kurulmuş: klasör silinmez, yalnızca Atmos'un dosyaları
                foreach (var f in new[] { "Atmos.exe", "Atmos.exe.old", "Uninstall.exe", "BENIOKU.txt", "THIRD-PARTY-NOTICES.txt", "LICENSE.txt" })
                    try { File.Delete(Path.Combine(dir, f)); } catch { }
                foreach (var d in new[] { "depth", "licenses" })
                    try { Directory.Delete(Path.Combine(dir, d), true); } catch { }
            }
            else
            for (int i = 0; i < 10 && Directory.Exists(dir); i++)
            {
                try { Directory.Delete(dir, true); }
                catch { Thread.Sleep(500); }
            }
            if (!quiet) MessageBox.Show(S.T("Atmos Wallpaper kaldırıldı.", "Atmos Wallpaper has been removed."), caption, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return 0;
        }
    }
}
