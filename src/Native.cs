using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace PrinterKantor
{
    public class DriverInfo { public string Name, Inf; public int Version; }

    /// Panggilan langsung ke spooler Windows (winspool.drv).
    public static class Spool
    {
        const string DLL = "winspool.drv";

        [StructLayout(LayoutKind.Sequential)]
        public struct PRINTER_INFO_2
        {
            public IntPtr pServerName, pPrinterName, pShareName, pPortName, pDriverName, pComment, pLocation,
                pDevMode, pSepFile, pPrintProcessor, pDatatype, pParameters, pSecurityDescriptor;
            public uint Attributes, Priority, DefaultPriority, StartTime, UntilTime, Status, cJobs, AveragePPM;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct DRIVER_INFO_8
        {
            public uint cVersion;
            public IntPtr pName, pEnvironment, pDriverPath, pDataFile, pConfigFile, pHelpFile, pDependentFiles,
                pMonitorName, pDefaultDataType, pszzPreviousNames;
            public System.Runtime.InteropServices.ComTypes.FILETIME ftDriverDate;
            public ulong dwlDriverVersion;
            public IntPtr pszMfgName, pszOEMUrl, pszHardwareID, pszProvider, pszPrintProcessor, pszVendorSetup,
                pszzColorProfiles, pszInfPath;
            public uint dwPrinterDriverAttributes;
            public IntPtr pszzCoreDriverDependencies;
            public System.Runtime.InteropServices.ComTypes.FILETIME ftMinInboxDriverVerDate;
            public ulong dwlMinInboxDriverVerVersion;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct PRINTER_DEFAULTS { public IntPtr pDatatype, pDevMode; public uint Access; }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct DOC_INFO_1 { public string pDocName, pOutputFile, pDatatype; }

        [DllImport(DLL, CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "OpenPrinterW")]
        static extern bool OpenPrinter(string name, out IntPtr h, IntPtr def);
        [DllImport(DLL, CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "OpenPrinterW")]
        static extern bool OpenPrinter(string name, out IntPtr h, ref PRINTER_DEFAULTS def);
        [DllImport(DLL, SetLastError = true)] static extern bool ClosePrinter(IntPtr h);
        [DllImport(DLL, SetLastError = true)] static extern bool DeletePrinter(IntPtr h);
        [DllImport(DLL, SetLastError = true, EntryPoint = "GetPrinterW")]
        static extern bool GetPrinter(IntPtr h, uint level, IntPtr buf, uint cb, out uint need);
        [DllImport(DLL, SetLastError = true, EntryPoint = "SetPrinterW")]
        static extern bool SetPrinter(IntPtr h, uint level, IntPtr buf, uint cmd);
        [DllImport(DLL, CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "GetPrinterDriverW")]
        static extern bool GetPrinterDriver(IntPtr h, string env, uint level, IntPtr buf, uint cb, out uint need);
        [DllImport(DLL, CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "EnumPrinterDriversW")]
        static extern bool EnumPrinterDrivers(string srv, string env, uint level, IntPtr buf, uint cb, out uint need, out uint count);
        [DllImport(DLL, CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "AddPrinterW")]
        static extern IntPtr AddPrinter(string srv, uint level, ref PRINTER_INFO_2 info);
        [DllImport(DLL, CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "SetDefaultPrinterW")]
        static extern bool SetDefaultPrinter(string name);
        [DllImport(DLL, CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "StartDocPrinterW")]
        static extern uint StartDocPrinter(IntPtr h, uint level, ref DOC_INFO_1 di);
        [DllImport(DLL, SetLastError = true)] static extern bool EndDocPrinter(IntPtr h);
        [DllImport(DLL, SetLastError = true)] static extern bool StartPagePrinter(IntPtr h);
        [DllImport(DLL, SetLastError = true)] static extern bool EndPagePrinter(IntPtr h);
        [DllImport(DLL, SetLastError = true)] static extern bool AbortPrinter(IntPtr h);
        [DllImport(DLL, SetLastError = true)] static extern bool WritePrinter(IntPtr h, byte[] buf, uint cb, out uint written);
        [DllImport(DLL, CharSet = CharSet.Unicode, EntryPoint = "UploadPrinterDriverPackageW")]
        static extern int UploadPrinterDriverPackage(string srv, string inf, string env, uint flags, IntPtr hwnd, StringBuilder dest, ref uint cch);
        [DllImport(DLL, CharSet = CharSet.Unicode, EntryPoint = "InstallPrinterDriverFromPackageW")]
        static extern int InstallPrinterDriverFromPackage(string srv, string inf, string driver, string env, uint flags);

        static Win32Exception Err(string what)
        {
            var e = new Win32Exception(Marshal.GetLastWin32Error());
            return new Win32Exception(e.NativeErrorCode, what + ": " + e.Message + " (kode " + e.NativeErrorCode + ")");
        }
        static IntPtr Open(string name, bool admin)
        {
            IntPtr h;
            if (admin)
            {
                var d = new PRINTER_DEFAULTS { Access = 0x000F000C }; // PRINTER_ALL_ACCESS
                if (!OpenPrinter(name, out h, ref d)) throw Err("Tidak bisa membuka printer " + name);
            }
            else if (!OpenPrinter(name, out h, IntPtr.Zero)) throw Err("Tidak bisa membuka printer " + name);
            return h;
        }
        static T WithInfo2<T>(IntPtr h, Func<IntPtr, PRINTER_INFO_2, T> f)
        {
            uint need;
            GetPrinter(h, 2, IntPtr.Zero, 0, out need);
            if (need == 0) throw Err("Tidak bisa membaca data printer");
            IntPtr buf = Marshal.AllocHGlobal((int)need);
            try
            {
                if (!GetPrinter(h, 2, buf, need, out need)) throw Err("Tidak bisa membaca data printer");
                return f(buf, (PRINTER_INFO_2)Marshal.PtrToStructure(buf, typeof(PRINTER_INFO_2)));
            }
            finally { Marshal.FreeHGlobal(buf); }
        }

        public static bool Exists(string name)
        {
            IntPtr h;
            if (!OpenPrinter(name, out h, IntPtr.Zero)) return false;
            ClosePrinter(h); return true;
        }

        public static string Port(string name)
        {
            var h = Open(name, false);
            try { return WithInfo2(h, (b, i) => Marshal.PtrToStringUni(i.pPortName) ?? ""); }
            finally { ClosePrinter(h); }
        }

        public static string Status(string name)
        {
            IntPtr h;
            if (!OpenPrinter(name, out h, IntPtr.Zero)) return "Printer tidak ditemukan di PC induk";
            try { return WithInfo2(h, (b, i) => StatusText(i.Status, i.Attributes, i.cJobs)); }
            catch (Win32Exception e) { return e.Message; }
            finally { ClosePrinter(h); }
        }

        public static string StatusText(uint s, uint attr, uint jobs)
        {
            if ((attr & 0x400) != 0 || (s & 0x80) != 0) return "Printer offline: cek kabel USB dan tombol power";
            if ((s & 0x8) != 0) return "Kertas macet";
            if ((s & 0x10) != 0) return "Kertas habis";
            if ((s & 0x40) != 0) return "Masalah kertas";
            if ((s & 0x400000) != 0) return "Penutup printer terbuka";
            if ((s & 0x40000) != 0) return "Tinta habis";
            if ((s & 0x1) != 0) return "Printer sedang di-pause di PC induk";
            if ((s & 0x100002) != 0) return "Printer error: cek lampu di printer";
            return jobs > 0 ? "Siap (" + jobs + " antrean)" : "Siap";
        }

        public static DriverInfo Driver(string printer)
        {
            var h = Open(printer, false);
            try
            {
                uint need;
                GetPrinterDriver(h, Const.Env, 8, IntPtr.Zero, 0, out need);
                if (need == 0) throw Err("Tidak bisa membaca driver printer");
                IntPtr buf = Marshal.AllocHGlobal((int)need);
                try
                {
                    if (!GetPrinterDriver(h, Const.Env, 8, buf, need, out need)) throw Err("Tidak bisa membaca driver printer");
                    var d = (DRIVER_INFO_8)Marshal.PtrToStructure(buf, typeof(DRIVER_INFO_8));
                    return new DriverInfo { Name = Marshal.PtrToStringUni(d.pName), Inf = Marshal.PtrToStringUni(d.pszInfPath) ?? "", Version = (int)d.cVersion };
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
            finally { ClosePrinter(h); }
        }

        public static bool DriverInstalled(string driver)
        {
            uint need, n;
            EnumPrinterDrivers(null, Const.Env, 1, IntPtr.Zero, 0, out need, out n);
            if (need == 0) return false;
            IntPtr buf = Marshal.AllocHGlobal((int)need);
            try
            {
                if (!EnumPrinterDrivers(null, Const.Env, 1, buf, need, out need, out n)) throw Err("Tidak bisa membaca daftar driver");
                for (int i = 0; i < n; i++)
                    if (string.Equals(Marshal.PtrToStringUni(Marshal.ReadIntPtr(buf, i * IntPtr.Size)), driver, StringComparison.OrdinalIgnoreCase)) return true;
                return false;
            }
            finally { Marshal.FreeHGlobal(buf); }
        }

        public static void InstallDriver(string inf, string driver, IntPtr hwnd)
        {
            uint cch = 1024;
            var dest = new StringBuilder((int)cch);
            int hr = UploadPrinterDriverPackage(null, inf, Const.Env, 1 | 2, IntPtr.Zero, dest, ref cch);
            if (hr != 0)
            {   // Coba lagi dengan dialog Windows, supaya pengguna bisa menyetujui penerbit driver.
                cch = 1024; dest = new StringBuilder((int)cch);
                hr = UploadPrinterDriverPackage(null, inf, Const.Env, 2, hwnd, dest, ref cch);
            }
            if (hr != 0) throw HrErr("Windows menolak paket driver", hr);
            hr = InstallPrinterDriverFromPackage(null, dest.ToString(), driver, Const.Env, 0);
            if (hr != 0) throw HrErr("Driver gagal dipasang", hr);
        }
        static Exception HrErr(string what, int hr)
        {
            int code = (hr & 0xFFFF0000) == 0x80070000 ? hr & 0xFFFF : hr;
            return new Win32Exception(code, what + ": " + new Win32Exception(code).Message + " (kode 0x" + hr.ToString("X8") + ")");
        }

        public static void Add(string name, string driver, string port, string location)
        {
            var mem = new List<IntPtr>();
            Func<string, IntPtr> s = x => { var p = Marshal.StringToHGlobalUni(x); mem.Add(p); return p; };
            try
            {
                var i = new PRINTER_INFO_2
                {
                    pPrinterName = s(name), pPortName = s(port), pDriverName = s(driver),
                    pLocation = s(location), pComment = s("Dibuat oleh Printer Kantor"),
                    pPrintProcessor = s("winprint"), pDatatype = s("RAW"), Attributes = 0x40, Priority = 1
                };
                var h = AddPrinter(null, 2, ref i);
                if (h == IntPtr.Zero) throw Err("Printer gagal ditambahkan");
                ClosePrinter(h);
            }
            finally { mem.ForEach(Marshal.FreeHGlobal); }
        }

        public static void SetPort(string name, string port, string location)
        {
            var h = Open(name, true);
            IntPtr p = Marshal.StringToHGlobalUni(port), l = Marshal.StringToHGlobalUni(location);
            try
            {
                WithInfo2(h, (b, i) =>
                {
                    i.pPortName = p; i.pLocation = l; i.pSecurityDescriptor = IntPtr.Zero;
                    i.Attributes &= ~0x400u; // hapus tanda "Use Printer Offline"
                    Marshal.StructureToPtr(i, b, false);
                    if (!SetPrinter(h, 2, b, 0)) throw Err("Alamat printer gagal diganti");
                    return 0;
                });
            }
            finally { ClosePrinter(h); Marshal.FreeHGlobal(p); Marshal.FreeHGlobal(l); }
        }

        public static void Delete(string name)
        {
            var h = Open(name, true);
            try { if (!DeletePrinter(h)) throw Err("Printer gagal dihapus"); }
            finally { ClosePrinter(h); }
        }

        public static void MakeDefault(string name) { if (!SetDefaultPrinter(name)) throw Err("Gagal menjadikan printer utama"); }

        /// Satu dokumen mentah yang dikirim ke antrean printer lokal.
        public sealed class RawJob : IJob
        {
            IntPtr h; bool open;
            public RawJob(string printer, string doc)
            {
                string type = Driver(printer).Version >= 4 ? "XPS_PASS" : "RAW";
                h = Open(printer, false);
                var di = new DOC_INFO_1 { pDocName = doc, pDatatype = type };
                if (StartDocPrinter(h, 1, ref di) == 0) { var e = Err("Tidak bisa memulai cetak"); ClosePrinter(h); h = IntPtr.Zero; throw e; }
                open = true;
                if (!StartPagePrinter(h)) { var e = Err("Tidak bisa memulai halaman"); Dispose(); throw e; }
            }
            public void Write(byte[] b, int n)
            {
                while (n > 0)
                {
                    uint w;
                    if (!WritePrinter(h, b, (uint)n, out w)) throw Err("Gagal mengirim data ke printer");
                    if (w == 0) throw new InvalidOperationException("Printer berhenti menerima data");
                    n -= (int)w;
                    if (n > 0) { var rest = new byte[n]; Buffer.BlockCopy(b, (int)w, rest, 0, n); b = rest; }
                }
            }
            public void Finish() { EndPagePrinter(h); open = false; if (!EndDocPrinter(h)) throw Err("Gagal menyelesaikan cetak"); }
            public void Dispose()
            {
                if (h == IntPtr.Zero) return;
                if (open) AbortPrinter(h);   // sambungan putus di tengah: batalkan, jangan cetak setengah
                ClosePrinter(h); h = IntPtr.Zero;
            }
        }
    }

    public interface IJob : IDisposable { void Write(byte[] b, int n); void Finish(); }
}
