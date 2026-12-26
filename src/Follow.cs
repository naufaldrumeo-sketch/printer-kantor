using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Management;
using System.Net;
using System.Threading;

namespace PrinterKantor
{
    public static class TcpPort
    {
        public static string Name(string ip, int port) { return "PK_" + ip + "_" + port; }

        /// Mengambil alamat dari nama jalur buatan aplikasi ini; null bila bukan.
        public static string Ip(string portName)
        {
            var p = portName.Split('_'); IPAddress a;
            return p.Length == 3 && p[0] == "PK" && IPAddress.TryParse(p[1], out a) ? p[1] : null;
        }

        public static void Make(string ip, int port)
        {
            var scope = new ManagementScope("root\\cimv2");
            scope.Options.EnablePrivileges = true;
            scope.Connect();
            using (var c = new ManagementClass(scope, new ManagementPath("Win32_TCPIPPrinterPort"), null))
            using (var o = c.CreateInstance())
            {
                o["Name"] = Name(ip, port); o["HostAddress"] = ip; o["PortNumber"] = port;
                o["Protocol"] = 1;          // RAW
                o["SNMPEnabled"] = false;   // kalau aktif, Windows salah menandai printer sebagai offline
                o.Put();
            }
        }
    }

    /// Berjalan di PC klien: bila IP PC induk berubah, cari berdasarkan nama lalu arahkan printer ke IP baru.
    public class Follower
    {
        public const string Suffix = " (Kantor)";
        readonly Func<Dictionary<string, string>> list;           // nama printer klien -> nama PC induk
        readonly Func<string, string> currentIp;                  // null bila printer sudah tidak ada
        readonly Func<string, List<HostInfo>> find;               // "" = seluruh jaringan
        readonly Action<string, HostInfo> move;
        readonly Action<string> log;
        readonly ManualResetEvent stop = new ManualResetEvent(false);

        public Follower(Func<Dictionary<string, string>> list, Func<string, string> currentIp, Func<string, List<HostInfo>> find, Action<string, HostInfo> move, Action<string> log)
        { this.list = list; this.currentIp = currentIp; this.find = find; this.move = move; this.log = log; }

        public static Follower Real(Action<string> log)
        {
            return new Follower(() => Ini.Read(Const.ClientIni),
                q => Spool.Exists(q) ? TcpPort.Ip(Spool.Port(q)) : null,
                ip => Finder.Find(ip, ip == "" ? 4000 : 2000),
                (q, h) => { TcpPort.Make(h.Ip, h.Port); Spool.SetPort(q, TcpPort.Name(h.Ip, h.Port), "PC induk: " + h.Name); }, log);
        }

        static bool Same(HostInfo h, string host, string queue)
        {
            return h.Name.Equals(host, StringComparison.OrdinalIgnoreCase) && (h.Printer + Suffix).Equals(queue, StringComparison.OrdinalIgnoreCase);
        }

        /// true bila semua printer sudah mengarah ke PC induk yang menjawab.
        public bool Once()
        {
            bool ok = true; List<HostInfo> all = null;
            foreach (var kv in list())
            {
                try
                {
                    string ip = currentIp(kv.Key);
                    if (ip == null || find(ip).Any(h => Same(h, kv.Value, kv.Key))) continue;
                    if (all == null) all = find("");
                    var now = all.FirstOrDefault(h => Same(h, kv.Value, kv.Key));
                    if (now == null) { ok = false; continue; }   // PC induk mati: jangan ubah apa pun
                    if (now.Ip == ip) continue;
                    move(kv.Key, now);
                    log("IP PC induk " + kv.Value + " berubah: " + ip + " -> " + now.Ip + ". Printer sudah disesuaikan.");
                }
                catch (Exception e) { ok = false; log("Gagal memeriksa " + kv.Key + ": " + e.Message); }
            }
            return ok;
        }

        public void Start() { new Thread(Loop) { IsBackground = true }.Start(); }
        public void Stop() { stop.Set(); }
        void Loop()
        {
            int wait = 5;
            while (!stop.WaitOne(wait * 1000))
            {
                bool ok = false;
                try { ok = Once(); } catch (Exception e) { log(e.Message); }
                // Saat PC induk mati (malam hari), jarak pemeriksaan diperpanjang sampai 2 menit.
                wait = ok ? 30 : Math.Min(120, Math.Max(15, wait * 2));
            }
        }
    }
}
