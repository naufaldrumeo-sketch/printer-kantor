using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.ServiceProcess;

namespace PrinterKantor
{
    /// Mengambil versi baru dari repo GitHub. Berkas dipakai hanya bila sidik SHA-256-nya cocok.
    static class Updater
    {
        public static string Base = "https://raw.githubusercontent.com/naufaldrumeo-sketch/printer-kantor/main/rilis/";
        static readonly string[] Files = { Work.AppExe, Work.SvcExe };

        public static Version Current { get { return System.Reflection.Assembly.GetExecutingAssembly().GetName().Version; } }

        class Web : WebClient
        {
            protected override WebRequest GetWebRequest(Uri u) { var r = base.GetWebRequest(u); r.Timeout = 20000; return r; }
        }
        static Web Client()
        {
            ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072; // TLS 1.2, wajib di GitHub
            var w = new Web { Encoding = System.Text.Encoding.UTF8, CachePolicy = new System.Net.Cache.RequestCachePolicy(System.Net.Cache.RequestCacheLevel.NoCacheNoStore) };
            w.Headers[HttpRequestHeader.UserAgent] = "PrinterKantor";
            return w;
        }

        /// null bila sudah versi terbaru.
        public static Dictionary<string, string> Check()
        {
            string t;
            using (var w = Client()) t = w.DownloadString(Base + "versi.txt?t=" + DateTime.UtcNow.Ticks);
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var line in t.Split('\n')) { int i = line.IndexOf('='); if (i > 0) d[line.Substring(0, i).Trim()] = line.Substring(i + 1).Trim(); }
            Version v;
            if (!Version.TryParse(d.Get("versi"), out v)) throw new InvalidOperationException("Informasi update tidak terbaca.");
            return v > Current ? d : null;
        }

        public static void Apply(Dictionary<string, string> info, string dir, string serviceDir, Action<string> log)
        {
            string v = Version.Parse(info.Get("versi")).ToString(), tmp = Path.Combine(dir, "update-baru");
            if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
            Directory.CreateDirectory(tmp);
            try
            {
                foreach (var f in Files)
                {
                    log("Mengunduh " + f + "...");
                    string to = Path.Combine(tmp, f);
                    using (var w = Client()) w.DownloadFile(Base + v + "/" + f, to);
                    if (!Hash(to).Equals(info.Get(f), StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("Unduhan " + f + " rusak atau tidak asli. Update dibatalkan; aplikasi lama tetap dipakai.");
                }
                log("Memasang versi " + v + "...");
                Swap(tmp, dir, Files);
                using (var s = Work.Service())
                    if (s != null)
                    {
                        log("Memperbarui layanan di PC induk...");
                        if (s.Status != ServiceControllerStatus.Stopped) { s.Stop(); s.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(30)); }
                        try { File.Copy(Path.Combine(dir, Work.SvcExe), Path.Combine(serviceDir, Work.SvcExe), true); }
                        finally { s.Start(); }
                        s.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(30));
                    }
            }
            finally { try { Directory.Delete(tmp, true); } catch { } }
        }

        // Program yang sedang berjalan tidak bisa ditimpa, tetapi bisa diganti namanya.
        static void Swap(string from, string dir, string[] files)
        {
            var done = new List<string>();
            try
            {
                foreach (var f in files)
                {
                    string cur = Path.Combine(dir, f), old = cur + ".lama";
                    if (File.Exists(old)) File.Delete(old);
                    if (File.Exists(cur)) File.Move(cur, old);
                    done.Add(f);
                    File.Move(Path.Combine(from, f), cur);
                }
            }
            catch
            {
                foreach (var f in done)
                {
                    string cur = Path.Combine(dir, f), old = cur + ".lama";
                    if (!File.Exists(old)) continue;
                    if (File.Exists(cur)) File.Delete(cur);
                    File.Move(old, cur);
                }
                throw;
            }
        }
        public static void CleanOld(string dir)
        {
            foreach (var f in Files) try { File.Delete(Path.Combine(dir, f + ".lama")); } catch { }
        }
        static string Hash(string f)
        {
            using (var s = File.OpenRead(f)) using (var h = SHA256.Create())
                return string.Concat(h.ComputeHash(s).Select(b => b.ToString("x2")));
        }
    }
}
