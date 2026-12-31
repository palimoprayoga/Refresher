// Refresher - system cleaner sederhana untuk Windows 10 dan 11.
// Bisa dikompilasi dengan csc.exe bawaan Windows (jalankan build.bat).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("Refresher")]
[assembly: AssemblyProduct("Refresher")]
[assembly: AssemblyDescription("System cleaner for Windows")]
[assembly: AssemblyVersion("4.1.0.0")]
[assembly: AssemblyFileVersion("4.1.0.0")]

namespace RefresherApp
{
    // ---------------------------------------------------------------- mesin
    enum Ikon { File, Meter, Sampah, Unduh, Gambar, Peringatan, Sapu, Explorer, Web, Program, Cari }

    class Hasil
    {
        public long Byte;        // ukuran yang ditemukan / dihapus
        public int Jumlah;       // file yang ditemukan / dihapus
        public int Dilewati;     // file yang gagal dihapus (biasanya sedang dipakai)
        public int Tertunda;     // file yang dijadwalkan terhapus saat restart
        public string Masalah;   // null kalau tidak ada masalah
        public string Catatan;   // keterangan tambahan, hasilnya tetap dipakai
    }

    abstract class Target
    {
        public string Nama, Keterangan, Lokasi;
        public Ikon Ikon;
        public abstract Hasil Pindai();
        public abstract Hasil Bersihkan();
    }

    class TargetFolder : Target
    {
        readonly string[] folder;
        public string Pola;                 // kalau diisi: hanya file dengan pola ini, tanpa subfolder
        public bool ButuhAdmin;
        public bool TundaKalauTerkunci;     // file terkunci dihapus Windows saat restart

        public TargetFolder(Ikon ikon, string nama, string keterangan, string lokasi, params string[] folder)
        {
            Ikon = ikon; Nama = nama; Keterangan = keterangan; Lokasi = lokasi;
            this.folder = folder;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool MoveFileExW(string dari, string ke, int bendera);

        public static bool Admin()
        {
            using (WindowsIdentity id = WindowsIdentity.GetCurrent())
                return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }

        public override Hasil Pindai() { return Jalan(false); }
        public override Hasil Bersihkan() { return Jalan(true); }

        protected Hasil Jalan(bool hapus)
        {
            Hasil h = new Hasil();
            if (ButuhAdmin && !Admin()) { h.Masalah = "Needs administrator access"; return h; }
            int ditolak = 0;
            foreach (string f in folder)
            {
                if (!AmanDihapus(f)) { h.Masalah = "Unusual folder location, skipped to be safe"; return h; }
                if (!Directory.Exists(f)) continue;
                // Folder yang ternyata junction/symlink tidak diikuti.
                if ((File.GetAttributes(f) & FileAttributes.ReparsePoint) != 0) continue;
                string[] isi;
                try { isi = Pola == null ? Directory.GetFileSystemEntries(f) : Directory.GetFiles(f, Pola); }
                catch (UnauthorizedAccessException) { ditolak++; continue; }
                catch (IOException) { ditolak++; continue; }
                // Hanya ISI folder yang diproses; folder utamanya sendiri tidak dihapus.
                foreach (string s in isi) Proses(s, hapus, h);
            }
            if (ditolak > 0 && ditolak == folder.Length) h.Masalah = "Folder can't be read";
            return h;
        }

        // Isi satu folder; dilewati kalau tidak ada, tidak wajar, atau ternyata tautan.
        protected void Isi(string f, bool hapus, Hasil h)
        {
            if (!Directory.Exists(f) || !AmanDihapus(f)) return;
            if ((File.GetAttributes(f) & FileAttributes.ReparsePoint) != 0) return;
            try { foreach (string s in Directory.GetFileSystemEntries(f)) Proses(s, hapus, h); }
            catch (IOException) { h.Dilewati++; }
            catch (UnauthorizedAccessException) { h.Dilewati++; }
        }

        void Proses(string p, bool hapus, Hasil h)
        {
            try
            {
                FileAttributes a = File.GetAttributes(p);
                bool map = (a & FileAttributes.Directory) != 0;
                bool tautan = (a & FileAttributes.ReparsePoint) != 0;

                if (map && !tautan)
                {
                    string[] isi;
                    try { isi = Directory.GetFileSystemEntries(p); }
                    catch (Exception e) { if (!Wajar(e)) throw; h.Dilewati++; return; }
                    foreach (string s in isi) Proses(s, hapus, h);
                    if (hapus)
                    {
                        // Gagal kalau masih ada isi yang sedang dipakai: biarkan saja.
                        try
                        {
                            if ((a & FileAttributes.ReadOnly) != 0) File.SetAttributes(p, FileAttributes.Directory);
                            Directory.Delete(p, false);
                        }
                        catch (Exception e) { if (!Wajar(e)) throw; }
                    }
                    return;
                }

                if (map)
                {
                    // Junction/symlink: hapus tautannya saja, isi folder tujuan tidak disentuh.
                    if (hapus) Directory.Delete(p, false);
                    return;
                }

                long ukuran = tautan ? 0 : new FileInfo(p).Length;
                if (hapus)
                {
                    try
                    {
                        if ((a & FileAttributes.ReadOnly) != 0) File.SetAttributes(p, FileAttributes.Normal);
                        File.Delete(p);
                    }
                    catch (Exception e)
                    {
                        if (!Wajar(e)) throw;
                        if (e is FileNotFoundException || e is DirectoryNotFoundException) return;
                        // 4 = MOVEFILE_DELAY_UNTIL_REBOOT
                        if (TundaKalauTerkunci && MoveFileExW(p, null, 4)) h.Tertunda++;
                        else h.Dilewati++;
                        return;
                    }
                }
                h.Byte += ukuran;
                h.Jumlah++;
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
            catch (Exception e) { if (!Wajar(e)) throw; h.Dilewati++; }
        }

        static bool Wajar(Exception e)
        {
            return e is IOException || e is UnauthorizedAccessException
                || e is System.Security.SecurityException || e is ArgumentException
                || e is NotSupportedException;
        }

        // Menolak lokasi seperti C:\, C:\Windows, atau folder pengguna, untuk
        // berjaga-jaga kalau variabel TEMP di komputer ini salah diatur.
        public static bool AmanDihapus(string path)
        {
            if (string.IsNullOrEmpty(path) || !Path.IsPathRooted(path)) return false;
            string p = Rapikan(path);
            if (p == Rapikan(Path.GetPathRoot(path))) return false;
            Environment.SpecialFolder[] penting = {
                Environment.SpecialFolder.Windows, Environment.SpecialFolder.System,
                Environment.SpecialFolder.UserProfile, Environment.SpecialFolder.ProgramFiles,
                Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.CommonApplicationData,
                Environment.SpecialFolder.ApplicationData, Environment.SpecialFolder.LocalApplicationData,
                Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.MyDocuments,
                Environment.SpecialFolder.MyPictures, Environment.SpecialFolder.MyMusic,
                Environment.SpecialFolder.MyVideos };
            foreach (Environment.SpecialFolder f in penting)
            {
                string q = Environment.GetFolderPath(f);
                if (string.IsNullOrEmpty(q)) continue;
                if (Rapikan(q).StartsWith(p, StringComparison.Ordinal)) return false;
            }
            // Folder pribadi: isinya juga tidak boleh disentuh.
            Environment.SpecialFolder[] pribadi = {
                Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.MyDocuments,
                Environment.SpecialFolder.MyPictures, Environment.SpecialFolder.MyMusic,
                Environment.SpecialFolder.MyVideos };
            string profil = Rapikan(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
            foreach (Environment.SpecialFolder f in pribadi)
            {
                string q = Environment.GetFolderPath(f);
                if (string.IsNullOrEmpty(q) || Rapikan(q) == profil) continue;
                if (p.StartsWith(Rapikan(q), StringComparison.Ordinal)) return false;
            }
            return true;
        }

        static string Rapikan(string p)
        {
            return Path.GetFullPath(p).TrimEnd(new char[] { '\\', '/' }).ToUpperInvariant() + Path.DirectorySeparatorChar;
        }
    }

    // Cache browser saja: password, riwayat, cookie, dan ekstensi tidak pernah disentuh.
    class TargetBrowser : TargetFolder
    {
        class Profil { public string Browser; public string[] Cache; public string[] Kunci; }

        public TargetBrowser() : base(Ikon.Web, "Browser cache", "Saved page files and images. Passwords and history stay.", "") { }

        static List<Profil> Cari()
        {
            string lokal = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string jelajah = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            List<Profil> h = new List<Profil>();
            string[,] chromium = {
                { "Chrome", @"Google\Chrome\User Data" }, { "Edge", @"Microsoft\Edge\User Data" },
                { "Brave", @"BraveSoftware\Brave-Browser\User Data" }, { "Vivaldi", @"Vivaldi\User Data" },
                { "Opera", @"Opera Software\Opera Stable" }, { "Opera GX", @"Opera Software\Opera GX Stable" } };
            for (int i = 0; i < chromium.GetLength(0); i++)
            {
                string akar = Path.Combine(lokal, chromium[i, 1]);
                if (!Directory.Exists(akar)) continue;
                List<string> calon = new List<string>();
                calon.Add(akar);        // Opera lama menyimpan cache langsung di sini
                try { calon.AddRange(Directory.GetDirectories(akar)); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                foreach (string p in calon)
                {
                    string c = Path.Combine(p, @"Cache\Cache_Data");
                    if (!Directory.Exists(c)) continue;
                    Profil x = new Profil();
                    x.Browser = chromium[i, 0];
                    x.Cache = new string[] { Path.Combine(p, "Cache"), Path.Combine(p, "Code Cache"), Path.Combine(p, "GPUCache") };
                    x.Kunci = new string[] { Path.Combine(c, "index"), Path.Combine(c, "data_1"), Path.Combine(p, @"Network\Cookies") };
                    h.Add(x);
                }
            }
            string ff = Path.Combine(lokal, @"Mozilla\Firefox\Profiles");
            if (Directory.Exists(ff))
                try
                {
                    foreach (string p in Directory.GetDirectories(ff))
                    {
                        if (!Directory.Exists(Path.Combine(p, "cache2"))) continue;
                        Profil x = new Profil();
                        x.Browser = "Firefox";
                        x.Cache = new string[] { Path.Combine(p, "cache2") };
                        x.Kunci = new string[] { Path.Combine(jelajah, @"Mozilla\Firefox\Profiles\" + Path.GetFileName(p) + @"\parent.lock") };
                        h.Add(x);
                    }
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            return h;
        }

        // Browser yang sedang memakai profil ini memegang file-file kuncinya.
        static bool Dipakai(Profil p)
        {
            foreach (string f in p.Kunci)
            {
                if (!File.Exists(f)) continue;
                try { using (new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.None)) { } }
                catch (IOException) { return true; }
                catch (UnauthorizedAccessException) { return true; }
            }
            return false;
        }

        public override Hasil Pindai() { return Kerjakan(false); }
        public override Hasil Bersihkan() { return Kerjakan(true); }

        Hasil Kerjakan(bool hapus)
        {
            Hasil h = new Hasil();
            List<string> ada = new List<string>(), terbuka = new List<string>();
            foreach (Profil p in Cari())
            {
                if (!ada.Contains(p.Browser)) ada.Add(p.Browser);
                if (Dipakai(p))
                {
                    if (!terbuka.Contains(p.Browser)) terbuka.Add(p.Browser);
                    continue;
                }
                foreach (string c in p.Cache) Isi(c, hapus, h);
            }
            Lokasi = ada.Count == 0 ? "No supported browser found" : string.Join(", ", ada.ToArray());
            if (terbuka.Count > 0) h.Catatan = "Close " + string.Join(", ", terbuka.ToArray()) + (terbuka.Count == 1 ? " to clean it too" : " to clean them too");
            return h;
        }
    }

    // Cache Windows Update: layanannya dihentikan sebentar, lalu dinyalakan lagi.
    class TargetWindowsUpdate : TargetFolder
    {
        static readonly string[] layanan = { "wuauserv", "bits" };

        public TargetWindowsUpdate(string folder)
            : base(Ikon.Unduh, "Update downloads", "Windows Update installers kept after download.", folder, folder)
        { ButuhAdmin = true; }

        public override Hasil Bersihkan()
        {
            Hasil awal = Pindai();
            if (awal.Masalah != null || awal.Jumlah == 0) return awal;
            if (Process.GetProcessesByName("TiWorker").Length > 0)
            {
                awal = new Hasil();
                awal.Masalah = "Windows is installing an update, try again later";
                return awal;
            }
            List<string> dihentikan = new List<string>();
            try
            {
                foreach (string n in layanan)
                    if (!Hentikan(n, dihentikan))
                    {
                        Hasil g = new Hasil();
                        g.Masalah = "Windows Update couldn't be paused, try again later";
                        return g;
                    }
                return Jalan(true);
            }
            finally
            {
                dihentikan.Reverse();
                foreach (string n in dihentikan)
                    try { using (ServiceController s = new ServiceController(n)) s.Start(); }
                    catch (InvalidOperationException) { }   // sudah dinyalakan lagi oleh Windows
            }
        }

        static bool Hentikan(string nama, List<string> dihentikan)
        {
            using (ServiceController s = new ServiceController(nama))
            {
                try { if (s.Status == ServiceControllerStatus.Stopped) return true; }
                catch (InvalidOperationException) { return true; }   // layanan tidak ada
                try
                {
                    if (s.Status != ServiceControllerStatus.StopPending)
                    {
                        s.Stop();
                        dihentikan.Add(nama);
                    }
                    s.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(30));
                    return true;
                }
                catch (InvalidOperationException) { return false; }
                catch (System.ServiceProcess.TimeoutException) { return false; }
            }
        }
    }

    class TargetRecycleBin : Target
    {
        public TargetRecycleBin()
        {
            Nama = "Recycle Bin";
            Keterangan = "Everything you have deleted, on every drive. Gone for good.";
            Lokasi = "All drives";
            Ikon = Ikon.Sampah;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHQueryRecycleBinW(string root, IntPtr info);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHEmptyRecycleBinW(IntPtr hwnd, string root, uint flags);

        public override Hasil Pindai()
        {
            // SHQUERYRBINFO: 24 byte di Windows 64-bit, 20 byte di 32-bit.
            bool x64 = IntPtr.Size == 8;
            Hasil h = new Hasil();
            IntPtr buf = Marshal.AllocHGlobal(24);
            try
            {
                for (int i = 0; i < 24; i++) Marshal.WriteByte(buf, i, 0);
                Marshal.WriteInt32(buf, x64 ? 24 : 20);
                if (SHQueryRecycleBinW(null, buf) != 0) { h.Masalah = "Recycle Bin can't be read"; return h; }
                h.Byte = Marshal.ReadInt64(buf, x64 ? 8 : 4);
                h.Jumlah = (int)Math.Min(int.MaxValue, Marshal.ReadInt64(buf, x64 ? 16 : 12));
            }
            finally { Marshal.FreeHGlobal(buf); }
            return h;
        }

        public override Hasil Bersihkan()
        {
            Hasil awal = Pindai();
            if (awal.Masalah != null || awal.Jumlah == 0) return awal;
            // 7 = tanpa konfirmasi, tanpa jendela progres, tanpa suara (konfirmasi sudah di aplikasi).
            int kode = SHEmptyRecycleBinW(IntPtr.Zero, null, 7);
            Hasil sisa = Pindai();
            Hasil h = new Hasil();
            h.Byte = Math.Max(0, awal.Byte - sisa.Byte);
            h.Jumlah = Math.Max(0, awal.Jumlah - sisa.Jumlah);
            h.Dilewati = sisa.Jumlah;
            if (kode != 0 && h.Jumlah == 0) h.Masalah = "Recycle Bin couldn't be emptied";
            return h;
        }
    }

    static class Riwayat
    {
        const string Kunci = @"Software\Refresher";
        public static DateTime? Baca()
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(Kunci))
                {
                    string s = k == null ? null : k.GetValue("TerakhirDibersihkan") as string;
                    DateTime d;
                    if (s != null && DateTime.TryParseExact(s, "s", CultureInfo.InvariantCulture, DateTimeStyles.None, out d)) return d;
                }
            }
            catch (Exception) { }
            return null;
        }
        public static void Simpan(DateTime d)
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(Kunci))
                    k.SetValue("TerakhirDibersihkan", d.ToString("s", CultureInfo.InvariantCulture));
            }
            catch (Exception) { }
        }
    }

    // ------------------------------------------------------------- tampilan
    static class Gaya
    {
        public static readonly Color Latar = Color.FromArgb(64, 76, 66);
        public static readonly Color Gelap = Color.FromArgb(38, 48, 40);
        public static readonly Color Sisi = Color.FromArgb(55, 66, 57);
        public static readonly Color Kartu = Color.FromArgb(77, 91, 79);
        public static readonly Color KartuHover = Color.FromArgb(84, 99, 86);
        public static readonly Color Kotak = Color.FromArgb(90, 105, 92);
        public static readonly Color KotakHover = Color.FromArgb(108, 125, 109);
        public static readonly Color Garis = Color.FromArgb(95, 111, 97);
        public static readonly Color Teks = Color.FromArgb(248, 250, 246);
        public static readonly Color Redup = Color.FromArgb(222, 231, 218);
        public static readonly Color Aksen = Color.FromArgb(207, 223, 190);
        public static readonly Color AksenHover = Color.FromArgb(220, 234, 206);
        public static readonly Color AksenGelap = Color.FromArgb(96, 116, 93);
        public static readonly Color Peringatan = Color.FromArgb(252, 218, 158);
        public static float Skala = 1f;
        public const TextFormatFlags Baris = TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine
            | TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter;

        public static int S(int n) { return (int)Math.Round(n * Skala); }

        public static GraphicsPath Bulat(Rectangle r, int rad) { return Bulat(r, rad, rad); }

        public static GraphicsPath Bulat(Rectangle r, int atas, int bawah)
        {
            GraphicsPath g = new GraphicsPath();
            if (atas > 0)
            {
                g.AddArc(r.X, r.Y, atas * 2, atas * 2, 180, 90);
                g.AddArc(r.Right - atas * 2, r.Y, atas * 2, atas * 2, 270, 90);
            }
            else { g.AddLine(r.X, r.Y, r.Right, r.Y); }
            if (bawah > 0)
            {
                g.AddArc(r.Right - bawah * 2, r.Bottom - bawah * 2, bawah * 2, bawah * 2, 0, 90);
                g.AddArc(r.X, r.Bottom - bawah * 2, bawah * 2, bawah * 2, 90, 90);
            }
            else { g.AddLine(r.Right, r.Bottom, r.X, r.Bottom); }
            g.CloseFigure();
            return g;
        }

        public static int Lebar(Graphics g, string s, Font f)
        {
            return TextRenderer.MeasureText(g, s, f, new Size(9999, 99), Baris).Width;
        }

        public static string Ukuran(long b)
        {
            string[] sat = { "B", "KB", "MB", "GB", "TB" };
            double v = b; int i = 0;
            while (v >= 1024 && i < sat.Length - 1) { v /= 1024; i++; }
            string f = i == 0 ? "0" : (v >= 100 ? "0" : (v >= 10 ? "0.0" : "0.00"));
            return v.ToString(f, CultureInfo.InvariantCulture) + " " + sat[i];
        }

        public static string Ribuan(int n)
        {
            return n.ToString("#,0", CultureInfo.InvariantCulture);
        }

        // Ikon garis sederhana pada kisi 24 x 24.
        public static void GambarIkon(Graphics g, Ikon ikon, Rectangle r, Color warna)
        {
            GraphicsState st = g.Save();
            g.TranslateTransform(r.X, r.Y);
            g.ScaleTransform(r.Width / 24f, r.Height / 24f);
            using (Pen p = new Pen(warna, 1.8f))
            {
                p.StartCap = p.EndCap = LineCap.Round;
                p.LineJoin = LineJoin.Round;
                switch (ikon)
                {
                    case Ikon.File:
                        g.DrawLines(p, T(14, 3, 6, 3, 6, 21, 18, 21, 18, 7, 14, 3, 14, 7, 18, 7));
                        g.DrawLine(p, 10, 12, 14, 16); g.DrawLine(p, 14, 12, 10, 16);
                        break;
                    case Ikon.Meter:
                        g.DrawArc(p, 3, 5, 18, 18, 160, 220);
                        g.DrawLine(p, 12, 14, 16, 10);
                        break;
                    case Ikon.Sampah:
                        g.DrawLine(p, 4, 7, 20, 7);
                        g.DrawLines(p, T(9, 7, 9, 4, 15, 4, 15, 7));
                        g.DrawLines(p, T(6, 7, 7, 20, 17, 20, 18, 7));
                        g.DrawLine(p, 10, 11, 10, 16); g.DrawLine(p, 14, 11, 14, 16);
                        break;
                    case Ikon.Unduh:
                        g.DrawLine(p, 12, 4, 12, 15);
                        g.DrawLines(p, T(7, 10, 12, 15, 17, 10));
                        g.DrawLines(p, T(4, 16, 4, 20, 20, 20, 20, 16));
                        break;
                    case Ikon.Gambar:
                        g.DrawRectangle(p, 4, 4, 16, 16);
                        g.DrawEllipse(p, 7.5f, 7.5f, 3, 3);
                        g.DrawLines(p, T(5, 19, 14, 11, 20, 16));
                        break;
                    case Ikon.Peringatan:
                        g.DrawPolygon(p, T(12, 4, 21, 20, 3, 20));
                        g.DrawLine(p, 12, 10, 12, 14);
                        g.DrawLine(p, 12, 17, 12, 17.1f);
                        break;
                    case Ikon.Explorer:
                        g.DrawPolygon(p, T(3, 19, 3, 5, 9, 5, 11, 8, 21, 8, 21, 19));
                        g.DrawArc(p, 9, 10.5f, 6, 6, 20, 280);
                        g.DrawLines(p, T(15, 10.3f, 15, 12.2f, 13, 12.2f));
                        break;
                    case Ikon.Web:
                        g.DrawEllipse(p, 3, 3, 18, 18);
                        g.DrawEllipse(p, 8, 3, 8, 18);
                        g.DrawLine(p, 3, 12, 21, 12);
                        break;
                    case Ikon.Program:
                        g.DrawRectangle(p, 4, 4, 6.5f, 6.5f);
                        g.DrawRectangle(p, 4, 13.5f, 6.5f, 6.5f);
                        g.DrawRectangle(p, 13.5f, 13.5f, 6.5f, 6.5f);
                        g.DrawLine(p, 14, 4.5f, 20, 10); g.DrawLine(p, 20, 4.5f, 14, 10);
                        break;
                    case Ikon.Cari:
                        g.DrawEllipse(p, 4, 4, 12, 12);
                        g.DrawLine(p, 14.5f, 14.5f, 20, 20);
                        break;
                    case Ikon.Sapu:
                        g.DrawLine(p, 20, 4, 13, 11);
                        g.DrawLines(p, T(10, 9, 15, 14));
                        g.DrawLines(p, T(10, 9, 4, 13, 11, 20, 15, 14));
                        g.DrawLine(p, 7.5f, 16.5f, 10, 14);
                        break;
                }
            }
            g.Restore(st);
        }

        static PointF[] T(params float[] v)
        {
            PointF[] h = new PointF[v.Length / 2];
            for (int i = 0; i < h.Length; i++) h[i] = new PointF(v[i * 2], v[i * 2 + 1]);
            return h;
        }

        public static void KotakIkon(Graphics g, Ikon ikon, Rectangle r, Color isi, Color warna)
        {
            using (GraphicsPath p = Bulat(r, S(8))) using (Brush b = new SolidBrush(isi)) g.FillPath(b, p);
            int pad = (int)(r.Width * .25f);
            GambarIkon(g, ikon, Rectangle.Inflate(r, -pad, -pad), warna);
        }
    }

    abstract class Interaktif : Control
    {
        protected bool hover;
        protected Interaktif()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint
                | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw
                | ControlStyles.Selectable, true);
            // Klik cepat dua kali dihitung dua klik biasa.
            SetStyle(ControlStyles.StandardDoubleClick, false);
            TabStop = true;
            Cursor = Cursors.Hand;
        }
        // Garis fokus hanya muncul kalau pengguna memakai keyboard.
        protected bool Cincin { get { return Focused && Enabled && ShowFocusCues; } }
        protected override void OnChangeUICues(UICuesEventArgs e) { Invalidate(); base.OnChangeUICues(e); }
        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
        protected override void OnMouseDown(MouseEventArgs e) { Focus(); base.OnMouseDown(e); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) { OnClick(EventArgs.Empty); e.Handled = true; }
            base.OnKeyDown(e);
        }
    }

    class BarisTarget : Interaktif
    {
        public readonly Target Target;
        public bool Dipilih, Pertama, Terakhir;
        public Hasil Pindaian;
        public event EventHandler PilihanBerubah;
        string ukuran = "", status;
        Color warnaStatus = Gaya.Redup;
        readonly Font fNama = new Font("Segoe UI Semibold", 11f);
        readonly Font fKet = new Font("Segoe UI", 9.5f);
        readonly Font fKecil = new Font("Segoe UI", 8.75f);
        readonly Font fUkuran = new Font("Segoe UI Semibold", 8.75f);

        public BarisTarget(Target t)
        {
            Target = t;
            AccessibleRole = AccessibleRole.CheckButton;
            Aksesibilitas();
        }

        // status null = tampilkan lokasi folder.
        public void Tampilkan(string uk, string st, Color warna)
        {
            ukuran = uk; status = st; warnaStatus = warna;
            Aksesibilitas();
            Invalidate();
        }

        public void Pilih(bool ya) { Dipilih = ya; Aksesibilitas(); Invalidate(); }

        void Aksesibilitas()
        {
            AccessibleName = Target.Nama + (Dipilih ? ", selected, " : ", not selected, ") + ukuran + " " + (status ?? Target.Lokasi);
        }

        protected override void OnClick(EventArgs e)
        {
            Pilih(!Dipilih);
            if (PilihanBerubah != null) PilihanBerubah(this, EventArgs.Empty);
            base.OnClick(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Gaya.Latar);
            int rad = Gaya.S(10);
            Rectangle r = new Rectangle(0, 0, Width - 1, Height - (Terakhir ? 1 : 0));
            using (GraphicsPath p = Gaya.Bulat(r, Pertama ? rad : 0, Terakhir ? rad : 0))
            using (Brush b = new SolidBrush(hover && Enabled ? Gaya.KartuHover : Gaya.Kartu)) g.FillPath(b, p);
            if (!Terakhir) using (Pen p = new Pen(Gaya.Garis)) g.DrawLine(p, 0, Height - 1, Width, Height - 1);

            int k = Gaya.S(40), kiri = Gaya.S(20);
            Gaya.KotakIkon(g, Target.Ikon, new Rectangle(kiri, (Height - k) / 2, k, k),
                Dipilih ? Gaya.AksenGelap : Gaya.Kotak, Dipilih ? Gaya.Aksen : Gaya.Redup);

            // Sakelar
            int sw = Gaya.S(42), sh = Gaya.S(24);
            Rectangle s = new Rectangle(Width - Gaya.S(22) - sw, (Height - sh) / 2, sw, sh);
            using (GraphicsPath p = Gaya.Bulat(s, sh / 2))
            using (Brush b = new SolidBrush(Dipilih ? Gaya.Aksen : Gaya.KotakHover)) g.FillPath(b, p);
            int kn = sh - Gaya.S(6);
            int kx = Dipilih ? s.Right - kn - Gaya.S(3) : s.X + Gaya.S(3);
            using (Brush b = new SolidBrush(Dipilih ? Gaya.Gelap : Gaya.Teks)) g.FillEllipse(b, kx, s.Y + Gaya.S(3), kn, kn);
            if (Cincin)
                using (GraphicsPath p = Gaya.Bulat(Rectangle.Inflate(s, Gaya.S(3), Gaya.S(3)), sh / 2 + Gaya.S(3)))
                using (Pen pn = new Pen(Gaya.Teks, Gaya.S(1))) g.DrawPath(pn, p);

            int x = kiri + k + Gaya.S(18), lebar = s.X - Gaya.S(16) - x;
            int y = (Height - Gaya.S(66)) / 2;
            TextFormatFlags el = Gaya.Baris | TextFormatFlags.EndEllipsis;
            TextRenderer.DrawText(g, Target.Nama, fNama, new Rectangle(x, y, lebar, Gaya.S(24)), Gaya.Teks, el);
            TextRenderer.DrawText(g, Target.Keterangan, fKet, new Rectangle(x, y + Gaya.S(24), lebar, Gaya.S(21)), Gaya.Redup, el);
            int y3 = y + Gaya.S(46), t3 = Gaya.S(20), x3 = x;
            if (ukuran.Length > 0)
            {
                TextRenderer.DrawText(g, ukuran, fUkuran, new Rectangle(x3, y3, lebar, t3), Gaya.Aksen, Gaya.Baris);
                x3 += Gaya.Lebar(g, ukuran, fUkuran) + Gaya.S(14);
            }
            TextRenderer.DrawText(g, status ?? Target.Lokasi, fKecil, new Rectangle(x3, y3, x + lebar - x3, t3),
                status == null ? Gaya.Redup : warnaStatus,
                Gaya.Baris | (status == null ? TextFormatFlags.PathEllipsis : TextFormatFlags.EndEllipsis));
        }
    }

    class Tombol : Interaktif
    {
        readonly bool utama;
        public Color Alas = Gaya.Kartu;
        public void Tekan() { OnClick(EventArgs.Empty); }
        public Tombol(string teks, bool utama)
        {
            this.utama = utama;
            Text = teks;
            AccessibleRole = AccessibleRole.PushButton;
            Font = new Font("Segoe UI Semibold", 9.75f);
        }
        protected override void OnTextChanged(EventArgs e) { Invalidate(); base.OnTextChanged(e); }
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Alas);
            Rectangle r = new Rectangle(1, 1, Width - 3, Height - 3);
            Color isi = utama ? (hover ? Gaya.AksenHover : Gaya.Aksen) : (hover ? Gaya.KotakHover : Gaya.Kotak);
            Color teks = utama ? Gaya.Gelap : Gaya.Teks;
            if (!Enabled) { isi = Gaya.Kotak; teks = Gaya.Redup; }
            using (GraphicsPath p = Gaya.Bulat(r, Gaya.S(8)))
            {
                using (Brush b = new SolidBrush(isi)) g.FillPath(b, p);
                if (Cincin) using (Pen pn = new Pen(Gaya.Teks, Gaya.S(1))) g.DrawPath(pn, p);
            }
            TextRenderer.DrawText(g, Text, Font, r, teks, TextFormatFlags.HorizontalCenter
                | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        }
    }

    class Kepala : Control
    {
        string baris1 = "", label = "", nilai = "";
        readonly Font fJudul = new Font("Segoe UI Semibold", 14f);
        readonly Font fTeks = new Font("Segoe UI", 9.5f);
        readonly Font fNilai = new Font("Segoe UI Semibold", 9.5f);
        public int BatasKanan;
        readonly Ikon ikon;
        readonly string judul;

        public Kepala(Ikon ikon, string judul)
        {
            this.ikon = ikon; this.judul = judul;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint
                | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }
        public void Isi(string b1, string lbl, string nl)
        {
            baris1 = b1; label = lbl; nilai = nl;
            AccessibleName = b1 + ". " + lbl + nl;
            Invalidate();
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Gaya.Latar);
            using (GraphicsPath p = Gaya.Bulat(new Rectangle(0, 0, Width - 1, Height - 1), Gaya.S(10)))
            using (Brush b = new SolidBrush(Gaya.Kartu)) g.FillPath(b, p);
            int k = Gaya.S(52), kiri = Gaya.S(20);
            Gaya.KotakIkon(g, ikon, new Rectangle(kiri, (Height - k) / 2, k, k), Gaya.AksenGelap, Gaya.Aksen);
            int x = kiri + k + Gaya.S(18), y = (Height - Gaya.S(72)) / 2, w = BatasKanan - x;
            TextFormatFlags el = Gaya.Baris | TextFormatFlags.EndEllipsis;
            TextRenderer.DrawText(g, judul, fJudul, new Rectangle(x, y, w, Gaya.S(28)), Gaya.Teks, el);
            TextRenderer.DrawText(g, baris1, fTeks, new Rectangle(x, y + Gaya.S(29), w, Gaya.S(21)), Gaya.Redup, el);
            int lw = label.Length == 0 ? 0 : Gaya.Lebar(g, label, fTeks);
            TextRenderer.DrawText(g, label, fTeks, new Rectangle(x, y + Gaya.S(51), w, Gaya.S(21)), Gaya.Redup, el);
            TextRenderer.DrawText(g, nilai, fNilai, new Rectangle(x + lw + (lw > 0 ? Gaya.S(5) : 0), y + Gaya.S(51), w - lw, Gaya.S(21)), Gaya.Aksen, el);
        }
    }

    // Pita di bawah kepala, hanya muncul kalau aplikasi berjalan tanpa izin administrator.
    class Pita : Control
    {
        public readonly Tombol Tombol = new Tombol("Run as admin", false);
        readonly Font f = new Font("Segoe UI", 9.5f);
        public Pita()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint
                | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Controls.Add(Tombol);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Gaya.Latar);
            using (GraphicsPath p = Gaya.Bulat(new Rectangle(0, 0, Width - 1, Height - 1), Gaya.S(10)))
            using (Brush b = new SolidBrush(Gaya.Kartu)) g.FillPath(b, p);
            int x = Gaya.S(20);
            TextRenderer.DrawText(g, "Some locations need administrator access.", f,
                new Rectangle(x, 0, Tombol.Left - x, Height), Gaya.Peringatan, Gaya.Baris | TextFormatFlags.EndEllipsis);
        }
    }

    // Kartu tindakan di paling bawah: bukan pembersih, jadi tidak ikut "Select all".
    class KartuExplorer : Control
    {
        public readonly Tombol Tombol = new Tombol("Restart", false);
        readonly Font fNama = new Font("Segoe UI Semibold", 11f);
        readonly Font fKet = new Font("Segoe UI", 9.5f);
        public KartuExplorer()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint
                | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Tombol.AccessibleName = "Restart File Explorer";
            Controls.Add(Tombol);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Gaya.Latar);
            using (GraphicsPath p = Gaya.Bulat(new Rectangle(0, 0, Width - 1, Height - 1), Gaya.S(10)))
            using (Brush b = new SolidBrush(Gaya.Kartu)) g.FillPath(b, p);
            int k = Gaya.S(40), kiri = Gaya.S(20), x = kiri + k + Gaya.S(18), y = (Height - Gaya.S(44)) / 2;
            Gaya.KotakIkon(g, Ikon.Explorer, new Rectangle(kiri, (Height - k) / 2, k, k), Gaya.Kotak, Gaya.Redup);
            int w = Tombol.Left - Gaya.S(12) - x;
            TextFormatFlags el = Gaya.Baris | TextFormatFlags.EndEllipsis;
            TextRenderer.DrawText(g, "Restart File Explorer", fNama, new Rectangle(x, y, w, Gaya.S(24)), Gaya.Teks, el);
            TextRenderer.DrawText(g, "Fixes a stuck taskbar or desktop. Open folder windows will close.", fKet,
                new Rectangle(x, y + Gaya.S(24), w, Gaya.S(21)), Gaya.Redup, el);
        }
    }

    static class Explorer
    {
        [DllImport("user32.dll")]
        static extern IntPtr GetShellWindow();

        // sela: dikerjakan tepat setelah Explorer mati, saat file thumbnail tidak terkunci.
        public static void MulaiUlang(ThreadStart sela)
        {
            int sesi = Process.GetCurrentProcess().SessionId;
            foreach (Process p in Process.GetProcessesByName("explorer"))
                using (p)
                    try
                    {
                        if (p.SessionId != sesi) continue;
                        p.Kill();
                        p.WaitForExit(5000);
                    }
                    catch (InvalidOperationException) { }                       // sudah berakhir
                    catch (System.ComponentModel.Win32Exception) { }            // milik pengguna lain
            sela();
            // Windows biasanya menyalakan shell lagi sendiri. Kalau tidak, kita yang menyalakan.
            for (int i = 0; i < 50; i++)
            {
                Thread.Sleep(100);
                if (GetShellWindow() != IntPtr.Zero) return;
                if (i == 20 && Process.GetProcessesByName("explorer").Length == 0) Nyalakan();
            }
            if (Process.GetProcessesByName("explorer").Length == 0) Nyalakan();
        }

        static void Nyalakan()
        {
            using (Process p = Process.Start(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"))) { }
        }
    }

    class Daftar : Panel
    {
        public Daftar() { AutoScroll = true; DoubleBuffered = true; BackColor = Gaya.Latar; }
        // Klik baris tidak menggeser daftar secara tiba-tiba kalau barisnya sudah terlihat.
        protected override Point ScrollToControl(Control c)
        {
            if (c.Top >= 0 && c.Bottom <= ClientSize.Height) return DisplayRectangle.Location;
            return base.ScrollToControl(c);
        }
    }

    // ------------------------------------------------- Uninstall a program
    // Membaca daftar yang sama dengan Control Panel > Programs and Features.
    class Aplikasi
    {
        public string Nama, Penerbit = "", Versi = "", PerintahHapus, PerintahUbah, Ikon, Kode;
        public DateTime? Tanggal;
        public long Ukuran = -1;            // byte, -1 = tidak diketahui
        public bool Msi, BolehHapus, BolehUbah, BolehPerbaiki;
        public RegistryHive Sarang;
        public RegistryView Tampilan;
        public Bitmap Gambar;
        public string Id { get { return Sarang + "|" + Tampilan + "|" + Kode; } }
        // Seperti Control Panel: satu tombol gabungan kalau programnya tidak punya perintah Change sendiri.
        public bool Gabungan { get { return !Msi && PerintahUbah == null && BolehUbah; } }
    }

    static class DaftarAplikasi
    {
        const string Kunci = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
        static extern int RegQueryInfoKeyW(IntPtr h, IntPtr a, IntPtr b, IntPtr c, IntPtr d, IntPtr e,
            IntPtr f, IntPtr g, IntPtr i, IntPtr j, IntPtr k, out long waktu);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern uint PrivateExtractIconsW(string file, int indeks, int cx, int cy, IntPtr[] ikon, IntPtr id, uint n, uint bendera);
        [DllImport("user32.dll")]
        static extern bool DestroyIcon(IntPtr h);

        static IEnumerable<KeyValuePair<RegistryHive, RegistryView>> Sumber()
        {
            if (Environment.Is64BitOperatingSystem)
            {
                yield return new KeyValuePair<RegistryHive, RegistryView>(RegistryHive.LocalMachine, RegistryView.Registry64);
                yield return new KeyValuePair<RegistryHive, RegistryView>(RegistryHive.LocalMachine, RegistryView.Registry32);
            }
            else yield return new KeyValuePair<RegistryHive, RegistryView>(RegistryHive.LocalMachine, RegistryView.Default);
            yield return new KeyValuePair<RegistryHive, RegistryView>(RegistryHive.CurrentUser, RegistryView.Default);
        }

        public static List<Aplikasi> Baca()
        {
            List<Aplikasi> hasil = new List<Aplikasi>();
            foreach (KeyValuePair<RegistryHive, RegistryView> s in Sumber())
                using (RegistryKey dasar = RegistryKey.OpenBaseKey(s.Key, s.Value))
                using (RegistryKey k = dasar.OpenSubKey(Kunci))
                {
                    if (k == null) continue;
                    foreach (string nama in k.GetSubKeyNames())
                        try
                        {
                            using (RegistryKey r = k.OpenSubKey(nama))
                            {
                                Aplikasi a = r == null ? null : Satu(r, nama);
                                if (a == null) continue;
                                a.Sarang = s.Key; a.Tampilan = s.Value; a.Kode = nama;
                                hasil.Add(a);
                            }
                        }
                        catch (System.Security.SecurityException) { }
                        catch (UnauthorizedAccessException) { }
                        catch (IOException) { }
                }
            return hasil;
        }

        // Dipakai untuk tahu kapan daftar perlu dibaca ulang.
        public static string Sidik()
        {
            StringBuilder sb = new StringBuilder();
            foreach (KeyValuePair<RegistryHive, RegistryView> s in Sumber())
                try
                {
                    using (RegistryKey dasar = RegistryKey.OpenBaseKey(s.Key, s.Value))
                    using (RegistryKey k = dasar.OpenSubKey(Kunci))
                        if (k != null) foreach (string n in k.GetSubKeyNames()) sb.Append(n).Append('\n');
                    sb.Append('|');
                }
                catch (Exception) { }
            return sb.ToString();
        }

        static string Teks(RegistryKey r, string n)
        {
            object o = r.GetValue(n);
            string s = o as string;
            return s == null ? "" : s.Trim();
        }

        static long Angka(RegistryKey r, string n)
        {
            object o = r.GetValue(n);
            if (o is int) return (uint)(int)o;
            if (o is long) return (long)o;
            long v;
            return long.TryParse(o as string, NumberStyles.Integer, CultureInfo.InvariantCulture, out v) ? v : 0;
        }

        static Aplikasi Satu(RegistryKey r, string kode)
        {
            Aplikasi a = new Aplikasi();
            a.Nama = Teks(r, "DisplayName");
            if (a.Nama.Length == 0 || Angka(r, "SystemComponent") == 1) return null;
            // Update dan hotfix punya halaman sendiri di Control Panel.
            if (Teks(r, "ParentKeyName").Length > 0 || Teks(r, "ParentDisplayName").Length > 0) return null;
            string rilis = Teks(r, "ReleaseType");
            if (rilis == "Security Update" || rilis == "Update Rollup" || rilis == "Hotfix" || rilis == "Update") return null;

            Guid g;
            a.Msi = Angka(r, "WindowsInstaller") == 1 && Guid.TryParse(kode, out g);
            string hapus = Teks(r, "UninstallString"), ubah = Teks(r, "ModifyPath");
            if (!a.Msi && hapus.Length == 0) return null;
            a.PerintahHapus = a.Msi ? "msiexec.exe /X" + kode : hapus;
            a.PerintahUbah = a.Msi ? "msiexec.exe /I" + kode : (ubah.Length > 0 ? ubah : null);
            a.BolehHapus = Angka(r, "NoRemove") != 1;
            a.BolehUbah = Angka(r, "NoModify") != 1;
            a.BolehPerbaiki = a.Msi && Angka(r, "NoRepair") != 1;

            a.Penerbit = Teks(r, "Publisher");
            a.Versi = Teks(r, "DisplayVersion");
            a.Ikon = Teks(r, "DisplayIcon");
            long kb = Angka(r, "EstimatedSize");
            if (kb > 0) a.Ukuran = kb * 1024;
            DateTime d;
            if (DateTime.TryParseExact(Teks(r, "InstallDate"), "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out d)) a.Tanggal = d;
            else a.Tanggal = WaktuTulis(r);
            return a;
        }

        static DateTime? WaktuTulis(RegistryKey r)
        {
            try
            {
                long t;
                IntPtr n = IntPtr.Zero;
                if (RegQueryInfoKeyW(r.Handle.DangerousGetHandle(), n, n, n, n, n, n, n, n, n, n, out t) == 0 && t > 0)
                    return DateTime.FromFileTime(t).Date;
            }
            catch (Exception) { }
            return null;
        }

        // Aplikasi MSI menyimpan ikonnya dengan kode produk yang dibalik per bagian.
        static string IkonMsi(string kode)
        {
            string s = kode.Replace("{", "").Replace("}", "").Replace("-", "");
            if (s.Length != 32) return "";
            int[] bagian = { 8, 4, 4, 2, 2, 2, 2, 2, 2, 2, 2 };
            StringBuilder sb = new StringBuilder();
            int p = 0;
            foreach (int n in bagian)
            {
                for (int i = n - 1; i >= 0; i--) sb.Append(s[p + i]);
                p += n;
            }
            using (RegistryKey k = Registry.ClassesRoot.OpenSubKey(@"Installer\Products\" + sb.ToString().ToUpperInvariant()))
                return k == null ? "" : Teks(k, "ProductIcon");
        }

        public static Bitmap AmbilIkon(Aplikasi a, int ukuran)
        {
            try
            {
                string s = a.Ikon.Length > 0 ? a.Ikon : (a.Msi ? IkonMsi(a.Kode) : "");
                s = Environment.ExpandEnvironmentVariables(s).Replace("\"", "").Trim();
                int indeks = 0, koma = s.LastIndexOf(',');
                int v;
                if (koma > 0 && int.TryParse(s.Substring(koma + 1).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out v))
                {
                    indeks = v;
                    s = s.Substring(0, koma).Trim();
                }
                // Alamat jaringan dilewati supaya daftar tidak macet menunggu server.
                if (s.Length == 0 || s.StartsWith(@"\\", StringComparison.Ordinal) || !File.Exists(s)) return null;
                IntPtr[] h = new IntPtr[1];
                uint n = PrivateExtractIconsW(s, indeks, ukuran, ukuran, h, IntPtr.Zero, 1, 0);
                if (n == 0 || n == uint.MaxValue || h[0] == IntPtr.Zero) return null;
                try { using (Icon i = Icon.FromHandle(h[0])) return i.ToBitmap(); }
                finally { DestroyIcon(h[0]); }
            }
            catch (Exception) { return null; }
        }

        // Hanya menghapus catatan di daftar, untuk program yang filenya memang sudah tidak ada.
        public static void HapusCatatan(Aplikasi a)
        {
            if (string.IsNullOrEmpty(a.Kode) || a.Kode.IndexOf('\\') >= 0) return;
            using (RegistryKey dasar = RegistryKey.OpenBaseKey(a.Sarang, a.Tampilan))
            using (RegistryKey k = dasar.OpenSubKey(Kunci, true))
                if (k != null) k.DeleteSubKeyTree(a.Kode, false);
        }
    }

    static class Peluncur
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct StartupInfo
        {
            public int cb; public string cadangan, desktop, judul;
            public int x, y, cx, cy, kx, ky, isi, bendera;
            public short tampil, cb2;
            public IntPtr p2, masuk, keluar, galat;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct ProcessInfo { public IntPtr proses, utas; public int pid, tid; }

        [DllImport("user32.dll")] static extern IntPtr GetShellWindow();
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out int pid);
        [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint akses, bool warisi, int pid);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        [DllImport("advapi32.dll")] static extern bool OpenProcessToken(IntPtr p, uint akses, out IntPtr token);
        [DllImport("advapi32.dll")] static extern bool DuplicateTokenEx(IntPtr t, uint akses, IntPtr attr, int tingkat, int jenis, out IntPtr baru);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
        static extern bool CreateProcessWithTokenW(IntPtr token, int logon, string app, StringBuilder perintah,
            int bendera, IntPtr env, string dir, ref StartupInfo si, out ProcessInfo pi);

        // "C:\Program Files\X\unins.exe" /arg, atau tanpa tanda kutip: dicari potongan yang benar-benar ada filenya.
        public static void Urai(string c, out string exe, out string arg)
        {
            c = Environment.ExpandEnvironmentVariables(c).Trim();
            if (c.StartsWith("\"", StringComparison.Ordinal))
            {
                int t = c.IndexOf('"', 1);
                if (t > 0) { exe = c.Substring(1, t - 1).Trim(); arg = c.Substring(t + 1).Trim(); return; }
                c = c.Substring(1);
            }
            exe = c; arg = "";
            if (File.Exists(c)) return;
            for (int i = c.IndexOf(' '); i > 0; i = c.IndexOf(' ', i + 1))
            {
                string p = c.Substring(0, i);
                if (File.Exists(p) || (Path.IsPathRooted(p) && File.Exists(p + ".exe"))) { exe = p; arg = c.Substring(i + 1).Trim(); return; }
            }
            int e = c.IndexOf(".exe ", StringComparison.OrdinalIgnoreCase);
            if (e > 0) { exe = c.Substring(0, e + 4); arg = c.Substring(e + 5).Trim(); return; }
            if (Path.IsPathRooted(c)) return;
            int s = c.IndexOf(' ');
            if (s > 0) { exe = c.Substring(0, s); arg = c.Substring(s + 1).Trim(); }
        }

        // Kalau Refresher berjalan sebagai admin, uninstaller tetap dijalankan dengan hak pengguna biasa,
        // sama seperti dari Control Panel. Yang butuh admin akan memintanya sendiri.
        public static Process Jalankan(string exe, string arg)
        {
            if (TargetFolder.Admin())
            {
                Process p = SebagaiPengguna(exe, arg);
                if (p != null) return p;
            }
            ProcessStartInfo i = new ProcessStartInfo(exe, arg);
            i.UseShellExecute = true;
            if (Path.IsPathRooted(exe)) i.WorkingDirectory = Path.GetDirectoryName(exe);
            return Process.Start(i);
        }

        static Process SebagaiPengguna(string exe, string arg)
        {
            IntPtr proses = IntPtr.Zero, token = IntPtr.Zero, baru = IntPtr.Zero;
            try
            {
                int pid;
                IntPtr shell = GetShellWindow();
                if (shell == IntPtr.Zero || GetWindowThreadProcessId(shell, out pid) == 0) return null;
                proses = OpenProcess(0x400, false, pid);
                if (proses == IntPtr.Zero || !OpenProcessToken(proses, 2, out token)) return null;
                if (!DuplicateTokenEx(token, 0x18B, IntPtr.Zero, 2, 1, out baru)) return null;
                StartupInfo si = new StartupInfo();
                si.cb = Marshal.SizeOf(typeof(StartupInfo));
                ProcessInfo pi;
                string dir = Path.IsPathRooted(exe) ? Path.GetDirectoryName(exe) : null;
                if (!CreateProcessWithTokenW(baru, 0, null, new StringBuilder("\"" + exe + "\" " + arg), 0, IntPtr.Zero, dir, ref si, out pi)) return null;
                Process p = null;
                try { p = Process.GetProcessById(pi.pid); IntPtr h = p.Handle; }
                catch (Exception) { p = Process.GetCurrentProcess(); }      // sudah selesai lebih dulu
                CloseHandle(pi.utas); CloseHandle(pi.proses);
                return p;
            }
            catch (EntryPointNotFoundException) { return null; }
            finally
            {
                if (baru != IntPtr.Zero) CloseHandle(baru);
                if (token != IntPtr.Zero) CloseHandle(token);
                if (proses != IntPtr.Zero) CloseHandle(proses);
            }
        }
    }

    class Tabel : ListView
    {
        public int KolomUrut; public bool Turun;
        readonly Font fKepala = new Font("Segoe UI Semibold", 9f);
        public Tabel()
        {
            DoubleBuffered = true;
            View = View.Details; FullRowSelect = true; MultiSelect = false; HideSelection = false;
            OwnerDraw = true; BorderStyle = BorderStyle.None;
            BackColor = Gaya.Kartu; ForeColor = Gaya.Teks;
            Font = new Font("Segoe UI", 9.5f);
            // Tinggi baris ListView mengikuti ukuran gambar.
            SmallImageList = new ImageList();
            SmallImageList.ImageSize = new Size(1, Gaya.S(36));
        }

        [DllImport("user32.dll")]
        static extern IntPtr SendMessageW(IntPtr h, int pesan, IntPtr w, IntPtr l);
        [DllImport("user32.dll")]
        static extern bool InvalidateRect(IntPtr h, IntPtr r, bool hapus);

        // Judul kolom adalah jendela sendiri, jadi harus digambar ulang terpisah. 0x101F = LVM_GETHEADER.
        public void SegarkanJudul()
        {
            if (IsHandleCreated) InvalidateRect(SendMessageW(Handle, 0x101F, IntPtr.Zero, IntPtr.Zero), IntPtr.Zero, true);
        }

        protected override void OnDrawColumnHeader(DrawListViewColumnHeaderEventArgs e)
        {
            Rectangle r = e.Bounds;
            using (Brush b = new SolidBrush(Gaya.Kotak)) e.Graphics.FillRectangle(b, r);
            using (Pen p = new Pen(Gaya.KotakHover)) e.Graphics.DrawLine(p, r.Right - 1, r.Y + Gaya.S(4), r.Right - 1, r.Bottom - Gaya.S(5));
            bool kanan = e.Header.TextAlign == HorizontalAlignment.Right, urut = e.ColumnIndex == KolomUrut;
            int pad = Gaya.S(10), panah = urut ? Gaya.S(16) : 0;
            Rectangle t = new Rectangle(r.X + pad, r.Y, Math.Max(0, r.Width - 2 * pad - panah), r.Height);
            TextRenderer.DrawText(e.Graphics, e.Header.Text, fKepala, t, urut ? Gaya.Teks : Gaya.Redup,
                Gaya.Baris | TextFormatFlags.EndEllipsis | (kanan ? TextFormatFlags.Right : TextFormatFlags.Left));
            if (!urut) return;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            float x = r.Right - pad - Gaya.S(5), y = r.Y + r.Height / 2f, u = Gaya.S(4), a = Turun ? 1 : -1;
            using (Pen p = new Pen(Gaya.Aksen, 1.6f * Gaya.Skala))
                e.Graphics.DrawLines(p, new PointF[] { new PointF(x - u, y - a * u / 2), new PointF(x, y + a * u / 2), new PointF(x + u, y - a * u / 2) });
        }

        protected override void OnDrawItem(DrawListViewItemEventArgs e) { }

        protected override void OnDrawSubItem(DrawListViewSubItemEventArgs e)
        {
            Graphics g = e.Graphics;
            Rectangle r = e.Bounds;
            if (e.ColumnIndex == 0) r.Width = Columns[0].Width;
            bool pilih = e.Item.Selected;
            using (Brush b = new SolidBrush(pilih ? Gaya.AksenGelap : Gaya.Kartu)) g.FillRectangle(b, r);
            using (Pen p = new Pen(Gaya.Garis)) g.DrawLine(p, r.X, r.Bottom - 1, r.Right, r.Bottom - 1);
            int pad = Gaya.S(10), x = r.X + pad;
            if (e.ColumnIndex == 0)
            {
                int k = Gaya.S(24);
                Rectangle ik = new Rectangle(x, r.Y + (r.Height - k) / 2, k, k);
                Bitmap gb = ((Aplikasi)e.Item.Tag).Gambar;
                if (gb != null)
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.DrawImage(gb, ik);
                }
                else Gaya.GambarIkon(g, Ikon.Program, Rectangle.Inflate(ik, -Gaya.S(2), -Gaya.S(2)), Gaya.Redup);
                x += k + Gaya.S(10);
            }
            TextRenderer.DrawText(g, e.SubItem.Text, Font, new Rectangle(x, r.Y, Math.Max(0, r.Right - pad - x), r.Height),
                e.ColumnIndex == 0 || pilih ? Gaya.Teks : Gaya.Redup, Gaya.Baris | TextFormatFlags.EndEllipsis
                | (Columns[e.ColumnIndex].TextAlign == HorizontalAlignment.Right ? TextFormatFlags.Right : TextFormatFlags.Left));
        }
    }

    // Kotak cari dengan bentuk yang sama seperti tombol.
    class KotakCari : Control
    {
        public readonly TextBox Isi = new TextBox();
        readonly Font f = new Font("Segoe UI", 10f);
        public KotakCari()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint
                | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Cursor = Cursors.IBeam;
            Isi.BorderStyle = BorderStyle.None;
            Isi.BackColor = Gaya.Kotak; Isi.ForeColor = Gaya.Teks; Isi.Font = f;
            Isi.AccessibleName = "Search programs";
            Isi.Visible = false;
            Isi.TextChanged += delegate { Invalidate(); };
            Isi.GotFocus += delegate { Invalidate(); };
            Isi.LostFocus += delegate { Atur(); };
            Isi.KeyDown += delegate(object o, KeyEventArgs e)
            { if (e.KeyCode == Keys.Escape) { Isi.Text = ""; e.Handled = e.SuppressKeyPress = true; } };
            Controls.Add(Isi);
            SetStyle(ControlStyles.Selectable, true);
            TabStop = true;
        }
        void Atur() { Isi.Visible = Isi.TextLength > 0 || Isi.Focused; Invalidate(); }
        public void Mulai() { Isi.Visible = true; Isi.Focus(); Isi.SelectAll(); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Mulai(); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); Mulai(); }
        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            Isi.SetBounds(Gaya.S(38), (Height - Isi.PreferredHeight) / 2, Math.Max(10, Width - Gaya.S(50)), Isi.PreferredHeight);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Gaya.Latar);
            using (GraphicsPath p = Gaya.Bulat(new Rectangle(1, 1, Width - 3, Height - 3), Gaya.S(8)))
            {
                using (Brush b = new SolidBrush(Gaya.Kotak)) g.FillPath(b, p);
                if (Isi.Focused) using (Pen pn = new Pen(Gaya.Aksen, Gaya.S(1))) g.DrawPath(pn, p);
            }
            int k = Gaya.S(18);
            Gaya.GambarIkon(g, Ikon.Cari, new Rectangle(Gaya.S(12), (Height - k) / 2, k, k), Gaya.Redup);
            if (!Isi.Visible)
                TextRenderer.DrawText(g, "Search programs", f, new Rectangle(Gaya.S(39), 0, Width - Gaya.S(50), Height), Gaya.Redup, Gaya.Baris);
        }
    }

    class WarnaMenu : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground { get { return Gaya.Kotak; } }
        public override Color ImageMarginGradientBegin { get { return Gaya.Kotak; } }
        public override Color ImageMarginGradientMiddle { get { return Gaya.Kotak; } }
        public override Color ImageMarginGradientEnd { get { return Gaya.Kotak; } }
        public override Color MenuBorder { get { return Gaya.Garis; } }
        public override Color MenuItemBorder { get { return Gaya.KotakHover; } }
        public override Color MenuItemSelected { get { return Gaya.KotakHover; } }
        public override Color MenuItemSelectedGradientBegin { get { return Gaya.KotakHover; } }
        public override Color MenuItemSelectedGradientEnd { get { return Gaya.KotakHover; } }
    }

    class HalamanProgram : Panel
    {
        readonly Kepala kepala = new Kepala(Ikon.Program, "Uninstall a program");
        readonly Tombol hapus = new Tombol("Uninstall", true), ubah = new Tombol("Change", false), perbaiki = new Tombol("Repair", false);
        readonly Tombol update = new Tombol("Installed updates", false), fitur = new Tombol("Windows features", false);
        readonly KotakCari cari = new KotakCari();
        public readonly Tabel Tabel = new Tabel();
        readonly ContextMenuStrip menu = new ContextMenuStrip();
        readonly System.Windows.Forms.Timer jam = new System.Windows.Forms.Timer();
        List<Aplikasi> semua = new List<Aplikasi>();
        string sidik;
        bool memuat, muatLagi, berjalan;
        int putaran;

        public HalamanProgram()
        {
            BackColor = Gaya.Latar;
            kepala.Controls.Add(hapus); kepala.Controls.Add(ubah); kepala.Controls.Add(perbaiki);
            update.Alas = fitur.Alas = Gaya.Latar;
            Controls.Add(kepala); Controls.Add(cari); Controls.Add(update); Controls.Add(fitur); Controls.Add(Tabel);
            foreach (string s in new string[] { "Name", "Publisher", "Installed On", "Size", "Version" }) Tabel.Columns.Add(s);
            Tabel.Columns[3].TextAlign = HorizontalAlignment.Right;
            Tabel.AccessibleName = "Installed programs";

            Tabel.SelectedIndexChanged += delegate { AturTombol(); };
            Tabel.ItemActivate += delegate { if (hapus.Enabled) Hapus(); };
            Tabel.ColumnClick += delegate(object o, ColumnClickEventArgs e)
            {
                Tabel.Turun = e.Column == Tabel.KolomUrut && !Tabel.Turun;
                Tabel.KolomUrut = e.Column;
                Susun();
                Tabel.SegarkanJudul();
            };
            cari.Isi.TextChanged += delegate { Susun(); };
            hapus.Click += delegate { Hapus(); };
            ubah.Click += delegate { Aplikasi a = Terpilih(); if (a != null) Jalan(a, a.PerintahUbah); };
            perbaiki.Click += delegate { Aplikasi a = Terpilih(); if (a != null) Jalan(a, "msiexec.exe /f" + a.Kode); };
            update.Click += delegate { Buka("explorer.exe", "shell:AppUpdatesFolder"); };
            fitur.Click += delegate { Buka("optionalfeatures.exe", ""); };

            menu.Renderer = new ToolStripProfessionalRenderer(new WarnaMenu());
            menu.ShowImageMargin = false;
            menu.Opening += delegate(object o, System.ComponentModel.CancelEventArgs e)
            {
                menu.Items.Clear();
                foreach (Tombol t in new Tombol[] { hapus, ubah, perbaiki })
                {
                    if (!t.Enabled) continue;
                    Tombol x = t;
                    ToolStripItem i = menu.Items.Add(t.Text);
                    i.ForeColor = Gaya.Teks;
                    i.Click += delegate { x.Tekan(); };
                }
                e.Cancel = menu.Items.Count == 0;
            };
            Tabel.ContextMenuStrip = menu;

            // Daftar ikut berubah kalau ada program yang dipasang atau dihapus.
            jam.Interval = 2000;
            jam.Tick += delegate { if (Visible && !memuat && sidik != null && DaftarAplikasi.Sidik() != sidik) Muat(); };
            AturTombol();
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            jam.Enabled = Visible;
            if (Visible && sidik == null) Muat();
        }

        public void Cari() { cari.Mulai(); }

        public void Muat()
        {
            if (memuat) { muatLagi = true; return; }
            memuat = true;
            if (semua.Count == 0) kepala.Isi("Pick a program, then choose what to do with it.", "", "Loading…");
            int ini = ++putaran, px = Gaya.S(24);
            Thread t = new Thread(delegate()
            {
                string s = DaftarAplikasi.Sidik();
                List<Aplikasi> l;
                try { l = DaftarAplikasi.Baca(); }
                catch (Exception e) { Program.Catat("gagal membaca daftar program: " + e); l = new List<Aplikasi>(); }
                KeUi(delegate { semua = l; sidik = s; memuat = false; Susun(); if (muatLagi) { muatLagi = false; Muat(); } });
                int n = 0;
                foreach (Aplikasi a in l)
                {
                    if (ini != putaran) return;
                    a.Gambar = DaftarAplikasi.AmbilIkon(a, px);
                    if (++n % 25 == 0) KeUi(Tabel.Invalidate);
                }
                KeUi(Tabel.Invalidate);
            });
            t.SetApartmentState(ApartmentState.STA);
            t.IsBackground = true;
            t.Start();
        }

        void KeUi(MethodInvoker aksi)
        {
            try { if (IsHandleCreated) Invoke(aksi); } catch (InvalidOperationException) { }
        }

        Aplikasi Terpilih() { return Tabel.SelectedItems.Count == 0 ? null : (Aplikasi)Tabel.SelectedItems[0].Tag; }

        void AturTombol()
        {
            Aplikasi a = Terpilih();
            // Fokus kembali ke daftar, tidak lompat ke kontrol lain saat tombolnya mati.
            if (a == null && (hapus.Focused || ubah.Focused || perbaiki.Focused)) Tabel.Focus();
            hapus.Text = a != null && a.Gabungan ? "Uninstall/Change" : "Uninstall";
            hapus.Enabled = a != null && (a.BolehHapus || a.Gabungan);
            ubah.Enabled = a != null && a.BolehUbah && a.PerintahUbah != null;
            perbaiki.Enabled = a != null && a.BolehPerbaiki;
        }

        // Urutan yang sama dengan File Explorer: angka di dalam nama dihitung sebagai angka.
        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
        static extern int StrCmpLogicalW(string a, string b);

        int Banding(Aplikasi a, Aplikasi b)
        {
            int c = 0;
            switch (Tabel.KolomUrut)
            {
                case 1: c = StrCmpLogicalW(a.Penerbit, b.Penerbit); break;
                case 2: c = Nullable.Compare(a.Tanggal, b.Tanggal); break;
                case 3: c = a.Ukuran.CompareTo(b.Ukuran); break;
                case 4: c = StrCmpLogicalW(a.Versi, b.Versi); break;
            }
            if (c == 0 && Tabel.KolomUrut != 0) return StrCmpLogicalW(a.Nama, b.Nama);
            if (Tabel.KolomUrut == 0) c = StrCmpLogicalW(a.Nama, b.Nama);
            return Tabel.Turun ? -c : c;
        }

        // Menyaring, mengurutkan, dan menampilkan ulang tanpa kehilangan pilihan.
        void Susun()
        {
            string kata = cari.Isi.Text.Trim(), id = Terpilih() == null ? null : Terpilih().Id;
            List<Aplikasi> l = new List<Aplikasi>();
            long total = 0;
            foreach (Aplikasi a in semua)
                if (kata.Length == 0 || a.Nama.IndexOf(kata, StringComparison.CurrentCultureIgnoreCase) >= 0
                    || a.Penerbit.IndexOf(kata, StringComparison.CurrentCultureIgnoreCase) >= 0)
                {
                    l.Add(a);
                    if (a.Ukuran > 0) total += a.Ukuran;
                }
            l.Sort(Banding);
            Tabel.BeginUpdate();
            Tabel.Items.Clear();
            ListViewItem pilih = null;
            List<ListViewItem> isi = new List<ListViewItem>();
            foreach (Aplikasi a in l)
            {
                ListViewItem i = new ListViewItem(new string[] { a.Nama, a.Penerbit,
                    a.Tanggal == null ? "" : a.Tanggal.Value.ToString("d MMM yyyy", CultureInfo.InvariantCulture),
                    a.Ukuran < 0 ? "" : Gaya.Ukuran(a.Ukuran), a.Versi });
                i.Tag = a;
                if (a.Id == id) pilih = i;
                isi.Add(i);
            }
            Tabel.Items.AddRange(isi.ToArray());
            if (pilih != null) { pilih.Selected = true; pilih.Focused = true; pilih.EnsureVisible(); }
            Tabel.EndUpdate();
            AturTombol();
            AturKolom();
            kepala.Isi("Pick a program, then choose what to do with it.", kata.Length == 0 ? "Installed:" : "Found:",
                Gaya.Ribuan(l.Count) + (l.Count == 1 ? " program" : " programs") + (total > 0 ? ", " + Gaya.Ukuran(total) : ""));
        }

        void AturKolom()
        {
            if (Tabel.Columns.Count < 5) return;
            bool gulir = Tabel.Items.Count * Gaya.S(36) + Gaya.S(30) > Tabel.Height;
            int w = Tabel.Width - (gulir ? SystemInformation.VerticalScrollBarWidth : 0);
            int tgl = Gaya.S(108), uk = Gaya.S(88), ver = Gaya.S(124), sisa = Math.Max(Gaya.S(280), w - tgl - uk - ver);
            int nama = sisa * 60 / 100;
            int[] l = { nama, sisa - nama, tgl, uk, ver };
            for (int i = 0; i < 5; i++) if (Tabel.Columns[i].Width != l[i]) Tabel.Columns[i].Width = l[i];
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            int m = Gaya.S(16), w = Width - 2 * m, bh = Gaya.S(40);
            if (w < Gaya.S(200) || Height < Gaya.S(200)) return;
            kepala.SetBounds(m, m, w, Gaya.S(104));
            int x = w - Gaya.S(20), by = (kepala.Height - bh) / 2;
            Tombol[] urut = { hapus, ubah, perbaiki };
            int[] lebar = { Gaya.S(140), Gaya.S(92), Gaya.S(92) };
            for (int i = 0; i < 3; i++) { x -= lebar[i]; urut[i].SetBounds(x, by, lebar[i], bh); x -= Gaya.S(8); }
            kepala.BatasKanan = x - Gaya.S(6);
            int y = kepala.Bottom + Gaya.S(14);
            fitur.SetBounds(m + w - Gaya.S(144), y, Gaya.S(144), bh);
            update.SetBounds(fitur.Left - Gaya.S(8) - Gaya.S(140), y, Gaya.S(140), bh);
            cari.SetBounds(m, y, Math.Max(Gaya.S(120), update.Left - Gaya.S(12) - m), bh);
            y += bh + Gaya.S(14);
            Tabel.SetBounds(m, y, w, Math.Max(Gaya.S(80), Height - y - m));
            AturKolom();
        }

        void Buka(string exe, string arg)
        {
            try { using (Process p = Process.Start(new ProcessStartInfo(exe, arg))) { } }
            catch (Exception e) { Pesan("Couldn't open it:\n" + e.Message, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }

        DialogResult Pesan(string s, MessageBoxButtons t, MessageBoxIcon i)
        { return MessageBox.Show(FindForm(), s, "Refresher", t, i); }

        void Hapus() { Aplikasi a = Terpilih(); if (a != null) Jalan(a, a.PerintahHapus); }

        void Jalan(Aplikasi a, string perintah)
        {
            if (berjalan)
            {
                Pesan("Another program is still being uninstalled or changed. Finish that one first.", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            string exe, arg;
            Peluncur.Urai(perintah, out exe, out arg);
            Process p;
            try
            {
                if (Path.IsPathRooted(exe) && !File.Exists(exe)) throw new FileNotFoundException();
                p = Peluncur.Jalankan(exe, arg);
            }
            catch (System.ComponentModel.Win32Exception e)
            {
                if (e.NativeErrorCode == 1223) return;          // pengguna memilih No di UAC
                if (e.NativeErrorCode == 2 || e.NativeErrorCode == 3) SudahHilang(a);
                else Pesan("Couldn't start the uninstaller for " + a.Nama + ":\n" + e.Message, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            catch (FileNotFoundException) { SudahHilang(a); return; }
            if (p == null) return;
            if (p.Id == Process.GetCurrentProcess().Id) { Muat(); return; }
            berjalan = true;
            Thread t = new Thread(delegate()
            {
                try { using (p) p.WaitForExit(); } catch (Exception) { }
                KeUi(delegate { berjalan = false; Muat(); });
            });
            t.IsBackground = true;
            t.Start();
        }

        void SudahHilang(Aplikasi a)
        {
            if (Pesan("The uninstaller for " + a.Nama + " can't be found. The program may already be removed.\n\nRemove "
                + a.Nama + " from this list?", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            try { DaftarAplikasi.HapusCatatan(a); }
            catch (Exception e)
            {
                if (!(e is UnauthorizedAccessException || e is System.Security.SecurityException)) throw;
                Pesan("This needs administrator access. Go to Cleaner, click Run as admin, then try again.", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            Muat();
        }
    }

    // Pengatur transparansi jendela, 0 sampai 40 persen.
    class Penggeser : Interaktif
    {
        const string Kunci = @"Software\Refresher";
        const int Maks = 40;
        public int Nilai;
        public event EventHandler Berubah;
        readonly Font f = new Font("Segoe UI", 9f);

        public Penggeser()
        {
            AccessibleRole = AccessibleRole.Slider;
            Nilai = 10;
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(Kunci))
                {
                    object o = k == null ? null : k.GetValue("Transparency");
                    if (o is int) Nilai = Math.Max(0, Math.Min(Maks, (int)o));
                }
            }
            catch (Exception) { }
            AccessibleName = "Transparency " + Nilai + "%";
        }

        void Setel(int n)
        {
            n = Math.Max(0, Math.Min(Maks, n));
            if (n == Nilai) return;
            Nilai = n;
            AccessibleName = "Transparency " + n + "%";
            Invalidate();
            if (Berubah != null) Berubah(this, EventArgs.Empty);
        }

        void Simpan()
        {
            try { using (RegistryKey k = Registry.CurrentUser.CreateSubKey(Kunci)) k.SetValue("Transparency", Nilai); }
            catch (Exception) { }
        }

        int Kiri { get { return Gaya.S(12); } }
        int Panjang { get { return Math.Max(1, Width - Gaya.S(24)); } }
        void Dari(int x) { Setel((int)Math.Round((x - Kiri) * (double)Maks / Panjang)); }

        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); if (e.Button == MouseButtons.Left) Dari(e.X); }
        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); if (e.Button == MouseButtons.Left) Dari(e.X); }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); Simpan(); }
        protected override bool IsInputKey(Keys k) { return k == Keys.Left || k == Keys.Right || base.IsInputKey(k); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Left || e.KeyCode == Keys.Right)
            {
                Setel(Nilai + (e.KeyCode == Keys.Right ? 2 : -2));
                Simpan();
                e.Handled = true;
            }
            base.OnKeyDown(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Gaya.Sisi);
            Rectangle t = new Rectangle(Kiri, 0, Panjang, Gaya.S(24));
            TextRenderer.DrawText(g, "Transparency", f, t, Gaya.Redup, Gaya.Baris);
            TextRenderer.DrawText(g, Nilai + "%", f, t, Gaya.Teks, Gaya.Baris | TextFormatFlags.Right);
            int h = Gaya.S(4), y = Gaya.S(36), d = Gaya.S(14), x = Kiri + Panjang * Nilai / Maks;
            using (GraphicsPath p = Gaya.Bulat(new Rectangle(Kiri, y - h / 2, Panjang, h), h / 2))
            using (Brush b = new SolidBrush(Gaya.KotakHover)) g.FillPath(b, p);
            if (x - Kiri > h)
                using (GraphicsPath p = Gaya.Bulat(new Rectangle(Kiri, y - h / 2, x - Kiri, h), h / 2))
                using (Brush b = new SolidBrush(Gaya.Aksen)) g.FillPath(b, p);
            using (Brush b = new SolidBrush(hover ? Gaya.AksenHover : Gaya.Aksen)) g.FillEllipse(b, x - d / 2, y - d / 2, d, d);
            if (Cincin) using (Pen pn = new Pen(Gaya.Teks, Gaya.S(1))) g.DrawEllipse(pn, x - d / 2 - Gaya.S(3), y - d / 2 - Gaya.S(3), d + Gaya.S(6), d + Gaya.S(6));
        }
    }

    // ------------------------------------------------------------- menu kiri
    class ItemMenu : Interaktif
    {
        readonly Ikon ikon;
        bool aktif;
        public ItemMenu(Ikon ikon, string teks)
        {
            this.ikon = ikon; Text = teks;
            Font = new Font("Segoe UI Semibold", 9.75f);
            AccessibleRole = AccessibleRole.PageTab;
        }
        public bool Aktif
        {
            get { return aktif; }
            set { aktif = value; AccessibleName = Text + (value ? ", current page" : ""); Invalidate(); }
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Gaya.Sisi);
            Rectangle r = new Rectangle(1, 1, Width - 3, Height - 3);
            using (GraphicsPath p = Gaya.Bulat(r, Gaya.S(8)))
            {
                if (aktif || hover) using (Brush b = new SolidBrush(aktif ? Gaya.AksenGelap : Gaya.Kotak)) g.FillPath(b, p);
                if (Cincin) using (Pen pn = new Pen(Gaya.Teks, Gaya.S(1))) g.DrawPath(pn, p);
            }
            int k = Gaya.S(20);
            Gaya.GambarIkon(g, ikon, new Rectangle(Gaya.S(12), (Height - k) / 2, k, k), aktif ? Gaya.Aksen : Gaya.Redup);
            TextRenderer.DrawText(g, Text, Font, new Rectangle(Gaya.S(42), 0, Width - Gaya.S(46), Height),
                aktif ? Gaya.Teks : Gaya.Redup, Gaya.Baris | TextFormatFlags.EndEllipsis);
        }
    }

    class Jendela : Form
    {
        readonly List<BarisTarget> baris = new List<BarisTarget>();
        readonly Kepala kepala = new Kepala(Ikon.Sapu, "Ready for a refresh");
        readonly Daftar daftar = new Daftar();
        readonly KartuExplorer kartu = new KartuExplorer();
        readonly Pita pita = TargetFolder.Admin() ? null : new Pita();
        readonly Tombol pindai = new Tombol("Rescan", false), semua = new Tombol("Select all", false),
            bersihkan = new Tombol("Clean up", true);
        readonly Panel sisi = new Panel(), pembersih = new Panel();
        readonly HalamanProgram program;
        readonly ItemMenu menuPembersih = new ItemMenu(Ikon.Sapu, "Cleaner"), menuProgram = new ItemMenu(Ikon.Program, "Uninstall a program");
        readonly Penggeser transparan = new Penggeser();
        bool sibuk, tutupSetelahSelesai;

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr h, int atribut, ref int nilai, int ukuran);
        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        static extern int SetWindowTheme(IntPtr h, string tema, string id);

        public Jendela(List<Target> target)
        {
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) Gaya.Skala = g.DpiX / 96f;
            AutoScaleMode = AutoScaleMode.None;
            Text = "Refresher";
            BackColor = pembersih.BackColor = Gaya.Latar;
            sisi.BackColor = Gaya.Sisi;
            program = new HalamanProgram();
            StartPosition = FormStartPosition.CenterScreen;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception) { }

            kepala.Controls.Add(pindai); kepala.Controls.Add(semua); kepala.Controls.Add(bersihkan);
            foreach (Target t in target)
            {
                BarisTarget b = new BarisTarget(t);
                b.Pertama = baris.Count == 0;
                b.Terakhir = baris.Count == target.Count - 1;
                b.PilihanBerubah += delegate { Segarkan(); };
                baris.Add(b); daftar.Controls.Add(b);
            }
            pembersih.Controls.Add(kepala);
            if (pita != null)
            {
                pembersih.Controls.Add(pita);
                pita.Tombol.Click += delegate { if (!sibuk && Program.BukaSebagaiAdmin(this)) Close(); };
            }
            pembersih.Controls.Add(daftar);
            pembersih.Controls.Add(kartu);
            sisi.Controls.Add(menuPembersih); sisi.Controls.Add(menuProgram); sisi.Controls.Add(transparan);
            transparan.Berubah += delegate { Opacity = 1 - transparan.Nilai / 100.0; };
            Opacity = 1 - transparan.Nilai / 100.0;
            program.Visible = false;
            menuPembersih.Aktif = true;
            Controls.Add(sisi); Controls.Add(pembersih); Controls.Add(program);
            menuPembersih.Click += delegate { Halaman(false); };
            menuProgram.Click += delegate { Halaman(true); };
            kartu.Tombol.Click += delegate { MulaiUlangExplorer(); };

            int tinggi = Gaya.S(16 + 104 + 14 + 16 + (pita == null ? 0 : 66) + 86) + target.Count * TinggiBaris;
            Rectangle area = Screen.PrimaryScreen.WorkingArea;
            ClientSize = new Size(Math.Min(Gaya.S(820) + LebarSisi, area.Width - Gaya.S(40)), Math.Min(tinggi, area.Height - Gaya.S(60)));
            MinimumSize = new Size(Gaya.S(780) + LebarSisi, Gaya.S(480));

            pindai.Click += delegate { MulaiPindai(); };
            semua.Click += delegate
            {
                bool ya = !SemuaDipilih();
                foreach (BarisTarget b in baris) b.Pilih(ya);
                Segarkan();
            };
            bersihkan.Click += delegate { MulaiBersihkan(); };
            Shown += delegate
            {
                // Paksa tampil di depan, sekalipun Windows membukanya di belakang jendela lain.
                KeDepan();
                Program.Catat("jendela tampil di " + Bounds + ", admin: " + TargetFolder.Admin());
                MulaiPindai();
            };
            Susun();
            Segarkan();
        }

        static int TinggiBaris { get { return Gaya.S(80); } }
        static int LebarSisi { get { return Gaya.S(204); } }

        void Halaman(bool keProgram)
        {
            menuProgram.Aktif = keProgram; menuPembersih.Aktif = !keProgram;
            program.Visible = keProgram; pembersih.Visible = !keProgram;
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys k)
        {
            if (program.Visible && k == Keys.F5) { program.Muat(); return true; }
            if (program.Visible && k == (Keys.Control | Keys.F)) { program.Cari(); return true; }
            if (pembersih.Visible && k == Keys.F5) { MulaiPindai(); return true; }
            return base.ProcessCmdKey(ref msg, k);
        }

        [DllImport("user32.dll")]
        static extern bool ShowWindow(IntPtr h, int cara);
        [DllImport("user32.dll")]
        static extern bool ChangeWindowMessageFilterEx(IntPtr h, uint pesan, uint aksi, IntPtr info);

        void KeDepan()
        {
            ShowWindow(Handle, WindowState == FormWindowState.Minimized ? 9 : 5);
            TopMost = true; TopMost = false;
            Activate();
        }

        // Refresher kedua mengirim pesan ini supaya jendela yang sudah ada muncul lagi.
        protected override void WndProc(ref Message m)
        {
            if (Program.PesanTampil != 0 && m.Msg == Program.PesanTampil)
            {
                KeDepan();
                Program.Jawab();
                return;
            }
            base.WndProc(ref m);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try { ChangeWindowMessageFilterEx(Handle, (uint)Program.PesanTampil, 1, IntPtr.Zero); } catch (Exception) { }
            // Bilah judul dan scrollbar gelap; diabaikan di Windows yang belum mendukung.
            try { int ya = 1; if (DwmSetWindowAttribute(Handle, 20, ref ya, 4) != 0) DwmSetWindowAttribute(Handle, 19, ref ya, 4); } catch (Exception) { }
            // Windows 11: bilah judul ikut warna sage (35 = DWMWA_CAPTION_COLOR, format BGR).
            try { int w = Gaya.Sisi.R | Gaya.Sisi.G << 8 | Gaya.Sisi.B << 16; DwmSetWindowAttribute(Handle, 35, ref w, 4); } catch (Exception) { }
            try { SetWindowTheme(daftar.Handle, "DarkMode_Explorer", null); SetWindowTheme(program.Tabel.Handle, "DarkMode_Explorer", null); } catch (Exception) { }
        }

        protected override void OnResize(EventArgs e) { base.OnResize(e); Susun(); }

        void Susun()
        {
            if (WindowState == FormWindowState.Minimized) return;
            int l = LebarSisi, tinggi = ClientSize.Height, n = Gaya.S(12);
            sisi.SetBounds(0, 0, l, tinggi);
            menuPembersih.SetBounds(n, Gaya.S(16), l - 2 * n, Gaya.S(42));
            menuProgram.SetBounds(n, Gaya.S(62), l - 2 * n, Gaya.S(42));
            transparan.SetBounds(n, tinggi - Gaya.S(60), l - 2 * n, Gaya.S(48));
            pembersih.SetBounds(l, 0, ClientSize.Width - l, tinggi);
            program.SetBounds(l, 0, ClientSize.Width - l, tinggi);
            int m = Gaya.S(16), w = pembersih.Width - 2 * m;
            kepala.SetBounds(m, m, w, Gaya.S(104));
            int bh = Gaya.S(40), by = (kepala.Height - bh) / 2, x = w - Gaya.S(20);
            Tombol[] urut = { bersihkan, semua, pindai };
            int[] lebar = { Gaya.S(124), Gaya.S(104), Gaya.S(104) };
            for (int i = 0; i < 3; i++) { x -= lebar[i]; urut[i].SetBounds(x, by, lebar[i], bh); x -= Gaya.S(8); }
            kepala.BatasKanan = x - Gaya.S(6);
            int y = kepala.Bottom + Gaya.S(14);
            if (pita != null)
            {
                pita.SetBounds(m, y, w, Gaya.S(52));
                pita.Tombol.SetBounds(w - Gaya.S(20) - Gaya.S(160), Gaya.S(8), Gaya.S(160), Gaya.S(36));
                y = pita.Bottom + Gaya.S(14);
            }
            daftar.SetBounds(m, y, w, Math.Max(Gaya.S(80), tinggi - y - m - Gaya.S(86)));
            kartu.SetBounds(m, daftar.Bottom + Gaya.S(14), w, Gaya.S(72));
            kartu.Tombol.SetBounds(w - Gaya.S(20) - Gaya.S(104), Gaya.S(16), Gaya.S(104), Gaya.S(40));
            // Lebar dihitung sendiri supaya scrollbar mendatar tidak pernah muncul.
            bool gulir = baris.Count * TinggiBaris > daftar.Height;
            int lw = w - (gulir ? SystemInformation.VerticalScrollBarWidth + Gaya.S(8) : 0);
            int geser = gulir ? daftar.AutoScrollPosition.Y : 0;
            for (int i = 0; i < baris.Count; i++) baris[i].SetBounds(0, geser + i * TinggiBaris, lw, TinggiBaris);
        }

        bool SemuaDipilih()
        {
            foreach (BarisTarget b in baris) if (!b.Dipilih) return false;
            return true;
        }

        void Kunci(bool ya)
        {
            sibuk = ya;
            foreach (BarisTarget b in baris) b.Enabled = !ya;
            pindai.Enabled = semua.Enabled = kartu.Tombol.Enabled = !ya;
            if (pita != null) pita.Tombol.Enabled = !ya;
            if (ya) bersihkan.Enabled = false;
        }

        // Tombol dan ringkasan mengikuti pilihan serta hasil pindaian.
        void Segarkan()
        {
            long total = 0, dipilih = 0; int file = 0;
            foreach (BarisTarget b in baris)
                if (b.Pindaian != null)
                {
                    total += b.Pindaian.Byte;
                    if (b.Dipilih) { dipilih += b.Pindaian.Byte; file += b.Pindaian.Jumlah; }
                }
            bersihkan.Enabled = !sibuk && file > 0;
            semua.Text = SemuaDipilih() ? "Clear all" : "Select all";
            DateTime? d = Riwayat.Baca();
            string t = d == null ? "Not cleaned yet"
                : "Last cleaned: " + d.Value.ToString("d MMM yyyy, HH:mm", CultureInfo.InvariantCulture);
            kepala.Isi(t, "Space to free up:", Gaya.Ukuran(total)
                + (file > 0 && dipilih != total ? "  (selected " + Gaya.Ukuran(dipilih) + ")" : ""));
        }

        void KeUi(MethodInvoker aksi)
        {
            try { Invoke(aksi); } catch (InvalidOperationException) { }
        }

        // Pekerjaan berjalan di thread sendiri supaya jendela tidak macet.
        void Kerjakan(ThreadStart kerja, MethodInvoker selesai)
        {
            Kunci(true);
            Thread t = new Thread(delegate()
            {
                kerja();
                KeUi(delegate
                {
                    Kunci(false);
                    if (tutupSetelahSelesai) { Close(); return; }
                    selesai();
                });
            });
            t.SetApartmentState(ApartmentState.STA);
            // Bukan background: layanan Windows Update pasti dinyalakan lagi sebelum aplikasi berakhir.
            t.IsBackground = false;
            t.Start();
        }

        static Hasil Aman(Func<Hasil> f)
        {
            try { return f(); }
            catch (Exception e) { Hasil h = new Hasil(); h.Masalah = "Failed: " + e.Message; return h; }
        }

        static string JumlahFile(int n) { return Gaya.Ribuan(n) + (n == 1 ? " file" : " files"); }

        void MulaiPindai()
        {
            if (sibuk) return;
            kepala.Isi("Measuring what can go", "", "Scanning…");
            Kerjakan(delegate
            {
                foreach (BarisTarget b in baris)
                {
                    BarisTarget x = b;
                    Hasil h = Aman(x.Target.Pindai);
                    KeUi(delegate { Terapkan(x, h, null); });
                }
            }, Segarkan);
        }

        static void Terapkan(BarisTarget b, Hasil h, string status)
        {
            b.Pindaian = h;
            if (h.Masalah != null) b.Tampilkan("", h.Masalah, Gaya.Peringatan);
            else if (h.Catatan != null)
                b.Tampilkan(Gaya.Ukuran(h.Byte), (status == null ? "" : status + ". ") + h.Catatan, Gaya.Peringatan);
            else b.Tampilkan(Gaya.Ukuran(h.Byte), status, Gaya.Redup);
        }

        // Thumbnail yang tadi terkunci dihapus sekalian saat Explorer mati.
        BarisTarget thumbTertinggal;

        void MulaiUlangExplorer()
        {
            if (sibuk) return;
            DialogResult jawab = MessageBox.Show(this,
                "All open folder windows will close and the taskbar will disappear for a few seconds."
                + "\n\nIf you are copying or moving files, wait until that is done. Continue?",
                "Restart File Explorer?", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            if (jawab != DialogResult.Yes) return;
            kepala.Isi("The taskbar will be back in a moment", "", "Restarting File Explorer…");
            BarisTarget x = thumbTertinggal;
            Hasil h = null;
            Kerjakan(delegate
            {
                Explorer.MulaiUlang(delegate { if (x != null) h = Aman(x.Target.Bersihkan); });
                if (x == null) return;
                Hasil sisa = Aman(x.Target.Pindai);
                KeUi(delegate { Terapkan(x, sisa, Gaya.Ukuran(h.Byte) + " removed"); });
            }, delegate
            {
                thumbTertinggal = null;
                Segarkan();
                kepala.Isi("Taskbar and desktop have been reloaded", "", "File Explorer restarted");
            });
        }

        void MulaiBersihkan()
        {
            if (sibuk) return;
            List<BarisTarget> dipilih = new List<BarisTarget>();
            StringBuilder teks = new StringBuilder();
            foreach (BarisTarget b in baris)
                if (b.Dipilih) { dipilih.Add(b); teks.Append("\n  •  ").Append(b.Target.Nama); }
            if (dipilih.Count == 0) return;

            DialogResult jawab = MessageBox.Show(this,
                "Files in these places will be permanently deleted:\n" + teks
                + "\n\nSave your work and close other apps first. Continue?",
                "Clean up now?", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            if (jawab != DialogResult.Yes) return;

            kepala.Isi("Files in use will be skipped", "", "Cleaning up…");
            long total = 0; int lewat = 0, tunda = 0, gagal = 0;
            Kerjakan(delegate
            {
                foreach (BarisTarget b in dipilih)
                {
                    BarisTarget x = b;
                    KeUi(delegate { x.Tampilkan("", "Cleaning up…", Gaya.Aksen); });
                    Hasil h = Aman(x.Target.Bersihkan);
                    Hasil sisa = h.Masalah == null ? Aman(x.Target.Pindai) : h;
                    total += h.Byte; lewat += h.Dilewati; tunda += h.Tertunda;
                    if (h.Masalah != null) gagal++;
                    TargetFolder tf = x.Target as TargetFolder;
                    if (tf != null && tf.TundaKalauTerkunci) thumbTertinggal = h.Dilewati + h.Tertunda > 0 ? x : null;
                    string st = Gaya.Ukuran(h.Byte) + " removed"
                        + (h.Dilewati > 0 ? ", " + Gaya.Ribuan(h.Dilewati) + " skipped" : "")
                        + (h.Tertunda > 0 ? ", " + Gaya.Ribuan(h.Tertunda) + " will go at next restart" : "");
                    KeUi(delegate { Terapkan(x, sisa, st); });
                }
                if (gagal < dipilih.Count) Riwayat.Simpan(DateTime.Now);
            }, delegate
            {
                foreach (BarisTarget b in dipilih) b.Pilih(false);
                Segarkan();
                string cat = lewat > 0 ? JumlahFile(lewat) + " skipped, still in use"
                    : tunda > 0 ? JumlahFile(tunda) + " will go when you restart your PC"
                    : gagal > 0 ? "Some places couldn't be cleaned, see the notes below"
                    : "Everything you selected is clean";
                kepala.Isi(cat, "", Gaya.Ukuran(total) + " cleaned up");
            });
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            // Kalau ditutup saat bekerja, tunggu proses berjalan selesai dulu.
            if (sibuk && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                tutupSetelahSelesai = true;
                kepala.Isi("Refresher will close when this is done", "", "Finishing…");
            }
            base.OnFormClosing(e);
        }
    }

    static class Program
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern uint GetLongPathNameW(string pendek, StringBuilder panjang, uint ukuran);

        static string PathPanjang(string p)
        {
            try
            {
                StringBuilder sb = new StringBuilder(1024);
                uint n = GetLongPathNameW(p, sb, 1024);
                if (n > 0 && n < 1024) p = sb.ToString();
            }
            catch (Exception) { }
            return p.TrimEnd(new char[] { '\\' });
        }

        public static List<Target> DaftarTarget()
        {
            string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            string lokal = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string umum = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            string tempWin = Path.Combine(win, "Temp");
            string tempUser = PathPanjang(Path.GetTempPath());
            bool sama = string.Equals(tempUser, tempWin, StringComparison.OrdinalIgnoreCase);
            string prefetch = Path.Combine(win, "Prefetch");
            string explorer = Path.Combine(lokal, @"Microsoft\Windows\Explorer");
            string werUmum = Path.Combine(umum, @"Microsoft\Windows\WER");
            string werUser = Path.Combine(lokal, @"Microsoft\Windows\WER");

            List<Target> t = new List<Target>();
            t.Add(new TargetBrowser());
            t.Add(new TargetRecycleBin());
            t.Add(new TargetFolder(Ikon.Peringatan, "Error reports", "Crash logs from Windows and your apps.", werUmum,
                Path.Combine(werUmum, "ReportArchive"), Path.Combine(werUmum, "ReportQueue"), Path.Combine(werUmum, "Temp"),
                Path.Combine(werUser, "ReportArchive"), Path.Combine(werUser, "ReportQueue")));
            TargetFolder th = new TargetFolder(Ikon.Gambar, "Thumbnails", "Saved previews of your photos, videos and folders.", explorer, explorer);
            th.Pola = "thumbcache_*.db";
            th.TundaKalauTerkunci = true;
            t.Add(th);
            t.Add(new TargetFolder(Ikon.File, "Temp files", "Leftovers that Windows and your apps no longer need.",
                sama ? tempWin : tempWin + " and %TEMP%", sama ? new string[] { tempWin } : new string[] { tempWin, tempUser }));
            t.Add(new TargetWindowsUpdate(Path.Combine(win, @"SoftwareDistribution\Download")));
            TargetFolder pf = new TargetFolder(Ikon.Meter, "Prefetch data", "App launch data. Windows rebuilds it as you open apps.", prefetch, prefetch);
            pf.ButuhAdmin = true;
            t.Add(pf);
            return t;
        }

        const string Nama = "Refresher-2";
        public static int PesanTampil;
        static Mutex kunci;

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern int RegisterWindowMessageW(string nama);
        [DllImport("user32.dll")]
        static extern bool PostMessageW(IntPtr h, int pesan, IntPtr w, IntPtr l);

        // Catatan hanya ditulis kalau ada file Refresher-diagnosa.txt di samping aplikasi.
        public static void Catat(string s)
        {
            try
            {
                string f = Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "Refresher-diagnosa.txt");
                if (File.Exists(f)) File.AppendAllText(f, DateTime.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture) + "  " + s + "\r\n");
            }
            catch (Exception) { }
        }

        public static void Galat(Exception e)
        {
            Catat("ERROR " + e);
            string f = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Refresher");
            try { Directory.CreateDirectory(f); f = Path.Combine(f, "error.txt"); File.WriteAllText(f, DateTime.Now + "\r\n" + e); }
            catch (Exception) { f = "(couldn't be saved)"; }
            MessageBox.Show("Refresher ran into a problem:\n\n" + e.Message + "\n\nDetails are in:\n" + f,
                "Refresher", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }

        public static void Jawab()
        {
            try { using (EventWaitHandle h = EventWaitHandle.OpenExisting(Nama + "-jawab")) h.Set(); } catch (Exception) { }
        }

        public static bool BukaSebagaiAdmin(IWin32Window pemilik)
        {
            try
            {
                ProcessStartInfo i = new ProcessStartInfo(Application.ExecutablePath, "--admin");
                i.UseShellExecute = true;
                i.Verb = "runas";
                Process.Start(i);
                return true;
            }
            catch (System.ComponentModel.Win32Exception e)
            {
                if (e.NativeErrorCode != 1223)   // 1223 = pengguna memilih No
                    MessageBox.Show(pemilik, "Couldn't run as administrator:\n" + e.Message,
                        "Refresher", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
        }

        // true kalau sudah ada Refresher lain yang menjawab dan muncul ke depan.
        static bool SudahAda(bool tunggu)
        {
            try
            {
                bool baru;
                kunci = new Mutex(true, Nama, out baru);
                if (baru) return false;
                if (tunggu)
                {
                    // Dibuka ulang sebagai admin: tunggu jendela lama menutup.
                    try { kunci.WaitOne(8000); } catch (AbandonedMutexException) { }
                    return false;
                }
                using (EventWaitHandle jawab = new EventWaitHandle(false, EventResetMode.AutoReset, Nama + "-jawab"))
                {
                    PostMessageW(new IntPtr(0xffff), PesanTampil, IntPtr.Zero, IntPtr.Zero);   // HWND_BROADCAST
                    // Tidak dijawab berarti yang lama macet: tetap buka jendela baru.
                    return jawab.WaitOne(3000);
                }
            }
            catch (UnauthorizedAccessException) { return false; }
        }

        [STAThread]
        static void Main(string[] arg)
        {
            Catat("mulai, .NET " + Environment.Version + ", " + Environment.OSVersion + ", 64-bit: " + (IntPtr.Size == 8));
            try { Mulai(arg.Length > 0 && arg[0] == "--admin"); }
            catch (Exception e) { Galat(e); }
            Catat("selesai");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void Mulai(bool admin)
        {
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += delegate(object o, ThreadExceptionEventArgs e) { Galat(e.Exception); };
            AppDomain.CurrentDomain.UnhandledException += delegate(object o, UnhandledExceptionEventArgs e)
            { Exception x = e.ExceptionObject as Exception; if (x != null) Galat(x); };
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            PesanTampil = RegisterWindowMessageW("Refresher-tampilkan");
            if (SudahAda(admin)) { Catat("sudah ada jendela lain, dimunculkan"); return; }
            Application.Run(new Jendela(DaftarTarget()));
            GC.KeepAlive(kunci);
        }
    }
}
