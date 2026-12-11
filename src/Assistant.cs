// PC 비서 - 점검, 판단, 자동 처리
// 자동으로 하는 일: 7일 지난 임시파일 정리 (되살릴 필요가 없는 일)만.
// 그 밖의 일(휴지통 비우기, 설치 파일 정리 등)은 앱에서 주인이 버튼을 눌러야 실행돼요.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Xml;
using Microsoft.Win32;

namespace PCMonitor
{
    enum Level { Ok = 0, Info = 1, Warn = 2, Critical = 3 }

    class Finding
    {
        public string Id = "", Title = "", Detail = "", Action = "", ActionLabel = "";
        public Level Level;
        public Finding() { }
        public Finding(string id, Level lv, string title, string detail)
        {
            Id = id; Level = lv; Title = title; Detail = detail ?? "";
        }
        public Finding WithAction(string action, string label) { Action = action; ActionLabel = label; return this; }
    }

    class Report
    {
        public DateTime CheckedAt;
        public List<Finding> Findings = new List<Finding>();

        public Level Worst
        {
            get { return Findings.Count == 0 ? Level.Ok : Findings.Max(f => f.Level); }
        }
    }

    static class Assistant
    {
        public static readonly string Dir = Path.Combine(Paths.Root, "assistant");
        static readonly string ReportFile = Path.Combine(Dir, "report.tsv");
        static readonly string HistoryFile = Path.Combine(Dir, "history.tsv");
        static readonly string NotifiedFile = Path.Combine(Dir, "notified.tsv");
        const string CheckMutex = "Local\\PCMonitorCheck";
        static readonly CultureInfo IC = CultureInfo.InvariantCulture;
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);

        // ───────── 저장 ─────────
        static string Esc(string s) { return (s ?? "").Replace("\\", "\\\\").Replace("\t", " ").Replace("\r", "").Replace("\n", "\\n"); }
        static string Unesc(string s) { return (s ?? "").Replace("\\n", "\n").Replace("\\\\", "\\"); }

        public static void SaveReport(Report r)
        {
            Directory.CreateDirectory(Dir);
            var sb = new StringBuilder();
            sb.AppendLine("checked\t" + r.CheckedAt.ToString("yyyy-MM-dd HH:mm:ss", IC));
            foreach (var f in r.Findings)
                sb.AppendLine(string.Join("\t", new[] { Esc(f.Id), ((int)f.Level).ToString(), Esc(f.Title), Esc(f.Detail), Esc(f.Action), Esc(f.ActionLabel) }));
            var tmp = ReportFile + ".tmp";
            File.WriteAllText(tmp, sb.ToString(), Utf8);
            if (File.Exists(ReportFile)) File.Delete(ReportFile);
            File.Move(tmp, ReportFile);
        }

        public static Report LoadReport()
        {
            if (!File.Exists(ReportFile)) return null;
            try
            {
                var r = new Report();
                foreach (var line in File.ReadAllLines(ReportFile, Utf8))
                {
                    var p = line.Split('\t');
                    if (p[0] == "checked" && p.Length > 1) { DateTime.TryParseExact(p[1], "yyyy-MM-dd HH:mm:ss", IC, DateTimeStyles.None, out r.CheckedAt); continue; }
                    if (p.Length < 6) continue;
                    int lv; int.TryParse(p[1], out lv);
                    r.Findings.Add(new Finding { Id = Unesc(p[0]), Level = (Level)lv, Title = Unesc(p[2]), Detail = Unesc(p[3]), Action = Unesc(p[4]), ActionLabel = Unesc(p[5]) });
                }
                return r;
            }
            catch { return null; }
        }

        public static void AddHistory(string text)
        {
            try
            {
                Directory.CreateDirectory(Dir);
                File.AppendAllText(HistoryFile, DateTime.Now.ToString("yyyy-MM-dd HH:mm", IC) + "\t" + Esc(text) + Environment.NewLine, Utf8);
            }
            catch { }
        }

        public static List<KeyValuePair<DateTime, string>> LoadHistory(int days)
        {
            var list = new List<KeyValuePair<DateTime, string>>();
            if (!File.Exists(HistoryFile)) return list;
            var cut = DateTime.Now.AddDays(-days);
            try
            {
                foreach (var line in File.ReadAllLines(HistoryFile, Utf8))
                {
                    var p = line.Split('\t');
                    DateTime t;
                    if (p.Length < 2 || !DateTime.TryParseExact(p[0], "yyyy-MM-dd HH:mm", IC, DateTimeStyles.None, out t)) continue;
                    if (t >= cut) list.Add(new KeyValuePair<DateTime, string>(t, Unesc(p[1])));
                }
            }
            catch { }
            list.Reverse();
            return list;
        }

        // 같은 문제는 3일에 한 번만 알림
        public static List<Finding> TakeNewAlerts(Report r)
        {
            var notified = new Dictionary<string, DateTime>();
            try
            {
                if (File.Exists(NotifiedFile))
                    foreach (var line in File.ReadAllLines(NotifiedFile, Utf8))
                    {
                        var p = line.Split('\t'); DateTime t;
                        if (p.Length == 2 && DateTime.TryParseExact(p[1], "yyyy-MM-dd HH:mm", IC, DateTimeStyles.None, out t)) notified[p[0]] = t;
                    }
            }
            catch { }
            var fresh = r.Findings.Where(f => f.Level >= Level.Warn &&
                (!notified.ContainsKey(f.Id) || (DateTime.Now - notified[f.Id]).TotalDays >= 3)).ToList();
            foreach (var f in fresh) notified[f.Id] = DateTime.Now;
            try
            {
                Directory.CreateDirectory(Dir);
                File.WriteAllLines(NotifiedFile, notified.Select(kv => kv.Key + "\t" + kv.Value.ToString("yyyy-MM-dd HH:mm", IC)), Utf8);
            }
            catch { }
            return fresh;
        }

        // ───────── 점검 실행 ─────────
        public static Report RunCheck()
        {
            bool created;
            using (var m = new Mutex(false, CheckMutex, out created))
            {
                bool got = false;
                try { got = m.WaitOne(TimeSpan.FromMinutes(2)); } catch (AbandonedMutexException) { got = true; }
                try
                {
                    var r = new Report { CheckedAt = DateTime.Now };
                    AutoCleanTemp();
                    Try(r, CheckDisk);
                    Try(r, CheckRecycleBin);
                    Try(r, CheckDownloads);
                    Try(r, CheckMemoryAndCpu);
                    Try(r, CheckUptime);
                    Try(r, CheckStartup);
                    Try(r, CheckSecurity);
                    Try(r, CheckUpdates);
                    Try(r, CheckDiskHealth);
                    Try(r, CheckBattery);
                    SaveReport(r);
                    return r;
                }
                finally { if (got) m.ReleaseMutex(); }
            }
        }

        static void Try(Report r, Action<Report> check)
        {
            try { check(r); }
            catch (Exception ex) { Paths.Log("check " + check.Method.Name + ": " + ex.Message); }
        }

        public static string Size(double bytes)
        {
            if (bytes >= 1073741824) return (bytes / 1073741824).ToString("0.0") + "GB";
            if (bytes >= 1048576) return (bytes / 1048576).ToString("0") + "MB";
            return (bytes / 1024).ToString("0") + "KB";
        }

        // ── 자동: 7일 지난 임시파일 정리 ──
        static void AutoCleanTemp()
        {
            long freed = 0; int count = 0;
            var cutoff = DateTime.Now.AddDays(-7);
            try { CleanDir(new DirectoryInfo(Path.GetTempPath()), cutoff, ref freed, ref count, 0); }
            catch (Exception ex) { Paths.Log("temp: " + ex.Message); }
            if (count > 0 && freed > 1048576)
                AddHistory(string.Format("7일 지난 임시파일 {0}개({1})를 정리했어요", count, Size(freed)));
        }

        static void CleanDir(DirectoryInfo dir, DateTime cutoff, ref long freed, ref int count, int depth)
        {
            if (depth > 12) return;
            FileSystemInfo[] items;
            try { items = dir.GetFileSystemInfos(); } catch { return; }
            foreach (var it in items)
            {
                // 바로가기 폴더(정션 등)는 절대 따라가지 않아요
                if ((it.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                var d = it as DirectoryInfo;
                if (d != null)
                {
                    CleanDir(d, cutoff, ref freed, ref count, depth + 1);
                    try { if (d.LastWriteTime < cutoff && d.GetFileSystemInfos().Length == 0) d.Delete(); } catch { }
                    continue;
                }
                var f = (FileInfo)it;
                if (f.LastWriteTime >= cutoff || f.CreationTime >= cutoff) continue;
                try
                {
                    long len = f.Length;
                    if ((f.Attributes & FileAttributes.ReadOnly) != 0) continue;
                    f.Delete();
                    freed += len; count++;
                }
                catch { }
            }
        }

        // ── 저장공간 ──
        static void CheckDisk(Report r)
        {
            var root = Path.GetPathRoot(Environment.SystemDirectory);
            var di = new DriveInfo(root);
            double free = di.AvailableFreeSpace, total = di.TotalSize;
            double pct = free / total * 100;
            string name = root.TrimEnd('\\');

            string trend = "";
            var rows = Store.Load(DateTime.Now.AddDays(-30), DateTime.Now).Where(x => !double.IsNaN(x.FreeGB)).ToList();
            if (rows.Count > 10 && (rows.Last().Time - rows.First().Time).TotalDays >= 3)
            {
                double t0 = rows[0].Time.ToOADate();
                double mx = rows.Average(x => x.Time.ToOADate() - t0), my = rows.Average(x => x.FreeGB);
                double num = 0, den = 0;
                foreach (var x in rows) { double dx = x.Time.ToOADate() - t0 - mx; num += dx * (x.FreeGB - my); den += dx * dx; }
                double perDay = den > 0 ? num / den : 0;
                int days = (int)Math.Round((rows.Last().Time - rows.First().Time).TotalDays);
                if (perDay < -0.05)
                {
                    double daysLeft = (free / 1073741824) / -perDay;
                    trend = string.Format("\n최근 {0}일 동안 하루 평균 {1:0.0}GB씩 줄었어요. 이대로면 약 {2} 뒤에 가득 차요.", days, -perDay, Span(daysLeft));
                }
                else if (perDay > 0.05) trend = string.Format("\n최근 {0}일 동안 오히려 늘었어요.", days);
                else trend = string.Format("\n최근 {0}일 동안 거의 변화가 없어요.", days);
            }

            if (pct < 10)
                r.Findings.Add(new Finding("disk", Level.Critical, string.Format("{0} 드라이브 공간이 거의 없어요 ({1} 남음)", name, Size(free)),
                    "공간이 부족하면 업데이트가 실패하고 컴퓨터가 느려져요. 휴지통과 다운로드 폴더부터 정리해 보세요." + trend));
            else if (pct < 15)
                r.Findings.Add(new Finding("disk", Level.Warn, string.Format("{0} 드라이브 공간이 줄고 있어요 ({1} 남음)", name, Size(free)),
                    "전체의 15%보다 적게 남았어요. 큰 파일을 정리해 두면 좋아요." + trend));
            else
                r.Findings.Add(new Finding("disk", Level.Ok, string.Format("{0} 드라이브 공간 넉넉해요 ({1} 남음, {2:0}%)", name, Size(free), pct), trend.Trim()));
        }

        static string Span(double days)
        {
            if (days < 60) return ((int)Math.Max(1, days)) + "일";
            if (days < 730) return ((int)(days / 30)) + "개월";
            return (days / 365).ToString("0.0") + "년";
        }

        // ── 휴지통 ──
        [StructLayout(LayoutKind.Sequential)]
        struct SHQUERYRBINFO { public int cbSize; public long i64Size; public long i64NumItems; }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHQueryRecycleBin(string pszRootPath, ref SHQUERYRBINFO info);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHEmptyRecycleBin(IntPtr hwnd, string pszRootPath, uint flags);

        public static long RecycleBinBytes(out long items)
        {
            var info = new SHQUERYRBINFO();
            info.cbSize = Marshal.SizeOf(typeof(SHQUERYRBINFO));
            items = 0;
            if (SHQueryRecycleBin(null, ref info) != 0) return 0;
            items = info.i64NumItems;
            return info.i64Size;
        }

        static void CheckRecycleBin(Report r)
        {
            long items;
            long size = RecycleBinBytes(out items);
            if (size >= 1073741824L)
                r.Findings.Add(new Finding("recycle", Level.Info, string.Format("휴지통에 {0}가 있어요", Size(size)),
                    string.Format("파일 {0}개가 공간을 차지하고 있어요. 비우면 되살릴 수 없으니, 필요한 파일이 없는지 먼저 확인하세요.", items))
                    .WithAction("empty_recycle", "휴지통 비우기"));
            else
                r.Findings.Add(new Finding("recycle", Level.Ok, "휴지통 가벼워요" + (size > 0 ? " (" + Size(size) + ")" : ""), ""));
        }

        public static bool EmptyRecycleBin(IntPtr owner)
        {
            long items;
            long size = RecycleBinBytes(out items);
            int hr = SHEmptyRecycleBin(owner, null, 0x1 | 0x2 | 0x4);
            if (hr == 0 || items == 0)
            {
                AddHistory(string.Format("주인 허락으로 휴지통을 비웠어요 ({0})", Size(size)));
                return true;
            }
            return false;
        }

        // ── 다운로드 폴더 ──
        public static string DownloadsDir()
        {
            try
            {
                var v = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Shell Folders", "{374DE290-123F-4565-9164-39C4925E467B}", null) as string;
                if (!string.IsNullOrEmpty(v) && Directory.Exists(v)) return v;
            }
            catch { }
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        }

        public static List<FileInfo> OldInstallers()
        {
            var dir = new DirectoryInfo(DownloadsDir());
            if (!dir.Exists) return new List<FileInfo>();
            var cutoff = DateTime.Now.AddDays(-30);
            return dir.GetFiles().Where(f =>
                (f.Extension.Equals(".exe", StringComparison.OrdinalIgnoreCase) || f.Extension.Equals(".msi", StringComparison.OrdinalIgnoreCase)) &&
                f.LastWriteTime < cutoff).OrderByDescending(f => f.Length).ToList();
        }

        static void CheckDownloads(Report r)
        {
            var list = OldInstallers();
            long total = list.Sum(f => f.Length);
            if (list.Count > 0 && total >= 100L * 1048576)
            {
                var names = string.Join(", ", list.Take(3).Select(f => f.Name));
                r.Findings.Add(new Finding("downloads", Level.Info, string.Format("다운로드 폴더에 오래된 설치 파일 {0}개({1})가 있어요", list.Count, Size(total)),
                    "한 달 넘게 지난 설치 파일이에요. 이미 설치한 프로그램이라면 없어도 돼요.\n" + names + (list.Count > 3 ? " 등" : ""))
                    .WithAction("downloads_installers", "휴지통으로 옮기기"));
            }
            else
                r.Findings.Add(new Finding("downloads", Level.Ok, "다운로드 폴더에 쌓인 설치 파일 없어요", ""));

            var big = new DirectoryInfo(DownloadsDir()).GetFiles()
                .Where(f => f.Length >= 500L * 1048576 && f.LastWriteTime < DateTime.Now.AddDays(-90)
                    && !f.Extension.Equals(".exe", StringComparison.OrdinalIgnoreCase) && !f.Extension.Equals(".msi", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(f => f.Length).ToList();
            if (big.Count > 0)
                r.Findings.Add(new Finding("downloads_big", Level.Info, string.Format("다운로드 폴더에 오래된 큰 파일 {0}개({1})가 있어요", big.Count, Size(big.Sum(f => f.Length))),
                    "석 달 넘게 열지 않은 500MB 이상 파일이에요. 필요한지 직접 확인해 보세요.\n" + string.Join(", ", big.Take(3).Select(f => f.Name)))
                    .WithAction("open_downloads", "다운로드 폴더 열기"));
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 1)]
        struct SHFILEOPSTRUCT
        {
            public IntPtr hwnd; public uint wFunc;
            [MarshalAs(UnmanagedType.LPWStr)] public string pFrom;
            [MarshalAs(UnmanagedType.LPWStr)] public string pTo;
            public ushort fFlags; public int fAnyOperationsAborted; public IntPtr hNameMappings;
            [MarshalAs(UnmanagedType.LPWStr)] public string lpszProgressTitle;
        }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHFileOperation(ref SHFILEOPSTRUCT op);

        // 휴지통으로 옮기기. 휴지통에 들어가지 못하는 파일은 Windows가 따로 물어봐요.
        public static bool MoveToRecycleBin(IntPtr owner, List<FileInfo> files)
        {
            if (files.Count == 0) return true;
            var op = new SHFILEOPSTRUCT();
            op.hwnd = owner;
            op.wFunc = 3; // FO_DELETE
            op.pFrom = string.Join("\0", files.Select(f => f.FullName)) + "\0\0";
            op.fFlags = 0x0040 | 0x0010 | 0x4000; // ALLOWUNDO | NOCONFIRMATION | WANTNUKEWARNING
            int rc = SHFileOperation(ref op);
            int moved = files.Count(f => !File.Exists(f.FullName));
            if (moved > 0)
                AddHistory(string.Format("주인 허락으로 설치 파일 {0}개({1})를 휴지통으로 옮겼어요", moved, Size(files.Where(f => !File.Exists(f.FullName)).Sum(f => f.Length))));
            return rc == 0 && op.fAnyOperationsAborted == 0;
        }

        // ── 메모리 / CPU (최근 7일 기록으로 판단) ──
        static void CheckMemoryAndCpu(Report r)
        {
            var rows = Store.Load(DateTime.Now.AddDays(-7), DateTime.Now);
            if (rows.Count < 60)
            {
                r.Findings.Add(new Finding("memory", Level.Ok, "메모리와 CPU는 기록이 더 쌓이면 판단할게요", "1시간 이상 기록이 모이면 평소 상태를 알려드려요."));
                return;
            }
            string span = (rows.Last().Time - rows.First().Time).TotalDays >= 1 ? "최근 7일" : "지금까지";

            var ramRows = rows.Where(x => !double.IsNaN(x.Ram)).ToList();
            var high = ramRows.Where(x => x.Ram >= 85).ToList();
            double frac = ramRows.Count == 0 ? 0 : (double)high.Count / ramRows.Count;
            string culprit = "";
            if (high.Count > 0)
            {
                var g = high.Where(x => !string.IsNullOrEmpty(x.TopRamName)).GroupBy(x => x.TopRamName).OrderByDescending(x => x.Count()).FirstOrDefault();
                if (g != null) culprit = string.Format(" 그때 가장 많이 쓴 프로그램은 {0}(평균 {1:0.0}GB)이에요.", g.Key, g.Average(x => x.TopRamMB) / 1024);
            }
            double totalGB = 0;
            try { totalGB = ramRows.Max(x => x.RamUsedGB / Math.Max(1, x.Ram) * 100); } catch { }
            if (frac >= 0.5)
                r.Findings.Add(new Finding("memory", Level.Warn, "메모리가 자주 부족해요",
                    string.Format("{0} 기록 중 {1:0}%의 시간 동안 메모리를 85% 넘게 썼어요.{2}\n쓰지 않는 브라우저 탭과 프로그램을 닫으면 빨라져요.{3}",
                        span, frac * 100, culprit, totalGB > 0 && totalGB < 12 ? string.Format(" 계속 부족하면 램 증설(지금 {0:0}GB)도 고려해 보세요.", totalGB) : ""))
                    .WithAction("open_graphs", "그래프 보기"));
            else if (frac >= 0.2)
                r.Findings.Add(new Finding("memory", Level.Info, "메모리가 가끔 빠듯해요",
                    string.Format("{0} 기록 중 {1:0}%의 시간 동안 85% 넘게 썼어요.{2}", span, frac * 100, culprit)).WithAction("open_graphs", "그래프 보기"));
            else
                r.Findings.Add(new Finding("memory", Level.Ok, string.Format("메모리 여유 있어요 (평균 {0:0}%)", ramRows.Average(x => x.Ram)), ""));

            var cpuRows = rows.Where(x => !double.IsNaN(x.Cpu)).ToList();
            var busy = cpuRows.Where(x => x.Cpu >= 80).ToList();
            double cfrac = cpuRows.Count == 0 ? 0 : (double)busy.Count / cpuRows.Count;
            if (cfrac >= 0.15)
            {
                var g = busy.Where(x => !string.IsNullOrEmpty(x.TopCpuName)).GroupBy(x => x.TopCpuName).OrderByDescending(x => x.Count()).FirstOrDefault();
                r.Findings.Add(new Finding("cpu", Level.Warn, "CPU가 자주 바빠요",
                    string.Format("{0} 기록 중 {1:0}%의 시간 동안 CPU를 80% 넘게 썼어요.{2}", span, cfrac * 100,
                        g != null ? string.Format(" 주로 {0} 때문이에요.", g.Key) : "")).WithAction("open_graphs", "그래프 보기"));
            }
            else
                r.Findings.Add(new Finding("cpu", Level.Ok, string.Format("CPU 여유 있어요 (평균 {0:0}%)", cpuRows.Average(x => x.Cpu)), ""));
        }

        // ── 재시작 ──
        [DllImport("kernel32.dll")]
        static extern ulong GetTickCount64();

        static void CheckUptime(Report r)
        {
            double days = GetTickCount64() / 86400000.0;
            if (days >= 7)
                r.Findings.Add(new Finding("uptime", Level.Info, string.Format("{0:0}일째 재시작하지 않았어요", Math.Floor(days)),
                    "가끔 재시작하면 쌓인 메모리가 비워지고 업데이트도 마무리돼요. 작업을 저장한 뒤 편할 때 재시작해 주세요."));
            else
                r.Findings.Add(new Finding("uptime", Level.Ok, days < 1 ? "오늘 재시작했어요" : string.Format("{0:0}일 전에 재시작했어요", Math.Floor(days)), ""));
        }

        // ── 시작 프로그램 ──
        public static List<string> StartupApps()
        {
            var names = new List<string>();
            var keys = new[] {
                new { Root = Registry.CurrentUser, Path = @"Software\Microsoft\Windows\CurrentVersion\Run", Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run" },
                new { Root = Registry.LocalMachine, Path = @"Software\Microsoft\Windows\CurrentVersion\Run", Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run" },
                new { Root = Registry.LocalMachine, Path = @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run", Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run32" } };
            foreach (var k in keys)
            {
                using (var run = k.Root.OpenSubKey(k.Path))
                using (var appr = k.Root.OpenSubKey(k.Approved))
                {
                    if (run == null) continue;
                    foreach (var n in run.GetValueNames())
                    {
                        if (n == "PCMonitorRecorder" || n == "SecurityHealth") continue;
                        if (IsDisabled(appr, n)) continue;
                        names.Add(Pretty(n));
                    }
                }
            }
            foreach (var folder in new[] { Environment.GetFolderPath(Environment.SpecialFolder.Startup), Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup) })
            {
                if (!Directory.Exists(folder)) continue;
                using (var appr = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder"))
                    foreach (var f in Directory.GetFiles(folder))
                    {
                        var fn = Path.GetFileName(f);
                        if (fn.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase) || IsDisabled(appr, fn)) continue;
                        names.Add(Path.GetFileNameWithoutExtension(f));
                    }
            }
            return names.Distinct().ToList();
        }

        static bool IsDisabled(RegistryKey approved, string name)
        {
            if (approved == null) return false;
            var b = approved.GetValue(name) as byte[];
            return b != null && b.Length > 0 && (b[0] & 1) == 1;
        }

        static string Pretty(string n)
        {
            int i = n.IndexOf("AutoLaunch_", StringComparison.OrdinalIgnoreCase);
            if (i > 0) n = n.Substring(0, i);
            if (n.StartsWith("electron.app.")) n = n.Substring(13);
            if (n.StartsWith("MicrosoftEdge")) n = "Microsoft Edge";
            if (n.StartsWith("GoogleChrome")) n = "Chrome";
            return n;
        }

        static void CheckStartup(Report r)
        {
            var apps = StartupApps();
            if (apps.Count >= 5)
                r.Findings.Add(new Finding("startup", Level.Info, string.Format("컴퓨터를 켤 때 프로그램 {0}개가 함께 켜져요", apps.Count),
                    "자주 쓰지 않는 프로그램을 끄면 켜지는 속도가 빨라지고 메모리도 아껴요.\n" + string.Join(", ", apps))
                    .WithAction("open_startup", "시작 프로그램 설정 열기"));
            else
                r.Findings.Add(new Finding("startup", Level.Ok, string.Format("시작 프로그램 적당해요 ({0}개)", apps.Count), string.Join(", ", apps)));
        }

        // ── 백신 ──
        static void CheckSecurity(Report r)
        {
            var on = new List<string>(); var off = new List<string>(); var old = new List<string>();
            using (var s = new ManagementObjectSearcher(@"root\SecurityCenter2", "SELECT displayName, productState FROM AntiVirusProduct"))
                foreach (ManagementObject o in s.Get())
                {
                    string name = Convert.ToString(o["displayName"]);
                    uint state = Convert.ToUInt32(o["productState"]);
                    bool enabled = ((state >> 12) & 0xF) == 1;
                    bool upToDate = ((state >> 4) & 0xF) == 0;
                    (enabled ? on : off).Add(name);
                    if (enabled && !upToDate) old.Add(name);
                }
            if (on.Count == 0)
                r.Findings.Add(new Finding("security", Level.Critical, "백신이 꺼져 있어요",
                    "바이러스와 해킹으로부터 보호받지 못하는 상태예요. Windows 보안을 열어 실시간 보호를 켜 주세요.").WithAction("open_security", "Windows 보안 열기"));
            else if (old.Count > 0)
                r.Findings.Add(new Finding("security", Level.Warn, "백신 정보가 오래됐어요",
                    old[0] + "의 최신 정보를 받지 못했어요. 인터넷에 연결된 상태에서 업데이트해 주세요.").WithAction("open_security", "Windows 보안 열기"));
            else
                r.Findings.Add(new Finding("security", Level.Ok, "백신 켜져 있고 최신이에요 (" + on[0] + ")", ""));
        }

        // ── Windows 업데이트 ──
        static void CheckUpdates(Report r)
        {
            var t = Type.GetTypeFromProgID("Microsoft.Update.Session");
            if (t == null) return;
            dynamic session = Activator.CreateInstance(t);
            dynamic searcher = session.CreateUpdateSearcher();
            int total = searcher.GetTotalHistoryCount();
            DateTime last = DateTime.MinValue;
            if (total > 0)
            {
                dynamic hist = searcher.QueryHistory(0, Math.Min(total, 200));
                int n = hist.Count;
                for (int i = 0; i < n; i++)
                {
                    dynamic e = hist[i];
                    int result = e.ResultCode;
                    string title = Convert.ToString(e.Title) ?? "";
                    if (result != 2) continue; // 성공한 것만
                    if (title.Contains("Defender") || title.Contains("보안 인텔리전스") || title.Contains("Security Intelligence")) continue;
                    DateTime d = ((DateTime)e.Date).ToLocalTime();
                    if (d > last) last = d;
                }
            }
            if (last == DateTime.MinValue) return;
            double days = (DateTime.Now - last).TotalDays;
            if (days > 45)
                r.Findings.Add(new Finding("update", Level.Warn, string.Format("Windows 업데이트가 {0:0}일째 설치되지 않았어요", Math.Floor(days)),
                    "보안 업데이트가 밀려 있을 수 있어요. Windows 업데이트를 열어 확인해 주세요.").WithAction("open_update", "Windows 업데이트 열기"));
            else
                r.Findings.Add(new Finding("update", Level.Ok, string.Format("Windows 업데이트 잘 되고 있어요 (마지막 설치 {0})", days < 1 ? "오늘" : Math.Floor(days) + "일 전"), ""));
        }

        // ── 디스크 건강 ──
        static void CheckDiskHealth(Report r)
        {
            using (var s = new ManagementObjectSearcher(@"root\Microsoft\Windows\Storage", "SELECT FriendlyName, HealthStatus FROM MSFT_PhysicalDisk"))
            {
                var bad = new List<string>(); var warn = new List<string>(); int n = 0;
                foreach (ManagementObject o in s.Get())
                {
                    n++;
                    int h = Convert.ToInt32(o["HealthStatus"]);
                    string name = Convert.ToString(o["FriendlyName"]);
                    if (h == 2) bad.Add(name); else if (h == 1) warn.Add(name);
                }
                if (n == 0) return;
                if (bad.Count > 0)
                    r.Findings.Add(new Finding("diskhealth", Level.Critical, "디스크에 고장 징후가 있어요",
                        bad[0] + "가 '비정상' 상태예요. 중요한 파일을 지금 바로 다른 곳(USB, OneDrive 등)에 백업하세요."));
                else if (warn.Count > 0)
                    r.Findings.Add(new Finding("diskhealth", Level.Warn, "디스크 상태에 주의가 필요해요",
                        warn[0] + "가 '경고' 상태예요. 중요한 파일을 백업해 두세요."));
                else
                    r.Findings.Add(new Finding("diskhealth", Level.Ok, "디스크 건강해요", ""));
            }
        }

        // ── 배터리 수명 ──
        static void CheckBattery(Report r)
        {
            double pct, chg;
            Sampler.Power(out pct, out chg);
            if (double.IsNaN(pct)) return;
            var xml = Path.Combine(Path.GetTempPath(), "pcmonitor-battery.xml");
            var psi = new ProcessStartInfo("powercfg.exe", "/batteryreport /xml /output \"" + xml + "\"") { CreateNoWindow = true, UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden };
            using (var p = Process.Start(psi)) { if (!p.WaitForExit(30000)) { try { p.Kill(); } catch { } return; } }
            if (!File.Exists(xml)) return;
            var doc = new XmlDocument();
            doc.Load(xml);
            try { File.Delete(xml); } catch { }
            var ns = new XmlNamespaceManager(doc.NameTable);
            ns.AddNamespace("b", doc.DocumentElement.NamespaceURI);
            var bat = doc.SelectSingleNode("//b:Batteries/b:Battery", ns);
            if (bat == null) return;
            double design = double.Parse(bat.SelectSingleNode("b:DesignCapacity", ns).InnerText, IC);
            double full = double.Parse(bat.SelectSingleNode("b:FullChargeCapacity", ns).InnerText, IC);
            var cycleNode = bat.SelectSingleNode("b:CycleCount", ns);
            string cycles = cycleNode != null && cycleNode.InnerText != "" ? ", 충전 횟수 " + cycleNode.InnerText + "회" : "";
            if (design <= 0) return;
            double health = full / design * 100;
            if (health < 60)
                r.Findings.Add(new Finding("battery", Level.Warn, string.Format("배터리 수명이 많이 줄었어요 (새것의 {0:0}%)", health),
                    "완전 충전해도 처음보다 훨씬 빨리 닳아요. 오래 밖에서 쓴다면 배터리 교체를 고려해 보세요." + cycles.Replace(", ", "\n")));
            else if (health < 80)
                r.Findings.Add(new Finding("battery", Level.Info, string.Format("배터리 수명이 조금 줄었어요 (새것의 {0:0}%)", health),
                    "자연스러운 노화예요. 늘 충전기에 꽂아 쓴다면, 제조사 프로그램의 '배터리 보호(최대 80% 충전)' 기능을 켜면 수명을 아낄 수 있어요." + cycles.Replace(", ", "\n")));
            else
                r.Findings.Add(new Finding("battery", Level.Ok, string.Format("배터리 건강해요 (새것의 {0:0}%)", health), ""));
        }
    }
}
