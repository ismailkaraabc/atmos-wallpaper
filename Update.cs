using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using Microsoft.Win32;

namespace Wallpaper3D
{
    // Otomatik güncelleme. version.json'da küçük bir güncelleme paketi tanımlıysa (yalnızca Atmos.exe ve metin dosyaları;
    // modeller değişmediği sürece) paket indirilir, SHA-256'sı version.json'daki değerle doğrulanır ve dosyalar yerinde
    // değiştirilir: çalışan Atmos.exe ".old" adına taşınır, yenisi yerine konur; yeni sürüm bir sonraki başlatmada çalışır.
    // Paket yalnızca bu deponun GitHub sürüm dosyalarından gelebilir. Paket yoksa ya da klasöre yazılamıyorsa yalnızca haber verilir.
    static class Updater
    {
        // kısa süreli dosya kilitlerinde (virüsten koruma taraması) birkaç kez dener
        static void Retry(Action a)
        {
            for (int i = 0; ; i++)
            {
                try { a(); return; }
                catch (Exception ex)
                {
                    if (i >= 4 || !(ex is IOException || ex is UnauthorizedAccessException)) throw;
                    System.Threading.Thread.Sleep(250);
                }
            }
        }

        public const string RepoPath = "/ismailkaraabc/atmos-wallpaper";
        public const string PagePrefix = "https://github.com" + RepoPath;
        public const string PkgPrefix = PagePrefix + "/releases/download/";
        public const string DefaultPage = PagePrefix + "/releases/latest";
        public const long MaxPackage = 8L * 1024 * 1024;
        const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\AtmosWallpaper";
        static readonly string[] Files = { "BENIOKU.txt", "THIRD-PARTY-NOTICES.txt", "LICENSE.txt", "Atmos.exe" };   // Atmos.exe en son değişir

        public class Info
        {
            public string Version, PageUrl, PkgUrl, PkgSha;
            public bool Newer;        // kullanılan sürümden yeni
            public bool HasPackage;   // bu sürümden küçük paketle güncellenebilir
        }

        static Version Norm(Version v) { return new Version(v.Major, v.Minor, Math.Max(0, v.Build), Math.Max(0, v.Revision)); }

        static bool IsHex64(string s)
        {
            if (s == null || s.Length != 64) return false;
            foreach (char c in s) if (!Uri.IsHexDigit(c)) return false;
            return true;
        }

        // version.json: {"version":"1.1.1","url":"...","pkg":"https://github.com/.../releases/download/v1.1.1/Atmos-1.1.1-update.zip",
        //                "pkgSha256":"<64 hane>","pkgFrom":"1.0"}  pkgFrom: paketle güncellenebilen en eski sürüm
        public static Info Parse(object json, string have)
        {
            var i = new Info { Version = Net.S(json, "version"), PageUrl = DefaultPage };
            Version got, cur, from;
            if (i.Version == null || !System.Version.TryParse(i.Version, out got) || !System.Version.TryParse(have, out cur)) return i;
            got = Norm(got); cur = Norm(cur);
            i.Newer = got > cur;
            string url = Net.S(json, "url");
            Uri u;
            if (url != null && Uri.TryCreate(url, UriKind.Absolute, out u) && u.Scheme == Uri.UriSchemeHttps
                && u.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) && u.AbsolutePath.StartsWith(RepoPath, StringComparison.OrdinalIgnoreCase))
                i.PageUrl = u.AbsoluteUri;
            string pkg = Net.S(json, "pkg"), sha = Net.S(json, "pkgSha256"), pf = Net.S(json, "pkgFrom");
            if (i.Newer && pkg != null && pkg.StartsWith(PkgPrefix, StringComparison.Ordinal) && Uri.TryCreate(pkg, UriKind.Absolute, out u)
                && IsHex64(sha) && pf != null && System.Version.TryParse(pf, out from) && Norm(from) <= cur)
            {
                i.PkgUrl = pkg; i.PkgSha = sha; i.HasPackage = true;
            }
            return i;
        }

        public static string AppDir { get { return AppDomain.CurrentDomain.BaseDirectory; } }

        // Yerinde güncelleme yapılabilir mi: kurulu ad (Atmos.exe) ile çalışıyor ve klasöre yazılabiliyor olmalı
        public static bool CanInstall(string appDir)
        {
            try
            {
                string exe = Process.GetCurrentProcess().MainModule.FileName;
                if (!Path.GetFileName(exe).Equals("Atmos.exe", StringComparison.OrdinalIgnoreCase)) return false;
                if (!SameDir(Path.GetDirectoryName(exe), appDir)) return false;
                string probe = Path.Combine(appDir, "update-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp");
                File.WriteAllText(probe, "");
                File.Delete(probe);
                return true;
            }
            catch { return false; }
        }

        static bool SameDir(string a, string b)
        {
            try { return string.Equals(Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase); }
            catch { return false; }
        }

        public static void Install(Net net, Info info, string appDir)
        {
            Apply(net.GetRelease(info.PkgUrl, MaxPackage), info.PkgSha, info.Version, appDir);
        }

        // Paketi doğrular ve dosyaları değiştirir. Hata olursa hiçbir dosya değişmiş kalmaz.
        public static void Apply(byte[] zip, string sha, string version, string appDir)
        {
            string got;
            using (var s = SHA256.Create()) got = BitConverter.ToString(s.ComputeHash(zip)).Replace("-", "");
            if (!got.Equals(sha, StringComparison.OrdinalIgnoreCase)) throw new Exception("package checksum mismatch");
            var fresh = new List<string>();
            try
            {
                using (var ms = new MemoryStream(zip))
                using (var za = new ZipArchive(ms, ZipArchiveMode.Read))
                    foreach (var e in za.Entries)
                    {
                        // yalnızca bilinen dosyalar, alt klasör yok
                        string name = Array.Find(Files, f => f.Equals(e.FullName, StringComparison.OrdinalIgnoreCase));
                        if (name == null) throw new Exception("unexpected file in package: " + e.FullName);
                        if (e.Length > 32L * 1024 * 1024 || fresh.Contains(name)) throw new Exception("bad package entry: " + e.FullName);
                        using (var src = e.Open())
                        using (var dst = new FileStream(Path.Combine(appDir, name + ".new"), FileMode.Create))
                            src.CopyTo(dst);
                        fresh.Add(name);
                    }
                if (!fresh.Contains("Atmos.exe")) throw new Exception("package has no Atmos.exe");
                // paketteki uygulama gerçekten duyurulan sürüm mü (başka ya da eski bir sürüm kurulmasın)
                Version want, has;
                string fv = FileVersionInfo.GetVersionInfo(Path.Combine(appDir, "Atmos.exe.new")).FileVersion ?? "";
                if (!System.Version.TryParse(version, out want) || !System.Version.TryParse(fv, out has) || Norm(want) != Norm(has))
                    throw new Exception("package version mismatch: " + fv);

                var done = new List<string>();
                try
                {
                    foreach (var name in Files)
                    {
                        if (!fresh.Contains(name)) continue;
                        string target = Path.Combine(appDir, name), old = target + ".old";
                        // dosya o an taranıyor (virüsten koruma) ya da kısa süreliğine açık olabilir: birkaç kez denenir
                        Retry(() => { if (File.Exists(old)) File.Delete(old); });
                        Retry(() => { if (File.Exists(target)) File.Move(target, old); });   // çalışan exe taşınabilir, silinemez
                        done.Add(name);
                        Retry(() => File.Move(target + ".new", target));
                    }
                }
                catch
                {
                    // geri al: yarım kalan kurulum uygulamayı açılmaz bırakmasın. Geri alınamayan dosya günlüğe yazılır.
                    foreach (var name in done)
                    {
                        string target = Path.Combine(appDir, name), old = target + ".old";
                        try { Retry(() => { if (File.Exists(old)) { if (File.Exists(target)) File.Delete(target); File.Move(old, target); } }); }
                        catch (Exception ex) { Store.Log("update: could not restore " + name + ": " + ex.Message); }
                    }
                    throw;
                }
            }
            finally
            {
                foreach (var name in fresh) try { File.Delete(Path.Combine(appDir, name + ".new")); } catch { }
            }
            // "Yüklü uygulamalar"daki sürüm (yalnızca kayıtlı kurulum klasörü buysa)
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(UninstallKey, true))
                    if (k != null && SameDir(k.GetValue("InstallLocation") as string ?? "", appDir)) k.SetValue("DisplayVersion", version);
            }
            catch { }
        }

        // Artık kullanılmayan paket dosyası (bkz. Depth.LayersOn): 208 MB boşuna yer tutmasın. Yalnızca kayıtlı kurulum
        // klasöründe silinir; elle açılmış (taşınabilir) bir klasör kullanıcınındır, ona dokunulmaz.
        public static void RemoveRetired(string appDir)
        {
            if (Depth.LayersOn) return;
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(UninstallKey))
                    if (k == null || !SameDir(k.GetValue("InstallLocation") as string ?? "", appDir)) return;
                string f = Path.Combine(appDir, "depth", "lama_fp32.onnx");
                if (!File.Exists(f)) return;
                File.Delete(f);
                Store.Log("retired: lama_fp32.onnx removed");
            }
            catch (Exception ex) { Store.Log("retired: " + ex.Message); }
        }

        // Önceki güncellemeden kalan dosyaları siler (eski sürüm kapandıktan sonra)
        public static void Cleanup(string appDir)
        {
            foreach (var name in Files)
                foreach (var ext in new[] { ".old", ".new" })
                    try { string f = Path.Combine(appDir, name + ext); if (File.Exists(f)) File.Delete(f); } catch { }
        }
    }
}
