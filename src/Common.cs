using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

[assembly: AssemblyTitle("Printer Kantor")]
[assembly: AssemblyProduct("Printer Kantor")]
[assembly: AssemblyVersion("1.0.1.0")]
[assembly: AssemblyFileVersion("1.0.1.0")]
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.5", FrameworkDisplayName = ".NET Framework 4.5")]

namespace PrinterKantor
{
    public static class Const
    {
        public const int PrintPort = 9100;      // data cetak (TCP)
        public const int FindPort = 19100;      // pencarian PC induk (UDP)
        public const string Ask = "PRINTERKANTOR?1";
        public const string Reply = "PRINTERKANTOR!1";
        public const string ServiceName = "PrinterKantor";
        public const string ClientService = "PrinterKantorKlien";
        public const string Env = "Windows x64";
        public static string DataDir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "PrinterKantor"); } }
        public static string LogDir { get { return Path.Combine(DataDir, "log"); } }
        public static string ClientIni { get { return Path.Combine(DataDir, "klien.ini"); } }
        public static string HostIni { get { return Path.Combine(DataDir, "induk.ini"); } }
    }

    public static class Ini
    {
        public static Dictionary<string, string> Read(string path)
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (!File.Exists(path)) return d;
            foreach (var line in File.ReadAllLines(path, Encoding.UTF8))
            {
                int i = line.IndexOf('=');
                if (i > 0) d[line.Substring(0, i).Trim()] = line.Substring(i + 1).Trim();
            }
            return d;
        }
        public static void Write(string path, params string[] kv)
        {
            var lines = new List<string>();
            for (int i = 0; i + 1 < kv.Length; i += 2) lines.Add(kv[i] + "=" + kv[i + 1]);
            File.WriteAllLines(path, lines.ToArray(), new UTF8Encoding(false));
        }
        public static string Get(this Dictionary<string, string> d, string k)
        {
            string v; return d.TryGetValue(k, out v) ? v : "";
        }
    }

    public class HostInfo
    {
        public string Ip, Name, Printer, Driver, Status;
        public int Port;

        public string Encode()
        {
            return string.Join("\n", new[] { Const.Reply, Name, Printer, Driver, Port.ToString(), Status });
        }
        public static HostInfo Decode(byte[] b, string ip)
        {
            var p = Encoding.UTF8.GetString(b).Split('\n');
            int port;
            if (p.Length < 6 || p[0] != Const.Reply || !int.TryParse(p[4], out port) || port < 1 || port > 65535) return null;
            return new HostInfo { Ip = ip, Name = p[1], Printer = p[2], Driver = p[3], Port = port, Status = p[5] };
        }
        public override string ToString() { return Printer + "  -  " + Name + " (" + Ip + ")"; }
    }

    public static class Finder
    {
        /// Tanya ke satu alamat, atau ke seluruh jaringan bila ip kosong.
        public static List<HostInfo> Find(string ip, int waitMs)
        {
            var found = new Dictionary<string, HostInfo>();
            using (var u = new UdpClient(new IPEndPoint(IPAddress.Any, 0)))
            {
                // Tanpa ini, balasan "port tertutup" dari satu PC memutus seluruh pencarian di Windows.
                try { u.Client.IOControl(unchecked((int)0x9800000C), new byte[] { 0 }, null); } catch { }
                u.EnableBroadcast = true;
                u.Client.ReceiveTimeout = 150;
                var q = Encoding.UTF8.GetBytes(Const.Ask);
                List<IPAddress> targets;
                if (string.IsNullOrEmpty(ip)) targets = NetworkTargets();
                else
                {
                    IPAddress a;
                    targets = new List<IPAddress>();
                    if (IPAddress.TryParse(ip, out a)) targets.Add(a);
                }
                // Dikirim dua kali karena paket WiFi kadang hilang.
                for (int round = 0; round < 2; round++)
                {
                    int n = 0;
                    foreach (var t in targets)
                    {
                        try { u.Send(q, q.Length, new IPEndPoint(t, Const.FindPort)); } catch (SocketException) { }
                        if (++n % 32 == 0) System.Threading.Thread.Sleep(10);
                    }
                    var end = DateTime.UtcNow.AddMilliseconds(waitMs / 2);
                    while (DateTime.UtcNow < end)
                    {
                        try
                        {
                            var from = new IPEndPoint(IPAddress.Any, 0);
                            var h = HostInfo.Decode(u.Receive(ref from), from.Address.ToString());
                            if (h != null) found[h.Ip] = h;
                        }
                        catch (SocketException) { }
                    }
                    if (found.Count > 0) break;
                }
            }
            // PC induk yang punya dua alamat cukup tampil sekali.
            return found.Values.GroupBy(h => h.Name).Select(g => g.OrderBy(h => h.Ip.StartsWith("127.") ? 1 : 0).First()).ToList();
        }

        public static List<string> LocalIps()
        {
            var r = new List<string>();
            foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (n.OperationalStatus != OperationalStatus.Up || n.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                var p = n.GetIPProperties();
                if (!p.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any))) continue;
                r.AddRange(p.UnicastAddresses.Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork).Select(a => a.Address.ToString()));
            }
            return r;
        }

        // Broadcast saja sering diblokir router WiFi, jadi tiap alamat di jaringan juga ditanya langsung.
        static List<IPAddress> NetworkTargets()
        {
            var r = new List<IPAddress> { IPAddress.Broadcast, IPAddress.Loopback };
            foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (n.OperationalStatus != OperationalStatus.Up || n.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                foreach (var a in n.GetIPProperties().UnicastAddresses)
                {
                    if (a.Address.AddressFamily != AddressFamily.InterNetwork || a.IPv4Mask == null) continue;
                    uint ip = ToUint(a.Address), mask = ToUint(a.IPv4Mask);
                    if (mask == 0 || (ip >> 16) == 0xA9FE) continue;
                    if (mask < 0xFFFFFC00) mask = 0xFFFFFF00;   // jaringan sangat besar: cukup /24 di sekitar PC ini
                    uint net = ip & mask, bc = net | ~mask;
                    r.Add(FromUint(bc));
                    for (uint x = net + 1; x < bc; x++) if (x != ip) r.Add(FromUint(x));
                }
            }
            return r.Distinct().ToList();
        }
        static uint ToUint(IPAddress a) { var b = a.GetAddressBytes(); return (uint)(b[0] << 24 | b[1] << 16 | b[2] << 8 | b[3]); }
        static IPAddress FromUint(uint v) { return new IPAddress(new[] { (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v }); }

        public static bool CanConnect(string ip, int port, int ms)
        {
            using (var c = new TcpClient())
            {
                try
                {
                    var ar = c.BeginConnect(ip, port, null, null);
                    if (!ar.AsyncWaitHandle.WaitOne(ms)) return false;
                    c.EndConnect(ar);
                    return true;
                }
                catch (SocketException) { return false; }
            }
        }
    }
}
