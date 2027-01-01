// Refresher - system cleaner sederhana untuk Windows 10 dan 11.
// Bisa dikompilasi dengan csc.exe bawaan Windows (jalankan build.bat).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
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
[assembly: AssemblyVersion("5.3.0.0")]
[assembly: AssemblyFileVersion("5.3.0.0")]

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
    // Jendela ini benar-benar bening: setiap kontrol menggambar lengkap dengan alpha,
    // lalu Windows (DWM) menggabungkannya dengan apa pun yang ada di belakang jendela.
    sealed class Kanvas : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        struct Info
        {
            public int ukuran, lebar, tinggi;
            public short bidang, bit;
            public int kompresi, besar, x, y, warna, penting, palet;
        }
        [DllImport("gdi32.dll")]
        static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")]
        static extern IntPtr CreateDIBSection(IntPtr dc, ref Info i, uint pakai, out IntPtr bit, IntPtr berkas, uint geser);
        [DllImport("gdi32.dll")]
        static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
        [DllImport("gdi32.dll")]
        static extern bool DeleteObject(IntPtr o);
        [DllImport("gdi32.dll")]
        static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")]
        static extern bool BitBlt(IntPtr dc, int x, int y, int w, int h, IntPtr asal, int ax, int ay, int cara);

        public readonly Graphics G;
        readonly Graphics tujuan;
        readonly Rectangle bagian;
        readonly IntPtr dc, dib, dulu;
        readonly Bitmap gambar;

        public Kanvas(PaintEventArgs e, int w, int h, Rectangle panel)
        {
            tujuan = e.Graphics; bagian = e.ClipRectangle;
            Info i = new Info();
            i.ukuran = Marshal.SizeOf(typeof(Info)); i.lebar = w; i.tinggi = -h; i.bidang = 1; i.bit = 32;
            IntPtr bit;
            dc = CreateCompatibleDC(IntPtr.Zero);
            dib = CreateDIBSection(dc, ref i, 0, out bit, IntPtr.Zero, 0);
            if (dib == IntPtr.Zero) { DeleteDC(dc); throw new OutOfMemoryException(); }
            dulu = SelectObject(dc, dib);
            gambar = new Bitmap(w, h, w * 4, PixelFormat.Format32bppPArgb, bit);
            G = Graphics.FromImage(gambar);
            G.SmoothingMode = SmoothingMode.AntiAlias;
            G.Clear(Gaya.Dasar);
            if (panel.Height > 0)
            {
                using (Brush b = new SolidBrush(Gaya.Kelam)) G.FillRectangle(b, 0, 0, w, h);
                using (Brush b = Gaya.Kilau(panel)) G.FillRectangle(b, 0, 0, w, h);
            }
        }

        public void Dispose()
        {
            G.Flush(FlushIntention.Sync);
            G.Dispose(); gambar.Dispose();
            IntPtr t = tujuan.GetHdc();
            // SRCCOPY menyalin 32 bit utuh, termasuk alpha.
            BitBlt(t, bagian.X, bagian.Y, bagian.Width, bagian.Height, dc, bagian.X, bagian.Y, 0x00CC0020);
            tujuan.ReleaseHdc(t);
            SelectObject(dc, dulu); DeleteObject(dib); DeleteDC(dc);
        }
    }

    // Font Figtree (lisensi SIL OFL) ikut di dalam aplikasi, jadi tampilannya sama di semua Windows.
    static class Aksara
    {
        static readonly PrivateFontCollection koleksi = new PrivateFontCollection();
        static readonly FontFamily biasa = Muat("figtree-text.ttf", "Figtree Refresher Text"), tebal = Muat("figtree-bold.ttf", "Figtree Refresher Bold");

        static FontFamily Muat(string berkas, string nama)
        {
            try
            {
                using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream(berkas))
                {
                    byte[] b = new byte[s.Length];
                    int n = 0;
                    while (n < b.Length) { int k = s.Read(b, n, b.Length - n); if (k <= 0) break; n += k; }
                    IntPtr p = Marshal.AllocCoTaskMem(b.Length);      // harus tetap ada selama aplikasi berjalan
                    Marshal.Copy(b, 0, p, b.Length);
                    koleksi.AddMemoryFont(p, b.Length);
                }
                foreach (FontFamily f in koleksi.Families) if (f.Name == nama) return f;
            }
            catch (Exception e) { Program.Catat("font: " + e.Message); }
            return null;
        }

        public static Font Buat(bool kuat, float ukuran)
        {
            FontFamily f = kuat ? tebal : biasa;
            return f != null ? new Font(f, ukuran) : new Font(kuat ? "Segoe UI Semibold" : "Segoe UI", ukuran);
        }

        // Nama program bisa memakai huruf yang tidak ada di Figtree (Jepang, Rusia, dan lain-lain).
        public static bool Ada(string s)
        {
            foreach (char c in s)
                if (!(c >= ' ' && c < 127 || c >= 160 && c < 256 || "\u2013\u2014\u2018\u2019\u201c\u201d\u2022\u2026\u20ac\u2122".IndexOf(c) >= 0)) return false;
            return true;
        }

        // Font yang sama dalam ukuran piksel, diperbesar untuk digambar halus.
        public static Font Besar(Font f, string s, int kali)
        {
            float px = f.SizeInPoints * 96f * Gaya.Skala / 72f * kali;
            return Ada(s) ? new Font(f.FontFamily, px, FontStyle.Regular, GraphicsUnit.Pixel)
                : new Font(f.Name.EndsWith("Bold", StringComparison.Ordinal) ? "Segoe UI Semibold" : "Segoe UI", px, FontStyle.Regular, GraphicsUnit.Pixel);
        }
    }

    static class Gaya
    {
        public static readonly Color Teks = Color.White;
        public static readonly Color Pudar = Color.FromArgb(150, 255, 255, 255);
        public static readonly Color Gelap = Color.FromArgb(28, 28, 30);
        public static readonly Color Sorot = Color.FromArgb(34, 255, 255, 255);
        public static readonly Color Menu = Color.FromArgb(44, 44, 46);
        public static readonly Color MenuSorot = Color.FromArgb(72, 72, 76);
        public static readonly Color MenuTepi = Color.FromArgb(96, 96, 100);
        public const int GarisTipis = 56, GarisPanel = 124, GarisTombol = 128;
        // Badan kacanya jernih. Yang diatur hanya seberapa gelap, tanpa abu-abu yang membuatnya keruh.
        public static Color Dasar = Color.FromArgb(0, 0, 0, 0);
        // Lembar panel lebih gelap dari badan jendela, supaya tulisan terbaca di wallpaper berwarna.
        public static Color Kelam = Color.FromArgb(118, 0, 0, 0);
        public static float Skala = 1f;
        public const TextFormatFlags Baris = TextFormatFlags.Default;

        public static int S(int n) { return (int)Math.Round(n * Skala); }

        public static GraphicsPath Bulat(Rectangle r, int rad)
        {
            GraphicsPath g = new GraphicsPath();
            int d = Math.Max(1, rad * 2);
            g.AddArc(r.X, r.Y, d, d, 180, 90);
            g.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            g.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            g.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            g.CloseFigure();
            return g;
        }

        static Color Putih(int a) { return Color.FromArgb(Math.Max(0, Math.Min(255, a)), 255, 255, 255); }

        // Pantulan tipis di permukaan: terang di bibir atas, lalu langsung jernih.
        public static LinearGradientBrush Kilau(Rectangle r)
        {
            LinearGradientBrush b = new LinearGradientBrush(Rectangle.Inflate(r, 1, 1), Color.White, Color.White, LinearGradientMode.Vertical);
            ColorBlend c = new ColorBlend();
            c.Positions = new float[] { 0, .1f, .45f, 1 };
            c.Colors = new Color[] { Putih(30), Putih(13), Putih(5), Putih(11) };
            b.InterpolationColors = c;
            return b;
        }

        // Cahaya jatuh dari kiri atas dan keluar di kanan bawah, seperti tepi kaca yang dipoles.
        public static Pen PenaTepi(RectangleF r, int alpha, float tebal)
        {
            r.Inflate(2, 2);
            LinearGradientBrush b = new LinearGradientBrush(r, Color.White, Color.White, LinearGradientMode.ForwardDiagonal);
            ColorBlend c = new ColorBlend();
            c.Positions = new float[] { 0, .22f, .5f, .8f, 1 };
            c.Colors = new Color[] { Putih(alpha * 2), Putih(alpha), Putih(alpha / 2), Putih(alpha * 3 / 4), Putih(alpha * 7 / 4) };
            b.InterpolationColors = c;
            using (b) return new Pen(b, tebal);
        }

        public static void Tepi(Graphics g, GraphicsPath p, int alpha)
        {
            using (Pen b = new Pen(Color.FromArgb(alpha / 2, 0, 0, 0), S(1) + 2)) g.DrawPath(b, p);
            using (Pen t = PenaTepi(p.GetBounds(), alpha, S(1))) g.DrawPath(t, p);
        }

        // Tebalnya kaca: cahaya yang terkumpul di sisi dalam tepi, bagian tengahnya tetap jernih.
        public static void Lembar(Graphics g, GraphicsPath p, int alpha, int dalam, bool kilau)
        {
            RectangleF k = p.GetBounds();
            if (kilau) using (Brush b = Kilau(Rectangle.Round(k))) g.FillPath(b, p);
            GraphicsState st = g.Save();
            g.SetClip(p, CombineMode.Intersect);
            for (int i = dalam; i >= 1; i--)
                using (Pen t = PenaTepi(k, alpha * (dalam + 1 - i) / (dalam * 5), S(1) * 2 * i + 1)) g.DrawPath(t, p);
            g.Restore(st);
            Tepi(g, p, alpha);
        }

        public static void Isi(Graphics g, GraphicsPath p, Color c)
        {
            using (Pen b = new Pen(Color.FromArgb(70, 0, 0, 0), S(1) + 2)) g.DrawPath(b, p);
            using (Brush b = new SolidBrush(c)) g.FillPath(b, p);
        }

        public static void Alas(Graphics g, GraphicsPath p) { using (Brush b = new SolidBrush(Kelam)) g.FillPath(b, p); }

        public static void Panel(Graphics g, Rectangle r)
        {
            using (GraphicsPath p = Bulat(r, S(12))) { Alas(g, p); Lembar(g, p, GarisPanel, 4, true); }
        }

        static readonly Dictionary<string, Bitmap> simpanan = new Dictionary<string, Bitmap>();
        static readonly Dictionary<string, int> lebarTeks = new Dictionary<string, int>();
        const int Pinggir = 4, Kali = 4;

        static StringFormat Format()
        {
            StringFormat f = new StringFormat(StringFormat.GenericTypographic);
            f.FormatFlags = StringFormatFlags.NoWrap | StringFormatFlags.MeasureTrailingSpaces | StringFormatFlags.NoClip;
            f.LineAlignment = StringAlignment.Center;
            f.Trimming = StringTrimming.None;
            return f;
        }

        // Semua tulisan lewat sini. Hurufnya digambar empat kali lebih besar lalu dihaluskan,
        // jadi tebal dan jaraknya rata, kemudian diberi bayangan agar terbaca di latar apa pun.
        public static void Tulis(Graphics g, string s, Font f, Rectangle r, Color c, TextFormatFlags fl)
        {
            if (string.IsNullOrEmpty(s) || r.Width <= 0 || r.Height <= 0) return;
            s = Muat(g, s, f, r.Width, fl);
            int lebar = Lebar(g, s, f) + 2;
            int x = (fl & TextFormatFlags.Right) != 0 ? r.Right - lebar + 1
                : (fl & TextFormatFlags.HorizontalCenter) != 0 ? r.X + (r.Width - lebar) / 2 : r.X;
            string kunci = s + "|" + f.Name + f.SizeInPoints + "|" + r.Height + "|" + c.ToArgb();
            Bitmap b;
            if (!simpanan.TryGetValue(kunci, out b))
            {
                if (simpanan.Count > 600) { foreach (Bitmap q in simpanan.Values) q.Dispose(); simpanan.Clear(); }
                b = Huruf(s, f, lebar, r.Height, c);
                simpanan[kunci] = b;
            }
            g.DrawImageUnscaled(b, x - Pinggir, r.Y - Pinggir);
        }

        static Bitmap Huruf(string s, Font f, int w, int h, Color c)
        {
            int W = w + 2 * Pinggir, H = h + 2 * Pinggir, K = Kali;
            int[] px = new int[W * H], besar = new int[W * K * H * K];
            using (Bitmap m = new Bitmap(W * K, H * K, PixelFormat.Format32bppRgb))
            {
                using (Graphics mg = Graphics.FromImage(m))
                using (Font bf = Aksara.Besar(f, s, K))
                using (StringFormat sf = Format())
                {
                    mg.Clear(Color.Black);
                    mg.TextRenderingHint = TextRenderingHint.AntiAlias;
                    mg.DrawString(s, bf, Brushes.White, new RectangleF(Pinggir * K, Pinggir * K, w * K * 2, h * K), sf);
                }
                BitmapData d = m.LockBits(new Rectangle(0, 0, W * K, H * K), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
                Marshal.Copy(d.Scan0, besar, 0, besar.Length);
                m.UnlockBits(d);
            }
            float[] a = new float[px.Length];
            bool terang = c.R > 127;
            for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                {
                    int n = 0;
                    for (int v = 0; v < K; v++)
                        for (int u = 0; u < K; u++) n += besar[(y * K + v) * W * K + x * K + u] & 255;
                    a[y * W + x] = (float)Math.Pow(n / (255.0 * K * K), .85);
                }
            float[] bayang = terang ? Kabur(Kabur(a, W, H), W, H) : null;
            for (int i = 0; i < px.Length; i++)
            {
                float t = a[i] * c.A / 255f, b = terang ? Math.Min(.72f, bayang[i] * 1.8f) * c.A / 255f * (1 - t) : 0;
                px[i] = (int)(255 * (t + b) + .5f) << 24 | (int)(c.R * t + .5f) << 16 | (int)(c.G * t + .5f) << 8 | (int)(c.B * t + .5f);
            }
            Bitmap o = new Bitmap(W, H, PixelFormat.Format32bppPArgb);
            BitmapData e = o.LockBits(new Rectangle(0, 0, W, H), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
            Marshal.Copy(px, 0, e.Scan0, px.Length);
            o.UnlockBits(e);
            return o;
        }

        // Memendekkan teks yang tidak muat. Untuk lokasi folder, bagian tengahnya yang dihilangkan.
        static string Muat(Graphics g, string s, Font f, int lebar, TextFormatFlags fl)
        {
            bool jalur = (fl & TextFormatFlags.PathEllipsis) != 0;
            if (!jalur && (fl & TextFormatFlags.EndEllipsis) == 0 || Lebar(g, s, f) <= lebar + 1) return s;
            int kiri = jalur ? Math.Min(3, s.Length) : 0, a = 0, b = s.Length - kiri;
            while (a < b)
            {
                int m = (a + b + 1) / 2;
                if (Lebar(g, Potong(s, m, kiri, jalur), f) <= lebar) a = m; else b = m - 1;
            }
            return Potong(s, a, kiri, jalur);
        }
        static string Potong(string s, int n, int kiri, bool jalur)
        {
            return jalur ? s.Substring(0, kiri) + "\u2026" + s.Substring(s.Length - n) : s.Substring(0, n).TrimEnd(new char[] { ' ' }) + "\u2026";
        }

        static float[] Kabur(float[] a, int w, int h)
        {
            float[] b = new float[a.Length];
            for (int y = 1; y < h - 1; y++)
                for (int x = 1; x < w - 1; x++)
                {
                    int i = y * w + x;
                    b[i] = (a[i] * 2 + a[i - 1] + a[i + 1] + a[i - w] * 2 + a[i + w] + a[i - w - 1] + a[i - w + 1]) / 9f;
                }
            return b;
        }

        public static int Lebar(Graphics g, string s, Font f)
        {
            if (s.Length == 0) return 0;
            string kunci = s + "|" + f.Name + f.SizeInPoints;
            int n;
            if (lebarTeks.TryGetValue(kunci, out n)) return n;
            if (lebarTeks.Count > 4000) lebarTeks.Clear();
            using (Bitmap m = new Bitmap(1, 1, PixelFormat.Format32bppRgb))
            using (Graphics mg = Graphics.FromImage(m))
            using (Font bf = Aksara.Besar(f, s, Kali))
            using (StringFormat sf = Format())
            {
                mg.TextRenderingHint = TextRenderingHint.AntiAlias;
                n = (int)Math.Ceiling(mg.MeasureString(s, bf, new PointF(0, 0), sf).Width / Kali);
            }
            return lebarTeks[kunci] = n;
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
            if (warna.R > 127) Lukis(g, ikon, Color.FromArgb(warna.A * 120 / 255, 0, 0, 0), 4f);
            Lukis(g, ikon, warna, 1.9f);
            g.Restore(st);
        }

        static void Lukis(Graphics g, Ikon ikon, Color warna, float tebal)
        {
            using (Pen p = new Pen(warna, tebal))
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
        }

        static PointF[] T(params float[] v)
        {
            PointF[] h = new PointF[v.Length / 2];
            for (int i = 0; i < h.Length; i++) h[i] = new PointF(v[i * 2], v[i * 2 + 1]);
            return h;
        }

        // Kosong = hanya garis tepi. Aktif = kotak putih dengan ikon gelap.
        public static void KotakIkon(Graphics g, Ikon ikon, Rectangle r, bool aktif)
        {
            using (GraphicsPath p = Bulat(r, S(10)))
                if (aktif) Isi(g, p, Teks);
                else Lembar(g, p, 110, 3, true);
            int pad = (int)(r.Width * .25f);
            GambarIkon(g, ikon, Rectangle.Inflate(r, -pad, -pad), aktif ? Gelap : Teks);
        }

        public static void Sakelar(Graphics g, Rectangle s, bool nyala, bool cincin)
        {
            int kn = s.Height - S(6);
            using (GraphicsPath p = Bulat(s, s.Height / 2))
                if (nyala) Isi(g, p, Teks);
                else
                {
                    using (Brush b = new SolidBrush(Color.FromArgb(90, 0, 0, 0))) g.FillPath(b, p);
                    Lembar(g, p, 170, 2, false);
                }
            if (!nyala) using (Brush b = new SolidBrush(Color.FromArgb(70, 0, 0, 0))) g.FillEllipse(b, s.X + S(3) - 1, s.Y + S(3) - 1, kn + 2, kn + 2);
            using (Brush b = new SolidBrush(nyala ? Gelap : Teks))
                g.FillEllipse(b, nyala ? s.Right - kn - S(3) : s.X + S(3), s.Y + S(3), kn, kn);
            if (cincin) using (GraphicsPath p = Bulat(Rectangle.Inflate(s, S(4), S(4)), s.Height / 2 + S(4))) Tepi(g, p, 255);
        }

        public static object BacaSetelan(string nama)
        {
            try { using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Refresher")) return k == null ? null : k.GetValue(nama); }
            catch (Exception) { return null; }
        }
        public static void SimpanSetelan(string nama, int nilai)
        {
            try { using (RegistryKey k = Registry.CurrentUser.CreateSubKey(@"Software\Refresher")) k.SetValue(nama, nilai); }
            catch (Exception) { }
        }
    }

    // Dasar semua kontrol: menggambar sendiri ke kanvas beralpha, tanpa latar bawaan Windows.
    class Lapisan : Control
    {
        public Lapisan()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint
                | ControlStyles.Opaque | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable | ControlStyles.OptimizedDoubleBuffer, false);
            BackColor = Color.Black; ForeColor = Gaya.Teks;
            TabStop = false;
        }
        protected sealed override void OnPaint(PaintEventArgs e)
        {
            if (Width < 1 || Height < 1 || e.ClipRectangle.Width < 1 || e.ClipRectangle.Height < 1) return;
            using (Kanvas k = new Kanvas(e, Width, Height, Panel)) Gambar(k.G);
        }
        // Letak panel kaca di belakang kontrol ini (dalam koordinat kontrol), supaya kilaunya menyambung.
        protected virtual Rectangle Panel
        {
            get
            {
                if (Parent is Kepala || Parent is Pita || Parent is KartuExplorer || Parent is Sisi) return new Rectangle(1 - Left, 1 - Top, Parent.Width - 3, Parent.Height - 3);
                if (Parent is Tabel) return new Rectangle(-Left - Gaya.S(4), -Top - Gaya.S(4), Parent.Width + Gaya.S(8), Parent.Height + Gaya.S(8));
                return Rectangle.Empty;
            }
        }
        protected virtual void Gambar(Graphics g) { }
    }

    abstract class Interaktif : Lapisan
    {
        protected bool hover;
        protected Interaktif()
        {
            SetStyle(ControlStyles.Selectable, true);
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
        public bool Dipilih;
        public int Urutan, Jumlah;
        public Hasil Pindaian;
        public event EventHandler PilihanBerubah;
        string ukuran = "", status;
        readonly Font fNama = Aksara.Buat(true, 11f);
        readonly Font fKet = Aksara.Buat(false, 9.5f);
        readonly Font fKecil = Aksara.Buat(false, 8.75f);
        readonly Font fUkuran = Aksara.Buat(true, 8.75f);

        public BarisTarget(Target t)
        {
            Target = t;
            AccessibleRole = AccessibleRole.CheckButton;
            Aksesibilitas();
        }

        // status null = tampilkan lokasi folder.
        public void Tampilkan(string uk, string st)
        {
            ukuran = uk; status = st;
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

        protected override void Gambar(Graphics g)
        {
            // Bingkai satu panel utuh; tiap baris hanya menggambar potongannya sendiri.
            using (GraphicsPath p = Gaya.Bulat(new Rectangle(1, 1 - Urutan * Height, Width - 3, Jumlah * Height - 3), Gaya.S(12)))
            {
                Gaya.Alas(g, p);
                if (hover && Enabled) using (Brush b = new SolidBrush(Gaya.Sorot)) g.FillPath(b, p);
                Gaya.Lembar(g, p, Gaya.GarisPanel, 4, true);
            }
            if (Urutan < Jumlah - 1)
                using (Pen p = new Pen(Color.FromArgb(Gaya.GarisTipis, 255, 255, 255))) g.DrawLine(p, 1, Height - 1, Width - 2, Height - 1);

            int k = Gaya.S(40), kiri = Gaya.S(18);
            Gaya.KotakIkon(g, Target.Ikon, new Rectangle(kiri, (Height - k) / 2, k, k), Dipilih);

            int sw = Gaya.S(44), sh = Gaya.S(24);
            Rectangle s = new Rectangle(Width - Gaya.S(20) - sw, (Height - sh) / 2, sw, sh);
            Gaya.Sakelar(g, s, Dipilih, Cincin);

            int x = kiri + k + Gaya.S(18), lebar = s.X - Gaya.S(16) - x;
            int y = (Height - Gaya.S(62)) / 2;
            TextFormatFlags el = Gaya.Baris | TextFormatFlags.EndEllipsis;
            Gaya.Tulis(g, Target.Nama, fNama, new Rectangle(x, y, lebar, Gaya.S(23)), Gaya.Teks, el);
            Gaya.Tulis(g, Target.Keterangan, fKet, new Rectangle(x, y + Gaya.S(23), lebar, Gaya.S(20)), Gaya.Teks, el);
            int y3 = y + Gaya.S(43), t3 = Gaya.S(19), x3 = x;
            if (ukuran.Length > 0)
            {
                Gaya.Tulis(g, ukuran, fUkuran, new Rectangle(x3, y3, lebar, t3), Gaya.Teks, Gaya.Baris);
                x3 += Gaya.Lebar(g, ukuran, fUkuran) + Gaya.S(14);
            }
            Gaya.Tulis(g, status ?? Target.Lokasi, status == null ? fKecil : fUkuran, new Rectangle(x3, y3, x + lebar - x3, t3), Gaya.Teks,
                Gaya.Baris | (status == null ? TextFormatFlags.PathEllipsis : TextFormatFlags.EndEllipsis));
        }
    }

    class Tombol : Interaktif
    {
        readonly bool utama;
        readonly Font huruf = Aksara.Buat(true, 9.75f);
        public void Tekan() { OnClick(EventArgs.Empty); }
        public Tombol(string teks, bool utama)
        {
            this.utama = utama;
            Text = teks;
            AccessibleRole = AccessibleRole.PushButton;
        }
        protected override void OnTextChanged(EventArgs e) { Invalidate(); base.OnTextChanged(e); }
        protected override void Gambar(Graphics g)
        {
            Rectangle r = new Rectangle(2, 2, Width - 5, Height - 5);
            bool isi = utama && Enabled;
            using (GraphicsPath p = Gaya.Bulat(r, Gaya.S(10)))
            {
                if (isi) Gaya.Isi(g, p, hover ? Color.FromArgb(222, 222, 226) : Gaya.Teks);
                else
                {
                    if (Panel.Height == 0) Gaya.Alas(g, p);
                    if (hover && Enabled) using (Brush b = new SolidBrush(Gaya.Sorot)) g.FillPath(b, p);
                    Gaya.Lembar(g, p, Cincin ? 255 : Enabled ? Gaya.GarisTombol : Gaya.GarisTipis, 3, Enabled);
                }
                if (isi && Cincin) using (GraphicsPath d = Gaya.Bulat(Rectangle.Inflate(r, -Gaya.S(3), -Gaya.S(3)), Gaya.S(7)))
                    using (Pen pn = new Pen(Gaya.Gelap, Gaya.S(1))) g.DrawPath(pn, d);
            }
            Gaya.Tulis(g, Text, huruf, r, isi ? Gaya.Gelap : Enabled ? Gaya.Teks : Gaya.Pudar, TextFormatFlags.HorizontalCenter);
        }
    }

    // Panel menu di kiri.
    class Sisi : Lapisan
    {
        protected override void Gambar(Graphics g) { Gaya.Panel(g, new Rectangle(1, 1, Width - 3, Height - 3)); }
    }

    class Kepala : Lapisan
    {
        string baris1 = "", label = "", nilai = "";
        readonly Font fJudul = Aksara.Buat(true, 14f);
        readonly Font fTeks = Aksara.Buat(false, 9.5f);
        readonly Font fNilai = Aksara.Buat(true, 9.5f);
        public int BatasKanan;
        readonly Ikon ikon;
        readonly string judul;

        public Kepala(Ikon ikon, string judul) { this.ikon = ikon; this.judul = judul; }
        public void Isi(string b1, string lbl, string nl)
        {
            baris1 = b1; label = lbl; nilai = nl;
            AccessibleName = b1 + ". " + lbl + nl;
            Invalidate();
        }
        protected override void Gambar(Graphics g)
        {
            Gaya.Panel(g, new Rectangle(1, 1, Width - 3, Height - 3));
            int k = Gaya.S(52), kiri = Gaya.S(18);
            Gaya.KotakIkon(g, ikon, new Rectangle(kiri, (Height - k) / 2, k, k), false);
            int x = kiri + k + Gaya.S(18), y = (Height - Gaya.S(68)) / 2, w = BatasKanan - x;
            TextFormatFlags el = Gaya.Baris | TextFormatFlags.EndEllipsis;
            Gaya.Tulis(g, judul, fJudul, new Rectangle(x, y, w, Gaya.S(28)), Gaya.Teks, el);
            Gaya.Tulis(g, baris1, fTeks, new Rectangle(x, y + Gaya.S(28), w, Gaya.S(20)), Gaya.Teks, el);
            int lw = label.Length == 0 ? 0 : Gaya.Lebar(g, label, fTeks) + Gaya.S(5);
            Gaya.Tulis(g, label, fTeks, new Rectangle(x, y + Gaya.S(48), w, Gaya.S(20)), Gaya.Teks, el);
            Gaya.Tulis(g, nilai, fNilai, new Rectangle(x + lw, y + Gaya.S(48), w - lw, Gaya.S(20)), Gaya.Teks, el);
        }
    }

    // Pita di bawah kepala, hanya muncul kalau aplikasi berjalan tanpa izin administrator.
    class Pita : Lapisan
    {
        public readonly Tombol Tombol = new Tombol("Run as admin", false);
        readonly Font f = Aksara.Buat(false, 9.5f);
        public Pita() { Controls.Add(Tombol); }
        protected override void Gambar(Graphics g)
        {
            Gaya.Panel(g, new Rectangle(1, 1, Width - 3, Height - 3));
            int k = Gaya.S(20), x = Gaya.S(18);
            Gaya.GambarIkon(g, Ikon.Peringatan, new Rectangle(x, (Height - k) / 2, k, k), Gaya.Teks);
            x += k + Gaya.S(12);
            Gaya.Tulis(g, "Some locations need administrator access.", f,
                new Rectangle(x, 0, Tombol.Left - x, Height), Gaya.Teks, Gaya.Baris | TextFormatFlags.EndEllipsis);
        }
    }

    // Kartu tindakan di paling bawah: bukan pembersih, jadi tidak ikut "Select all".
    class KartuExplorer : Lapisan
    {
        public readonly Tombol Tombol = new Tombol("Restart", false);
        readonly Font fNama = Aksara.Buat(true, 11f);
        readonly Font fKet = Aksara.Buat(false, 9.5f);
        public KartuExplorer()
        {
            Tombol.AccessibleName = "Restart File Explorer";
            Controls.Add(Tombol);
        }
        protected override void Gambar(Graphics g)
        {
            Gaya.Panel(g, new Rectangle(1, 1, Width - 3, Height - 3));
            int k = Gaya.S(40), kiri = Gaya.S(18), x = kiri + k + Gaya.S(18), y = (Height - Gaya.S(43)) / 2;
            Gaya.KotakIkon(g, Ikon.Explorer, new Rectangle(kiri, (Height - k) / 2, k, k), false);
            int w = Tombol.Left - Gaya.S(12) - x;
            TextFormatFlags el = Gaya.Baris | TextFormatFlags.EndEllipsis;
            Gaya.Tulis(g, "Restart File Explorer", fNama, new Rectangle(x, y, w, Gaya.S(23)), Gaya.Teks, el);
            Gaya.Tulis(g, "Fixes a stuck taskbar or desktop. Open folder windows will close.", fKet,
                new Rectangle(x, y + Gaya.S(23), w, Gaya.S(20)), Gaya.Teks, el);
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

    // Scrollbar tipis, dipakai daftar pembersih dan daftar program.
    class Gulir : Lapisan
    {
        int total, tampak, nilai, pegang = -1;
        bool hover;
        public event EventHandler Berubah;
        public int Nilai { get { return nilai; } set { Setel(value); } }
        public int Langkah = 40;

        public void Ukur(int total, int tampak)
        {
            this.total = total; this.tampak = tampak;
            Visible = total > tampak;
            Setel(nilai);
            Invalidate();
        }
        void Setel(int n)
        {
            n = Math.Max(0, Math.Min(Math.Max(0, total - tampak), n));
            if (n == nilai) return;
            nilai = n;
            Invalidate();
            if (Berubah != null) Berubah(this, EventArgs.Empty);
        }
        public void Roda(MouseEventArgs e)
        {
            HandledMouseEventArgs h = e as HandledMouseEventArgs;
            if (h != null) h.Handled = true;
            int b = SystemInformation.MouseWheelScrollLines;
            Setel(nilai - (int)Math.Round(e.Delta / 120.0 * (b < 0 ? tampak : b * Langkah / 2.0)));
        }
        int Panjang { get { return Math.Max(Gaya.S(28), (int)((long)Height * tampak / Math.Max(1, total))); } }
        int Atas { get { return total <= tampak ? 0 : (int)((long)(Height - Panjang) * nilai / (total - tampak)); } }
        void Ke(int atas) { if (Height > Panjang) Setel((int)((long)atas * (total - tampak) / (Height - Panjang))); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            if (e.Y < Atas) Setel(nilai - tampak);
            else if (e.Y > Atas + Panjang) Setel(nilai + tampak);
            else pegang = e.Y - Atas;
        }
        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); if (pegang >= 0) Ke(e.Y - pegang); }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); pegang = -1; }
        protected override void OnMouseWheel(MouseEventArgs e) { base.OnMouseWheel(e); Roda(e); }
        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = false; Invalidate(); }
        protected override void Gambar(Graphics g)
        {
            int l = Gaya.S(hover ? 8 : 5);
            using (GraphicsPath p = Gaya.Bulat(new Rectangle((Width - l) / 2, Atas + 1, l, Panjang - 3), l / 2))
            {
                using (Brush b = new SolidBrush(Color.FromArgb(200, 255, 255, 255))) g.FillPath(b, p);
                using (Pen n = new Pen(Color.FromArgb(60, 0, 0, 0))) g.DrawPath(n, p);
            }
        }
    }

    class Daftar : Lapisan
    {
        public readonly List<BarisTarget> Baris = new List<BarisTarget>();
        readonly Gulir gulir = new Gulir();
        public Daftar()
        {
            gulir.Berubah += delegate { Letakkan(); Update(); };
            Controls.Add(gulir);
        }
        static int Tinggi { get { return Gaya.S(76); } }
        public void Tambah(BarisTarget b)
        {
            b.Urutan = Baris.Count;
            Baris.Add(b); Controls.Add(b);
            foreach (BarisTarget x in Baris) x.Jumlah = Baris.Count;
            b.GotFocus += delegate
            {
                if (b.Top < 0) gulir.Nilai += b.Top;
                else if (b.Bottom > Height) gulir.Nilai += b.Bottom - Height;
            };
        }
        public int TinggiIsi { get { return Baris.Count * Tinggi; } }
        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            gulir.SetBounds(Width - Gaya.S(12), 0, Gaya.S(12), Height);
            gulir.Ukur(TinggiIsi, Height);
            Letakkan();
        }
        void Letakkan()
        {
            int w = Width - (TinggiIsi > Height ? Gaya.S(18) : 0);
            for (int i = 0; i < Baris.Count; i++) Baris[i].SetBounds(0, i * Tinggi - gulir.Nilai, w, Tinggi);
        }
        protected override void OnMouseWheel(MouseEventArgs e) { base.OnMouseWheel(e); if (gulir.Visible) gulir.Roda(e); }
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

    // Daftar program: judul kolom, baris, pilihan, dan keyboard digambar serta diurus sendiri.
    class Tabel : Lapisan
    {
        static readonly string[] Judul = { "Name", "Publisher", "Installed On", "Size", "Version" };
        readonly int[] lebar = new int[5];
        readonly Gulir gulir = new Gulir();
        readonly Font fJudul = Aksara.Buat(true, 9.25f);
        readonly Font f = Aksara.Buat(false, 9.5f);
        readonly Font fPilih = Aksara.Buat(true, 9.5f);
        List<Aplikasi> isi = new List<Aplikasi>();
        int pilih = -1, sorot = -1;
        string ketikan = ""; DateTime waktuKetik;
        public int KolomUrut; public bool Turun;
        public event EventHandler PilihanBerubah, Dijalankan, UrutanBerubah;

        public Tabel()
        {
            SetStyle(ControlStyles.Selectable, true);
            TabStop = true;
            AccessibleRole = AccessibleRole.List;
            gulir.Langkah = TinggiBaris;
            gulir.Berubah += delegate { Invalidate(); };
            Controls.Add(gulir);
            Nama();
        }
        protected override Rectangle Panel { get { return new Rectangle(-Gaya.S(4), -Gaya.S(4), Width + Gaya.S(8), Height + Gaya.S(8)); } }
        static int TinggiJudul { get { return Gaya.S(36); } }
        static int TinggiBaris { get { return Gaya.S(40); } }

        public Aplikasi Terpilih { get { return pilih < 0 || pilih >= isi.Count ? null : isi[pilih]; } }

        public void Isi(List<Aplikasi> l, string id)
        {
            isi = l; pilih = -1; sorot = -1;
            for (int i = 0; i < l.Count && id != null; i++) if (l[i].Id == id) { pilih = i; break; }
            Ukur();
            if (pilih >= 0) Tampakkan();
            Nama();
            Invalidate();
            if (PilihanBerubah != null) PilihanBerubah(this, EventArgs.Empty);
        }

        void Nama()
        {
            Aplikasi a = Terpilih;
            AccessibleName = a == null ? "Installed programs" : "Installed programs, " + a.Nama + ", " + (pilih + 1) + " of " + isi.Count;
            if (IsHandleCreated) AccessibilityNotifyClients(AccessibleEvents.NameChange, -1);
        }

        void Pilih(int i)
        {
            i = Math.Max(-1, Math.Min(isi.Count - 1, i));
            if (i == pilih) return;
            pilih = i;
            Tampakkan();
            Nama();
            Invalidate();
            if (PilihanBerubah != null) PilihanBerubah(this, EventArgs.Empty);
        }

        void Tampakkan()
        {
            if (pilih < 0) return;
            int y = pilih * TinggiBaris, h = Height - TinggiJudul;
            if (y < gulir.Nilai) gulir.Nilai = y;
            else if (y + TinggiBaris > gulir.Nilai + h) gulir.Nilai = y + TinggiBaris - h;
        }

        void Ukur()
        {
            int h = Math.Max(1, Height - TinggiJudul);
            gulir.SetBounds(Width - Gaya.S(14), TinggiJudul + Gaya.S(2), Gaya.S(12), Math.Max(1, h - Gaya.S(4)));
            gulir.Ukur(isi.Count * TinggiBaris, h);
            int w = Width - (isi.Count * TinggiBaris > h ? Gaya.S(16) : 0);
            lebar[2] = Gaya.S(112); lebar[3] = Gaya.S(92); lebar[4] = Gaya.S(128);
            int sisa = Math.Max(Gaya.S(240), w - lebar[2] - lebar[3] - lebar[4]);
            lebar[0] = sisa * 60 / 100; lebar[1] = sisa - lebar[0];
        }
        protected override void OnResize(EventArgs e) { base.OnResize(e); Ukur(); }

        static string Teks(Aplikasi a, int k)
        {
            switch (k)
            {
                case 0: return a.Nama;
                case 1: return a.Penerbit;
                case 2: return a.Tanggal == null ? "" : a.Tanggal.Value.ToString("d MMM yyyy", CultureInfo.InvariantCulture);
                case 3: return a.Ukuran < 0 ? "" : Gaya.Ukuran(a.Ukuran);
                default: return a.Versi;
            }
        }

        int BarisDi(int y)
        {
            if (y < TinggiJudul) return -1;
            int i = (y - TinggiJudul + gulir.Nilai) / TinggiBaris;
            return i < isi.Count ? i : -1;
        }
        int KolomDi(int x) { int s = 0; for (int i = 0; i < 5; i++) { s += lebar[i]; if (x < s) return i; } return -1; }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            Focus();
            base.OnMouseDown(e);
            if (e.Y < TinggiJudul)
            {
                int k = KolomDi(e.X);
                if (k < 0 || e.Button != MouseButtons.Left) return;
                Turun = k == KolomUrut && !Turun;
                KolomUrut = k;
                if (UrutanBerubah != null) UrutanBerubah(this, EventArgs.Empty);
                Invalidate();
                return;
            }
            Pilih(BarisDi(e.Y));
        }
        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            if (e.Button == MouseButtons.Left && BarisDi(e.Y) >= 0 && Dijalankan != null) Dijalankan(this, EventArgs.Empty);
        }
        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); Sorot(BarisDi(e.Y)); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); Sorot(-1); }
        void Sorot(int i) { if (i != sorot) { sorot = i; Invalidate(); } }
        protected override void OnMouseWheel(MouseEventArgs e) { base.OnMouseWheel(e); if (gulir.Visible) gulir.Roda(e); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        protected override void OnChangeUICues(UICuesEventArgs e) { base.OnChangeUICues(e); Invalidate(); }

        protected override bool IsInputKey(Keys k)
        {
            return k == Keys.Up || k == Keys.Down || k == Keys.PageUp || k == Keys.PageDown || k == Keys.Home || k == Keys.End || base.IsInputKey(k);
        }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            int hal = Math.Max(1, (Height - TinggiJudul) / TinggiBaris - 1);
            switch (e.KeyCode)
            {
                case Keys.Up: Pilih(Math.Max(0, pilih - 1)); break;
                case Keys.Down: Pilih(pilih + 1); break;
                case Keys.PageUp: Pilih(Math.Max(0, pilih - hal)); break;
                case Keys.PageDown: Pilih(pilih + hal); break;
                case Keys.Home: Pilih(0); break;
                case Keys.End: Pilih(isi.Count - 1); break;
                case Keys.Enter: if (Terpilih != null && Dijalankan != null) Dijalankan(this, EventArgs.Empty); break;
                default: return;
            }
            e.Handled = true;
        }
        // Mengetik huruf melompat ke program yang namanya berawalan itu.
        protected override void OnKeyPress(KeyPressEventArgs e)
        {
            base.OnKeyPress(e);
            if (char.IsControl(e.KeyChar) || isi.Count == 0) return;
            if ((DateTime.Now - waktuKetik).TotalSeconds > 1) ketikan = "";
            waktuKetik = DateTime.Now;
            ketikan += e.KeyChar;
            int mulai = Math.Max(0, pilih) + (ketikan.Length == 1 && pilih >= 0 ? 1 : 0);
            for (int n = 0; n < isi.Count; n++)
            {
                int i = (mulai + n) % isi.Count;
                if (isi[i].Nama.StartsWith(ketikan, StringComparison.CurrentCultureIgnoreCase)) { Pilih(i); break; }
            }
            e.Handled = true;
        }

        protected override void Gambar(Graphics g)
        {
            int pad = Gaya.S(14), x = 0, tj = TinggiJudul;
            TextFormatFlags el = Gaya.Baris | TextFormatFlags.EndEllipsis;
            for (int k = 0; k < 5; k++)
            {
                bool urut = k == KolomUrut;
                int panah = urut ? Gaya.S(16) : 0;
                Rectangle t = new Rectangle(x + pad, 0, lebar[k] - pad - Gaya.S(4) - panah, tj);
                if (k == 3) t.Width = lebar[k] - pad - Gaya.S(10) - panah;
                Gaya.Tulis(g, Judul[k], fJudul, t, Gaya.Teks, el | (k == 3 ? TextFormatFlags.Right : TextFormatFlags.Left));
                if (urut)
                {
                    float ax = k == 3 ? t.Right + Gaya.S(9) : t.X + Gaya.Lebar(g, Judul[k], fJudul) + Gaya.S(11), ay = tj / 2f, u = Gaya.S(4), a = Turun ? 1 : -1;
                    using (Pen p = new Pen(Gaya.Teks, 1.6f * Gaya.Skala))
                        g.DrawLines(p, new PointF[] { new PointF(ax - u, ay - a * u / 2), new PointF(ax, ay + a * u / 2), new PointF(ax + u, ay - a * u / 2) });
                }
                x += lebar[k];
            }
            using (Pen p = new Pen(Color.FromArgb(Gaya.GarisPanel, 255, 255, 255))) g.DrawLine(p, 0, tj - 1, Width, tj - 1);

            int w = lebar[0] + lebar[1] + lebar[2] + lebar[3] + lebar[4];
            g.SetClip(new Rectangle(0, tj, Width, Math.Max(0, Height - tj)));
            for (int i = Math.Max(0, gulir.Nilai / TinggiBaris); i < isi.Count; i++)
            {
                int y = tj + i * TinggiBaris - gulir.Nilai;
                if (y >= Height) break;
                Aplikasi a = isi[i];
                bool ya = i == pilih;
                Rectangle r = new Rectangle(Gaya.S(4), y + Gaya.S(2), w - Gaya.S(8), TinggiBaris - Gaya.S(4));
                if (ya || i == sorot)
                    using (GraphicsPath p = Gaya.Bulat(r, Gaya.S(8)))
                    using (Brush b = new SolidBrush(ya ? Gaya.Teks : Gaya.Sorot)) g.FillPath(b, p);
                if (ya && Focused && ShowFocusCues)
                    using (GraphicsPath p = Gaya.Bulat(Rectangle.Inflate(r, -Gaya.S(3), -Gaya.S(3)), Gaya.S(6)))
                    using (Pen n = new Pen(Gaya.Gelap, Gaya.S(1))) g.DrawPath(n, p);
                if (!ya && i != pilih - 1)
                    using (Pen p = new Pen(Color.FromArgb(38, 255, 255, 255))) g.DrawLine(p, pad, y + TinggiBaris - 1, w - pad, y + TinggiBaris - 1);
                Color c = ya ? Gaya.Gelap : Gaya.Teks;
                x = 0;
                for (int k = 0; k < 5; k++)
                {
                    int tx = x + pad;
                    if (k == 0)
                    {
                        int s = Gaya.S(24);
                        Rectangle ik = new Rectangle(tx, y + (TinggiBaris - s) / 2, s, s);
                        if (a.Gambar != null)
                        {
                            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                            g.DrawImage(a.Gambar, ik);
                        }
                        else Gaya.GambarIkon(g, Ikon.Program, Rectangle.Inflate(ik, -Gaya.S(2), -Gaya.S(2)), c);
                        tx += s + Gaya.S(10);
                    }
                    Gaya.Tulis(g, Teks(a, k), ya ? fPilih : f, new Rectangle(tx, y, x + lebar[k] - Gaya.S(k == 3 ? 10 : 4) - tx, TinggiBaris), c,
                        el | (k == 3 ? TextFormatFlags.Right : TextFormatFlags.Left));
                    x += lebar[k];
                }
            }
            g.ResetClip();
            if (isi.Count == 0 && Kosong != null)
                Gaya.Tulis(g, Kosong, f, new Rectangle(pad, tj + Gaya.S(10), Width - 2 * pad, Gaya.S(28)), Gaya.Teks, el);
        }
        public string Kosong;
    }

    // Kotak cari. Mengetiknya lewat TextBox asli yang disembunyikan, tulisannya digambar sendiri supaya ikut bening.
    class KotakCari : Lapisan
    {
        public readonly TextBox Isi = new TextBox();
        readonly Font f = Aksara.Buat(false, 10f);
        readonly System.Windows.Forms.Timer kedip = new System.Windows.Forms.Timer();
        bool nyala;
        int geser;
        public KotakCari()
        {
            Cursor = Cursors.IBeam;
            Isi.BorderStyle = BorderStyle.None;
            Isi.AccessibleName = "Search programs";
            Isi.TextChanged += delegate { Nyalakan(); };
            Isi.GotFocus += delegate { kedip.Start(); Nyalakan(); };
            Isi.LostFocus += delegate { kedip.Stop(); nyala = false; Invalidate(); };
            Isi.KeyDown += delegate(object o, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Escape) { Isi.Text = ""; e.Handled = e.SuppressKeyPress = true; }
                if (e.KeyCode == Keys.A && e.Control) { Isi.SelectAll(); e.Handled = e.SuppressKeyPress = true; }
                if (IsHandleCreated) BeginInvoke(new MethodInvoker(Nyalakan));
            };
            kedip.Interval = Math.Max(200, SystemInformation.CaretBlinkTime);
            kedip.Tick += delegate { nyala = !nyala; Invalidate(); };
            Controls.Add(Isi);
        }
        void Nyalakan() { nyala = Isi.Focused; Invalidate(); }
        public void Mulai() { Isi.Focus(); Isi.SelectAll(); Invalidate(); }
        int X0 { get { return Gaya.S(40); } }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            Isi.Focus();
            // Kursor ditaruh di huruf terdekat dengan titik klik.
            int di = Isi.TextLength;
            using (Graphics g = CreateGraphics())
                for (int i = 0; i < Isi.TextLength; i++)
                    if (X0 - geser + (Gaya.Lebar(g, Isi.Text.Substring(0, i), f) + Gaya.Lebar(g, Isi.Text.Substring(0, i + 1), f)) / 2 >= e.X) { di = i; break; }
            Isi.Select(di, 0);
            Nyalakan();
        }
        protected override void OnMouseDoubleClick(MouseEventArgs e) { base.OnMouseDoubleClick(e); Mulai(); }
        protected override void OnResize(EventArgs e) { base.OnResize(e); Isi.SetBounds(-200, 0, 100, Isi.PreferredHeight); }
        protected override void Gambar(Graphics g)
        {
            using (GraphicsPath p = Gaya.Bulat(new Rectangle(2, 2, Width - 5, Height - 5), Gaya.S(10))) { Gaya.Alas(g, p); Gaya.Lembar(g, p, Isi.Focused ? 255 : Gaya.GarisTombol, 3, true); }
            int k = Gaya.S(18);
            Gaya.GambarIkon(g, Ikon.Cari, new Rectangle(Gaya.S(13), (Height - k) / 2, k, k), Gaya.Teks);
            string s = Isi.Text;
            int x0 = X0, w = Width - x0 - Gaya.S(12);
            if (s.Length == 0) { geser = 0; if (!Isi.Focused) Gaya.Tulis(g, "Search programs", f, new Rectangle(x0, 0, w, Height), Gaya.Teks, Gaya.Baris); }
            int a = Isi.SelectionStart, b = a + Isi.SelectionLength;
            int xa = Gaya.Lebar(g, s.Substring(0, a), f), xb = Gaya.Lebar(g, s.Substring(0, b), f);
            if (xb - geser > w) geser = xb - w;
            if (xa - geser < 0) geser = xa;
            g.SetClip(new Rectangle(x0 - Gaya.S(2), 0, w + Gaya.S(4), Height));
            if (b > a && Isi.Focused) using (Brush h = new SolidBrush(Color.FromArgb(110, 255, 255, 255)))
                g.FillRectangle(h, x0 + xa - geser, Gaya.S(9), xb - xa, Height - Gaya.S(18));
            Gaya.Tulis(g, s, f, new Rectangle(x0 - geser, 0, Gaya.Lebar(g, s, f) + 4, Height), Gaya.Teks, Gaya.Baris);
            if (nyala && a == b) using (Pen p = new Pen(Gaya.Teks, Gaya.S(1))) g.DrawLine(p, x0 + xa - geser, Gaya.S(11), x0 + xa - geser, Height - Gaya.S(12));
            g.ResetClip();
        }
    }

    class WarnaMenu : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground { get { return Gaya.Menu; } }
        public override Color ImageMarginGradientBegin { get { return Gaya.Menu; } }
        public override Color ImageMarginGradientMiddle { get { return Gaya.Menu; } }
        public override Color ImageMarginGradientEnd { get { return Gaya.Menu; } }
        public override Color MenuBorder { get { return Gaya.MenuTepi; } }
        public override Color MenuItemBorder { get { return Gaya.MenuSorot; } }
        public override Color MenuItemSelected { get { return Gaya.MenuSorot; } }
        public override Color MenuItemSelectedGradientBegin { get { return Gaya.MenuSorot; } }
        public override Color MenuItemSelectedGradientEnd { get { return Gaya.MenuSorot; } }
    }

    class HalamanProgram : Lapisan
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
            kepala.Controls.Add(hapus); kepala.Controls.Add(ubah); kepala.Controls.Add(perbaiki);
            Controls.Add(kepala); Controls.Add(cari); Controls.Add(update); Controls.Add(fitur); Controls.Add(Tabel);
            Tabel.PilihanBerubah += delegate { AturTombol(); };
            Tabel.Dijalankan += delegate { if (hapus.Enabled) Hapus(); };
            Tabel.UrutanBerubah += delegate { Susun(); };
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

        Aplikasi Terpilih() { return Tabel.Terpilih; }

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
            Tabel.Kosong = semua.Count == 0 ? null : "No programs match your search.";
            Tabel.Isi(l, id);
            AturTombol();
            kepala.Isi("Pick a program, then choose what to do with it.", kata.Length == 0 ? "Installed:" : "Found:",
                Gaya.Ribuan(l.Count) + (l.Count == 1 ? " program" : " programs") + (total > 0 ? ", " + Gaya.Ukuran(total) : ""));
        }

        protected override void Gambar(Graphics g) { Gaya.Panel(g, Rectangle.Inflate(Tabel.Bounds, Gaya.S(4), Gaya.S(4))); }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            int m = Gaya.S(16), w = Width - m - Gaya.S(10), bh = Gaya.S(44), a = Gaya.S(2);
            if (w < Gaya.S(200) || Height < Gaya.S(200)) return;
            kepala.SetBounds(m, a, w, Gaya.S(96));
            int x = w - Gaya.S(18), by = (kepala.Height - bh) / 2;
            Tombol[] urut = { hapus, ubah, perbaiki };
            int[] lebar = { Gaya.S(140), Gaya.S(92), Gaya.S(92) };
            for (int i = 0; i < 3; i++) { x -= lebar[i]; urut[i].SetBounds(x, by, lebar[i], bh); x -= Gaya.S(6); }
            kepala.BatasKanan = x - Gaya.S(6);
            int y = kepala.Bottom + Gaya.S(10);
            fitur.SetBounds(m + w - Gaya.S(144), y, Gaya.S(144), bh);
            update.SetBounds(fitur.Left - Gaya.S(6) - Gaya.S(140), y, Gaya.S(140), bh);
            cari.SetBounds(m, y, Math.Max(Gaya.S(120), update.Left - Gaya.S(6) - m), bh);
            y += bh + Gaya.S(10);
            int t = Gaya.S(5);
            Tabel.SetBounds(m + t, y + t, w - 2 * t, Math.Max(Gaya.S(80), Height - y - Gaya.S(10) - 2 * t));
            Invalidate();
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

    // 100 = jernih penuh, makin kecil makin gelap (bukan makin keruh).
    class Penggeser : Interaktif
    {
        const int Maks = 100;
        public int Nilai = 75;
        public event EventHandler Berubah;
        readonly Font f = Aksara.Buat(false, 9f);

        public Penggeser()
        {
            AccessibleRole = AccessibleRole.Slider;
            object o = Gaya.BacaSetelan("Clarity");
            if (o is int) Nilai = Math.Max(0, Math.Min(Maks, (int)o));
            Terapkan();
        }

        void Terapkan()
        {
            int gelap = Maks - Nilai;
            Gaya.Dasar = Color.FromArgb(34 + gelap * 196 / Maks, 0, 0, 0);
            Gaya.Kelam = Color.FromArgb(118 + gelap * 72 / Maks, 0, 0, 0);
            AccessibleName = "Transparency " + Nilai + "%";
        }

        void Setel(int n)
        {
            n = Math.Max(0, Math.Min(Maks, n));
            if (n == Nilai) return;
            Nilai = n;
            Terapkan();
            Invalidate();
            if (Berubah != null) Berubah(this, EventArgs.Empty);
        }

        int Kiri { get { return Gaya.S(12); } }
        int Panjang { get { return Math.Max(1, Width - Gaya.S(24)); } }
        void Dari(int x) { Setel((int)Math.Round((x - Kiri) * (double)Maks / Panjang)); }

        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); if (e.Button == MouseButtons.Left) Dari(e.X); }
        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); if (e.Button == MouseButtons.Left) Dari(e.X); }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); Gaya.SimpanSetelan("Clarity", Nilai); }
        protected override bool IsInputKey(Keys k) { return k == Keys.Left || k == Keys.Right || base.IsInputKey(k); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Left || e.KeyCode == Keys.Right)
            {
                Setel(Nilai + (e.KeyCode == Keys.Right ? 5 : -5));
                Gaya.SimpanSetelan("Clarity", Nilai);
                e.Handled = true;
            }
            base.OnKeyDown(e);
        }

        protected override void Gambar(Graphics g)
        {
            Rectangle t = new Rectangle(Kiri, 0, Panjang, Gaya.S(24));
            Gaya.Tulis(g, "Transparency", f, t, Gaya.Teks, Gaya.Baris);
            Gaya.Tulis(g, Nilai + "%", f, t, Gaya.Teks, Gaya.Baris | TextFormatFlags.Right);
            int h = Gaya.S(4), y = Gaya.S(36), d = Gaya.S(16), x = Kiri + d / 2 + (Panjang - d) * Nilai / Maks;
            using (GraphicsPath p = Gaya.Bulat(new Rectangle(Kiri, y - h / 2, Panjang, h), h / 2))
            {
                using (Pen n = new Pen(Color.FromArgb(40, 0, 0, 0), 2)) g.DrawPath(n, p);
                using (Brush b = new SolidBrush(Color.FromArgb(120, 255, 255, 255))) g.FillPath(b, p);
            }
            using (Brush b = new SolidBrush(Color.FromArgb(60, 0, 0, 0))) g.FillEllipse(b, x - d / 2 - 1, y - d / 2, d + 2, d + 2);
            using (Brush b = new SolidBrush(Gaya.Teks)) g.FillEllipse(b, x - d / 2, y - d / 2, d, d);
            if (Cincin) using (Pen pn = new Pen(Gaya.Teks, Gaya.S(1))) g.DrawEllipse(pn, x - d / 2 - Gaya.S(3), y - d / 2 - Gaya.S(3), d + Gaya.S(6), d + Gaya.S(6));
        }
    }

    // Apa yang ada di belakang jendela dibuat buram, supaya tulisan lebih mudah dibaca.
    class SakelarBlur : Interaktif
    {
        public bool Nyala;
        public event EventHandler Berubah;
        readonly Font f = Aksara.Buat(false, 9f);
        public SakelarBlur()
        {
            AccessibleRole = AccessibleRole.CheckButton;
            object o = Gaya.BacaSetelan("GlassBlur");
            Nyala = o is int && (int)o != 0;
            AccessibleName = Nyala ? "Blur, on" : "Blur, off";
        }
        protected override void OnClick(EventArgs e)
        {
            base.OnClick(e);
            Nyala = !Nyala;
            AccessibleName = Nyala ? "Blur, on" : "Blur, off";
            Gaya.SimpanSetelan("GlassBlur", Nyala ? 1 : 0);
            Invalidate();
            if (Berubah != null) Berubah(this, EventArgs.Empty);
        }
        protected override void Gambar(Graphics g)
        {
            int sw = Gaya.S(38), sh = Gaya.S(22), x = Gaya.S(12);
            Gaya.Tulis(g, "Blur", f, new Rectangle(x, 0, Width - 2 * x - sw, Height), Gaya.Teks, Gaya.Baris);
            Gaya.Sakelar(g, new Rectangle(Width - x - sw, (Height - sh) / 2, sw, sh), Nyala, Cincin);
        }
    }

    // ------------------------------------------------------------- menu kiri
    class ItemMenu : Interaktif
    {
        readonly Ikon ikon;
        bool aktif;
        readonly Font huruf = Aksara.Buat(true, 9.75f);
        public ItemMenu(Ikon ikon, string teks)
        {
            this.ikon = ikon; Text = teks;
            AccessibleRole = AccessibleRole.PageTab;
        }
        public bool Aktif
        {
            get { return aktif; }
            set { aktif = value; AccessibleName = Text + (value ? ", current page" : ""); Invalidate(); }
        }
        protected override void Gambar(Graphics g)
        {
            using (GraphicsPath p = Gaya.Bulat(new Rectangle(2, 2, Width - 5, Height - 5), Gaya.S(10)))
            {
                if (hover) using (Brush b = new SolidBrush(Gaya.Sorot)) g.FillPath(b, p);
                if (aktif || Cincin) Gaya.Lembar(g, p, Cincin ? 255 : 120, 3, aktif);
            }
            int k = Gaya.S(20);
            Gaya.GambarIkon(g, ikon, new Rectangle(Gaya.S(13), (Height - k) / 2, k, k), Gaya.Teks);
            Gaya.Tulis(g, Text, huruf, new Rectangle(Gaya.S(44), 0, Width - Gaya.S(48), Height), Gaya.Teks, Gaya.Baris | TextFormatFlags.EndEllipsis);
        }
    }

    // Tombol kecil di kanan atas: 0 = minimize, 1 = maximize, 2 = close.
    class TombolJendela : Interaktif
    {
        readonly int jenis;
        public TombolJendela(int jenis)
        {
            this.jenis = jenis;
            TabStop = false;
            SetStyle(ControlStyles.Selectable, false);
            Cursor = Cursors.Default;
            AccessibleRole = AccessibleRole.PushButton;
            AccessibleName = jenis == 0 ? "Minimize" : jenis == 1 ? "Maximize" : "Close";
        }
        protected override void Gambar(Graphics g)
        {
            bool tutup = jenis == 2 && hover;
            if (hover)
                using (GraphicsPath p = Gaya.Bulat(new Rectangle(Gaya.S(3), Gaya.S(3), Width - Gaya.S(6), Height - Gaya.S(6)), Gaya.S(7)))
                using (Brush b = new SolidBrush(tutup ? Gaya.Teks : Color.FromArgb(56, 255, 255, 255))) g.FillPath(b, p);
            int u = Gaya.S(10), x = (Width - u) / 2, y = (Height - u) / 2;
            if (!tutup) Garis(g, Color.FromArgb(70, 0, 0, 0), 3.4f, x, y, u);
            Garis(g, tutup ? Gaya.Gelap : Gaya.Teks, 1.2f, x, y, u);
        }
        void Garis(Graphics g, Color c, float t, int x, int y, int u)
        {
            Form f = FindForm();
            using (Pen p = new Pen(c, t * Gaya.Skala))
                if (jenis == 0) g.DrawLine(p, x, y + u / 2f, x + u, y + u / 2f);
                else if (jenis == 2) { g.DrawLine(p, x, y, x + u, y + u); g.DrawLine(p, x + u, y, x, y + u); }
                else if (f != null && f.WindowState == FormWindowState.Maximized)
                {
                    int s = Gaya.S(3);
                    g.DrawRectangle(p, x, y + s, u - s, u - s);
                    g.DrawLines(p, new Point[] { new Point(x + s, y + s), new Point(x + s, y), new Point(x + u, y), new Point(x + u, y + u - s), new Point(x + u - s, y + u - s) });
                }
                else g.DrawRectangle(p, x, y, u, u);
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
        readonly Lapisan sisi = new Sisi(), pembersih = new Lapisan();
        readonly HalamanProgram program;
        readonly ItemMenu menuPembersih = new ItemMenu(Ikon.Sapu, "Cleaner"), menuProgram = new ItemMenu(Ikon.Program, "Uninstall a program");
        readonly Penggeser transparan = new Penggeser();
        readonly SakelarBlur blur = new SakelarBlur();
        readonly TombolJendela kecil = new TombolJendela(0), besar = new TombolJendela(1), tutup = new TombolJendela(2);
        readonly Font fJudul = Aksara.Buat(false, 9f);
        bool tepiWindows;
        bool sibuk, tutupSetelahSelesai;

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr h, int atribut, ref int nilai, int ukuran);
        [StructLayout(LayoutKind.Sequential)]
        struct Belakang { public int bendera; public bool nyala; public IntPtr wilayah; public bool maksimal; }
        [StructLayout(LayoutKind.Sequential)]
        struct Aksen { public int keadaan, bendera, warna, animasi; }
        [StructLayout(LayoutKind.Sequential)]
        struct DataAksen { public int atribut; public IntPtr data; public IntPtr ukuran; }
        [StructLayout(LayoutKind.Sequential)]
        struct Kotak { public int kiri, atas, kanan, bawah; }
        [DllImport("dwmapi.dll")]
        static extern int DwmEnableBlurBehindWindow(IntPtr h, ref Belakang b);
        [DllImport("user32.dll")]
        static extern int SetWindowCompositionAttribute(IntPtr h, ref DataAksen d);
        [DllImport("gdi32.dll")]
        static extern IntPtr CreateRectRgn(int a, int b, int c, int d);
        [DllImport("gdi32.dll")]
        static extern bool DeleteObject(IntPtr o);
        [DllImport("user32.dll")]
        static extern int GetWindowLongW(IntPtr h, int n);
        [DllImport("user32.dll")]
        static extern int SetWindowLongW(IntPtr h, int n, int nilai);
        [DllImport("user32.dll")]
        static extern bool SetWindowPos(IntPtr h, IntPtr s, int x, int y, int w, int t, uint b);
        [DllImport("user32.dll")]
        static extern bool IsZoomed(IntPtr h);
        [DllImport("user32.dll")]
        static extern int GetSystemMetrics(int n);

        public Jendela(List<Target> target)
        {
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) Gaya.Skala = g.DpiX / 96f;
            AutoScaleMode = AutoScaleMode.None;
            Text = "Refresher";
            FormBorderStyle = FormBorderStyle.None;     // bingkainya dipasang sendiri di OnHandleCreated
            BackColor = Color.Black;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.Opaque | ControlStyles.ResizeRedraw, true);
            program = new HalamanProgram();
            StartPosition = FormStartPosition.CenterScreen;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception) { }

            kepala.Controls.Add(pindai); kepala.Controls.Add(semua); kepala.Controls.Add(bersihkan);
            foreach (Target t in target)
            {
                BarisTarget b = new BarisTarget(t);
                b.PilihanBerubah += delegate { Segarkan(); };
                baris.Add(b); daftar.Tambah(b);
            }
            pembersih.Controls.Add(kepala);
            if (pita != null)
            {
                pembersih.Controls.Add(pita);
                pita.Tombol.Click += delegate { if (!sibuk && Program.BukaSebagaiAdmin(this)) Close(); };
            }
            pembersih.Controls.Add(daftar);
            pembersih.Controls.Add(kartu);
            sisi.Controls.Add(menuPembersih); sisi.Controls.Add(menuProgram); sisi.Controls.Add(blur); sisi.Controls.Add(transparan);
            transparan.Berubah += delegate { Invalidate(true); Update(); };
            blur.Berubah += delegate { Kacakan(); };
            Controls.Add(kecil); Controls.Add(besar); Controls.Add(tutup);
            kecil.Click += delegate { WindowState = FormWindowState.Minimized; };
            besar.Click += delegate { WindowState = WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized; };
            tutup.Click += delegate { Close(); };
            program.Visible = false;
            menuPembersih.Aktif = true;
            Controls.Add(sisi); Controls.Add(pembersih); Controls.Add(program);
            menuPembersih.Click += delegate { Halaman(false); };
            menuProgram.Click += delegate { Halaman(true); };
            kartu.Tombol.Click += delegate { MulaiUlangExplorer(); };

            int tinggi = AtasIsi + Gaya.S(2 + 96 + 10 + (pita == null ? 0 : 60 + 10) + 10 + 68 + 10 + 6) + daftar.TinggiIsi;
            Rectangle area = Screen.PrimaryScreen.WorkingArea;
            Size = new Size(Math.Min(Gaya.S(860) + LebarSisi, area.Width - Gaya.S(40)), Math.Min(tinggi, area.Height - Gaya.S(40)));
            MinimumSize = new Size(Gaya.S(760) + LebarSisi, Gaya.S(480));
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

        static int LebarSisi { get { return Gaya.S(228); } }
        static int AtasIsi { get { return Gaya.S(40); } }       // tinggi bilah judul
        static int Pinggir { get { return Gaya.S(6); } }        // jalur untuk mengubah ukuran jendela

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
            if (m.Msg == 0x83 && m.WParam != IntPtr.Zero)       // WM_NCCALCSIZE: seluruh jendela jadi area kaca
            {
                if (IsZoomed(Handle))
                {
                    Kotak k = (Kotak)Marshal.PtrToStructure(m.LParam, typeof(Kotak));
                    int dx = GetSystemMetrics(32) + GetSystemMetrics(92), dy = GetSystemMetrics(33) + GetSystemMetrics(92);
                    k.kiri += dx; k.kanan -= dx; k.atas += dy; k.bawah -= dy;
                    Marshal.StructureToPtr((object)k, m.LParam, false);
                }
                m.Result = IntPtr.Zero;
                return;
            }
            if (m.Msg == 0x85) { m.Result = IntPtr.Zero; return; }          // WM_NCPAINT: tidak ada bingkai lama
            if (m.Msg == 0x86) { m.LParam = new IntPtr(-1); DefWndProc(ref m); return; }    // WM_NCACTIVATE
            base.WndProc(ref m);
            if (m.Msg == 0x84 && m.Result == new IntPtr(1)) m.Result = new IntPtr(Kena(m.LParam));
        }

        // Pinggir jendela untuk mengubah ukuran, bilah atas untuk menggeser.
        int Kena(IntPtr l)
        {
            int v = unchecked((int)l.ToInt64());
            Point p = PointToClient(new Point((short)(v & 0xffff), (short)(v >> 16)));
            if (WindowState != FormWindowState.Maximized)
            {
                int t = Pinggir, s = Gaya.S(16);
                bool a = p.Y < t, b = p.Y >= ClientSize.Height - t, k = p.X < t, n = p.X >= ClientSize.Width - t;
                if (a || b || k || n)
                {
                    bool kk = p.X < s, kn = p.X >= ClientSize.Width - s, ka = p.Y < s, kb = p.Y >= ClientSize.Height - s;
                    if (ka && kk) return 13;
                    if (ka && kn) return 14;
                    if (kb && kk) return 16;
                    if (kb && kn) return 17;
                    return a ? 12 : b ? 15 : k ? 10 : 11;
                }
            }
            return p.Y < AtasIsi ? 2 : 1;
        }

        // Meminta Windows memakai alpha jendela ini, dengan atau tanpa buram di belakangnya.
        void Kacakan()
        {
            try
            {
                Belakang b = new Belakang();
                b.bendera = 3; b.nyala = true; b.wilayah = CreateRectRgn(0, 0, -1, -1);
                int h = DwmEnableBlurBehindWindow(Handle, ref b);
                DeleteObject(b.wilayah);
                Aksen a = new Aksen();
                a.keadaan = blur.Nyala ? 3 : 0;
                IntPtr p = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(Aksen)));
                try
                {
                    Marshal.StructureToPtr((object)a, p, false);
                    DataAksen d = new DataAksen();
                    d.atribut = 19; d.data = p; d.ukuran = new IntPtr(Marshal.SizeOf(typeof(Aksen)));
                    Program.Catat("kaca: " + h + ", blur " + a.keadaan + ": " + SetWindowCompositionAttribute(Handle, ref d));
                }
                finally { Marshal.FreeHGlobal(p); }
            }
            catch (Exception e) { Program.Catat("kaca tidak tersedia: " + e.Message); }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (ClientSize.Width < 1 || ClientSize.Height < 1 || e.ClipRectangle.Width < 1 || e.ClipRectangle.Height < 1) return;
            using (Kanvas k = new Kanvas(e, ClientSize.Width, ClientSize.Height, Rectangle.Empty))
            {
                Graphics g = k.G;
                int u = Gaya.S(17), x = Gaya.S(28);
                Segar(g, new Rectangle(x, (AtasIsi - u) / 2, u, u));
                Gaya.Tulis(g, "Refresher", fJudul, new Rectangle(x + u + Gaya.S(9), 0, Gaya.S(140), AtasIsi), Gaya.Teks, Gaya.Baris);
                if (WindowState != FormWindowState.Maximized)
                {
                    Rectangle r = new Rectangle(0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
                    // Tepi jendela seperti kaca tebal: satu garis terang, lalu cahayanya meredup ke dalam.
                    int[] a = { 150, 62, 40, 24, 13, 6 };
                    for (int i = tepiWindows ? 1 : 0; i < a.Length; i++)
                        using (Pen p = Gaya.PenaTepi(r, a[i], 1)) g.DrawRectangle(p, i, i, r.Width - 2 * i, r.Height - 2 * i);
                }
            }
        }

        // Lambang Refresher: panah melingkar.
        static void Segar(Graphics g, Rectangle r)
        {
            GraphicsState st = g.Save();
            g.TranslateTransform(r.X, r.Y);
            g.ScaleTransform(r.Width / 24f, r.Height / 24f);
            for (int i = 0; i < 2; i++)
                using (Pen p = new Pen(i == 0 ? Color.FromArgb(70, 0, 0, 0) : Gaya.Teks, i == 0 ? 4.8f : 2.4f))
                {
                    p.StartCap = p.EndCap = LineCap.Round; p.LineJoin = LineJoin.Round;
                    g.DrawArc(p, 4, 4, 16, 16, 0, 312);
                    g.DrawLines(p, new PointF[] { new PointF(20, 3), new PointF(20, 8), new PointF(15, 8) });
                }
            g.Restore(st);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try { ChangeWindowMessageFilterEx(Handle, (uint)Program.PesanTampil, 1, IntPtr.Zero); } catch (Exception) { }
            // WinForms mengira jendela ini tanpa bingkai, jadi ukurannya tidak salah hitung. Gaya aslinya dipasang di sini
            // supaya geser, snap, animasi, dan maximize tetap seperti jendela biasa.
            SetWindowLongW(Handle, -16, GetWindowLongW(Handle, -16) | 0x00CF0000);
            SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0, 0x37);
            try { int ya = 1; if (DwmSetWindowAttribute(Handle, 20, ref ya, 4) != 0) DwmSetWindowAttribute(Handle, 19, ref ya, 4); } catch (Exception) { }
            // Windows 11: sudut membulat (33) dan garis tepi abu muda (34). Di Windows 10 garisnya digambar sendiri.
            try
            {
                int bulat = 2, tepi = 0x00B4B4B4;
                DwmSetWindowAttribute(Handle, 33, ref bulat, 4);
                tepiWindows = DwmSetWindowAttribute(Handle, 34, ref tepi, 4) == 0;
            }
            catch (Exception) { }
            Kacakan();
        }

        protected override void OnResize(EventArgs e) { base.OnResize(e); Susun(); }

        void Susun()
        {
            if (WindowState == FormWindowState.Minimized) return;
            int l = LebarSisi, e = Pinggir, a = AtasIsi, n = Gaya.S(6), tw = Gaya.S(42), th = Gaya.S(34);
            tutup.SetBounds(ClientSize.Width - e - tw, Gaya.S(3), tw, th);
            besar.SetBounds(tutup.Left - tw, Gaya.S(3), tw, th);
            kecil.SetBounds(besar.Left - tw, Gaya.S(3), tw, th);
            int tinggi = ClientSize.Height - a - e, lp = ClientSize.Width - l + Gaya.S(4) - e;
            sisi.SetBounds(Gaya.S(14), a + Gaya.S(2), l - Gaya.S(14), tinggi - Gaya.S(12));
            int ls = sisi.Width - 2 * n, ts = sisi.Height - Gaya.S(6);
            menuPembersih.SetBounds(n, n, ls, Gaya.S(44));
            menuProgram.SetBounds(n, n + Gaya.S(46), ls, Gaya.S(44));
            transparan.SetBounds(n, ts - Gaya.S(52), ls, Gaya.S(50));
            blur.SetBounds(n, transparan.Top - Gaya.S(40), ls, Gaya.S(34));
            pembersih.SetBounds(l - Gaya.S(4), a, lp, tinggi);
            program.SetBounds(l - Gaya.S(4), a, lp, tinggi);
            int m = Gaya.S(16), w = lp - m - Gaya.S(10), jarak = Gaya.S(10);
            kepala.SetBounds(m, Gaya.S(2), w, Gaya.S(96));
            int bh = Gaya.S(44), by = (kepala.Height - bh) / 2, x = w - Gaya.S(18);
            Tombol[] urut = { bersihkan, semua, pindai };
            int[] lebar = { Gaya.S(124), Gaya.S(100), Gaya.S(100) };
            for (int i = 0; i < 3; i++) { x -= lebar[i]; urut[i].SetBounds(x, by, lebar[i], bh); x -= Gaya.S(6); }
            kepala.BatasKanan = x - Gaya.S(6);
            int y = kepala.Bottom + jarak;
            if (pita != null)
            {
                pita.SetBounds(m, y, w, Gaya.S(60));
                pita.Tombol.SetBounds(w - Gaya.S(18) - Gaya.S(132), Gaya.S(8), Gaya.S(132), bh);
                y = pita.Bottom + jarak;
            }
            daftar.SetBounds(m, y, w, Math.Max(Gaya.S(80), Math.Min(daftar.TinggiIsi, tinggi - y - jarak - Gaya.S(68) - jarak)));
            kartu.SetBounds(m, daftar.Bottom + jarak, w, Gaya.S(68));
            kartu.Tombol.SetBounds(w - Gaya.S(18) - Gaya.S(100), Gaya.S(12), Gaya.S(100), bh);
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
            if (h.Masalah != null) b.Tampilkan("", h.Masalah);
            else if (h.Catatan != null)
                b.Tampilkan(Gaya.Ukuran(h.Byte), (status == null ? "" : status + ". ") + h.Catatan);
            else b.Tampilkan(Gaya.Ukuran(h.Byte), status);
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
                    KeUi(delegate { x.Tampilkan("", "Cleaning up…"); });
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
