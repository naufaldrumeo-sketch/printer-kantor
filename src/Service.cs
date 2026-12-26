using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.ServiceProcess;
using System.Text;
using System.Threading;

namespace PrinterKantor
{
    static class Log
    {
        static readonly object gate = new object();
        public static string Dir = Const.LogDir, Name = "induk.log";
        public static void Add(string s)
        {
            lock (gate)
            {
                try
                {
                    string f = Path.Combine(Dir, Name);
                    if (File.Exists(f) && new FileInfo(f).Length > 1000000)
                    {
                        File.Delete(f + ".lama"); File.Move(f, f + ".lama");
                    }
                    File.AppendAllText(f, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + s + Environment.NewLine);
                }
                catch { }
            }
        }
    }

    /// Menerima cetakan dari PC klien dan meneruskannya ke printer USB.
    public class PrintServer
    {
        const int MaxClients = 32, IdleMs = 180000;
        const long MaxJob = 4L * 1024 * 1024 * 1024;
        readonly int port, findPort;
        readonly Func<string, IJob> newJob;
        readonly Func<HostInfo> info;
        TcpListener tcp; UdpClient udp;
        volatile bool stop; int active;

        public PrintServer(int port, int findPort, Func<string, IJob> newJob, Func<HostInfo> info)
        { this.port = port; this.findPort = findPort; this.newJob = newJob; this.info = info; }

        public void Start()
        {
            tcp = new TcpListener(IPAddress.Any, port);
            tcp.Start();
            udp = new UdpClient(new IPEndPoint(IPAddress.Any, findPort));
            try { udp.Client.IOControl(unchecked((int)0x9800000C), new byte[] { 0 }, null); } catch { }
            new Thread(AcceptLoop) { IsBackground = true }.Start();
            new Thread(FindLoop) { IsBackground = true }.Start();
        }
        public void Stop() { stop = true; try { tcp.Stop(); } catch { } try { udp.Close(); } catch { } }

        void AcceptLoop()
        {
            while (!stop)
            {
                try
                {
                    var c = tcp.AcceptTcpClient();
                    if (Interlocked.Increment(ref active) > MaxClients) { Interlocked.Decrement(ref active); Reset(c); continue; }
                    new Thread(() => { try { Handle(c); } finally { Interlocked.Decrement(ref active); } }) { IsBackground = true }.Start();
                }
                catch (Exception e) { if (!stop) { Log.Add("Terima sambungan: " + e.Message); Thread.Sleep(500); } }
            }
        }

        // Diputus dengan RST supaya Windows klien tahu cetakan gagal dan mencoba lagi.
        static void Reset(TcpClient c) { try { c.LingerState = new LingerOption(true, 0); c.Close(); } catch { } }

        void Handle(TcpClient c)
        {
            string from = "?"; long total = 0; IJob job = null;
            try
            {
                from = ((IPEndPoint)c.Client.RemoteEndPoint).Address.ToString();
                c.ReceiveTimeout = IdleMs;
                var buf = new byte[65536];
                var s = c.GetStream();
                int n;
                while ((n = s.Read(buf, 0, buf.Length)) > 0)
                {
                    if (job == null) job = newJob("Cetak dari " + from);
                    total += n;
                    if (total > MaxJob) throw new InvalidOperationException("Dokumen terlalu besar");
                    job.Write(buf, n);
                }
                if (job != null) { job.Finish(); Log.Add("OK dari " + from + ", " + (total / 1024 + 1) + " KB"); }
                c.Close();
            }
            catch (Exception e)
            {
                Log.Add("GAGAL dari " + from + " setelah " + total + " byte: " + e.Message);
                Reset(c);
            }
            finally { if (job != null) try { job.Dispose(); } catch { } }
        }

        void FindLoop()
        {
            while (!stop)
            {
                try
                {
                    var from = new IPEndPoint(IPAddress.Any, 0);
                    var b = udp.Receive(ref from);
                    if (Encoding.UTF8.GetString(b) != Const.Ask) continue;
                    var r = Encoding.UTF8.GetBytes(info().Encode());
                    udp.Send(r, r.Length, from);
                }
                catch (Exception e) { if (!stop) { Log.Add("Pencarian: " + e.Message); Thread.Sleep(200); } }
            }
        }
    }

    class WinService : ServiceBase
    {
        PrintServer srv;
        public WinService() { ServiceName = Const.ServiceName; }
        protected override void OnStart(string[] args)
        {
            var cfg = Ini.Read(Const.HostIni);
            string printer = cfg.Get("printer"), driver = cfg.Get("driver");
            if (printer == "") { Log.Add("induk.ini belum berisi nama printer"); throw new InvalidOperationException("induk.ini kosong"); }
            srv = new PrintServer(Const.PrintPort, Const.FindPort,
                doc => new Spool.RawJob(printer, doc),
                () => new HostInfo { Name = Environment.MachineName, Printer = printer, Driver = driver, Port = Const.PrintPort, Status = Spool.Status(printer) });
            try { srv.Start(); }
            catch (Exception e) { Log.Add("Layanan gagal mulai: " + e.Message); throw; }
            Log.Add("Layanan mulai untuk printer " + printer);
        }
        protected override void OnStop() { if (srv != null) srv.Stop(); Log.Add("Layanan berhenti"); }
    }

    class ClientService : ServiceBase
    {
        Follower f;
        public ClientService() { ServiceName = Const.ClientService; }
        protected override void OnStart(string[] args) { f = Follower.Real(Log.Add); f.Start(); Log.Add("Pemantau PC induk mulai"); }
        protected override void OnStop() { f.Stop(); Log.Add("Pemantau PC induk berhenti"); }
    }

    static class Program
    {
        static void Main(string[] a)
        {
            if (a.Length > 0 && a[0] == "klien") { Log.Name = "klien.log"; ServiceBase.Run(new ClientService()); }
            else ServiceBase.Run(new WinService());
        }
    }
}
