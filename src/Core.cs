// 내 PC 모니터 - 공통 부분 (측정, 저장, 기록기)
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace PCMonitor
{
    static class Paths
    {
        public static readonly string Root = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PCMonitor");
        public static readonly string MinuteDir = Path.Combine(Root, "data", "minute");
        public static readonly string HourDir = Path.Combine(Root, "data", "hour");
        public static readonly string OffFlag = Path.Combine(Root, "recording-off");
        public static readonly string LogFile = Path.Combine(Root, "recorder.log");
        public const string MutexName = "Local\\PCMonitorRecorder";

        public static void Log(string msg)
        {
            try
            {
                Directory.CreateDirectory(Root);
                var fi = new FileInfo(LogFile);
                if (fi.Exists && fi.Length > 200 * 1024) fi.Delete();
                File.AppendAllText(LogFile, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + msg + Environment.NewLine);
            }
            catch { }
        }
    }

    // 한 줄 = 1분(또는 1시간) 평균
    class Row
    {
        public DateTime Time;
        public double Cpu, Ram, RamUsedGB, Gpu, DiskAct, DiskRead, DiskWrite, NetDown, NetUp, Battery, Charging, FreeGB;
        public string TopCpuName = "";
        public double TopCpuPct;
        public string TopRamName = "";
        public double TopRamMB;

        public Row()
        {
            Cpu = Ram = RamUsedGB = Gpu = DiskAct = DiskRead = DiskWrite = NetDown = NetUp = Battery = Charging = FreeGB = double.NaN;
            TopCpuPct = TopRamMB = double.NaN;
        }

        static readonly CultureInfo IC = CultureInfo.InvariantCulture;
        public const string Header = "time,cpu,ram,ram_used_gb,gpu,disk_active,disk_read_mbs,disk_write_mbs,net_down_kbs,net_up_kbs,battery,charging,free_gb,top_cpu_name,top_cpu_pct,top_ram_name,top_ram_mb";

        static string F(double v, string fmt) { return double.IsNaN(v) ? "" : v.ToString(fmt, IC); }
        static string Clean(string s) { return (s ?? "").Replace(",", " ").Replace("\r", "").Replace("\n", ""); }
        static double P(string s)
        {
            double v;
            return double.TryParse(s, NumberStyles.Float, IC, out v) ? v : double.NaN;
        }

        public string ToCsv()
        {
            return string.Join(",", new string[] {
                Time.ToString("yyyy-MM-dd HH:mm", IC), F(Cpu, "0.0"), F(Ram, "0.0"), F(RamUsedGB, "0.00"), F(Gpu, "0.0"),
                F(DiskAct, "0.0"), F(DiskRead, "0.000"), F(DiskWrite, "0.000"), F(NetDown, "0.0"), F(NetUp, "0.0"),
                F(Battery, "0"), F(Charging, "0"), F(FreeGB, "0.00"),
                Clean(TopCpuName), F(TopCpuPct, "0.0"), Clean(TopRamName), F(TopRamMB, "0") });
        }

        public static Row Parse(string line)
        {
            var p = line.Split(',');
            if (p.Length < 17) return null;
            DateTime t;
            if (!DateTime.TryParseExact(p[0], "yyyy-MM-dd HH:mm", IC, DateTimeStyles.None, out t)) return null;
            var r = new Row();
            r.Time = t; r.Cpu = P(p[1]); r.Ram = P(p[2]); r.RamUsedGB = P(p[3]); r.Gpu = P(p[4]);
            r.DiskAct = P(p[5]); r.DiskRead = P(p[6]); r.DiskWrite = P(p[7]); r.NetDown = P(p[8]); r.NetUp = P(p[9]);
            r.Battery = P(p[10]); r.Charging = P(p[11]); r.FreeGB = P(p[12]);
            r.TopCpuName = p[13]; r.TopCpuPct = P(p[14]); r.TopRamName = p[15]; r.TopRamMB = P(p[16]);
            return r;
        }

        static double Avg(List<Row> l, Func<Row, double> f)
        {
            double s = 0; int n = 0;
            foreach (var r in l) { double v = f(r); if (!double.IsNaN(v)) { s += v; n++; } }
            return n == 0 ? double.NaN : s / n;
        }

        // 여러 줄을 bucket 단위 평균으로 묶기 (가장 바빴던 순간의 프로그램 이름은 유지)
        public static List<Row> Aggregate(List<Row> rows, TimeSpan bucket)
        {
            if (bucket.TotalMinutes <= 1) return rows;
            long bt = bucket.Ticks;
            var result = new List<Row>();
            foreach (var g in rows.GroupBy(r => r.Time.Ticks / bt).OrderBy(g => g.Key))
            {
                var l = g.ToList();
                var o = new Row();
                o.Time = new DateTime(g.Key * bt);
                o.Cpu = Avg(l, r => r.Cpu); o.Ram = Avg(l, r => r.Ram); o.RamUsedGB = Avg(l, r => r.RamUsedGB);
                o.Gpu = Avg(l, r => r.Gpu); o.DiskAct = Avg(l, r => r.DiskAct); o.DiskRead = Avg(l, r => r.DiskRead);
                o.DiskWrite = Avg(l, r => r.DiskWrite); o.NetDown = Avg(l, r => r.NetDown); o.NetUp = Avg(l, r => r.NetUp);
                o.Battery = Avg(l, r => r.Battery); o.Charging = Avg(l, r => r.Charging); o.FreeGB = Avg(l, r => r.FreeGB);
                var mc = l.Where(r => !double.IsNaN(r.TopCpuPct) && r.TopCpuName != "").OrderByDescending(r => r.TopCpuPct).FirstOrDefault();
                if (mc != null) { o.TopCpuName = mc.TopCpuName; o.TopCpuPct = mc.TopCpuPct; }
                var mr = l.Where(r => !double.IsNaN(r.TopRamMB) && r.TopRamName != "").OrderByDescending(r => r.TopRamMB).FirstOrDefault();
                if (mr != null) { o.TopRamName = mr.TopRamName; o.TopRamMB = mr.TopRamMB; }
                result.Add(o);
            }
            return result;
        }
    }

    static class Store
    {
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);

        public static string MinuteFile(DateTime d) { return Path.Combine(Paths.MinuteDir, d.ToString("yyyy-MM-dd") + ".csv"); }
        public static string HourFile(DateTime d) { return Path.Combine(Paths.HourDir, d.ToString("yyyy-MM") + ".csv"); }

        public static List<Row> ReadFile(string path)
        {
            var rows = new List<Row>();
            if (!File.Exists(path)) return rows;
            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var sr = new StreamReader(fs, Utf8))
                {
                    string line;
                    while ((line = sr.ReadLine()) != null)
                    {
                        if (line.StartsWith("time")) continue;
                        var r = Row.Parse(line);
                        if (r != null) rows.Add(r);
                    }
                }
            }
            catch (Exception ex) { Paths.Log("read " + path + ": " + ex.Message); }
            return rows;
        }

        public static void Append(string path, IEnumerable<Row> rows)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var sb = new StringBuilder();
            if (!File.Exists(path)) sb.AppendLine(Row.Header);
            foreach (var r in rows) sb.AppendLine(r.ToCsv());
            var bytes = Utf8.GetBytes(sb.ToString());
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    using (var fs = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
                        fs.Write(bytes, 0, bytes.Length);
                    return;
                }
                catch (IOException) { Thread.Sleep(200); }
            }
        }

        // 화면에서 쓰는 읽기 함수: 최근 7일은 1분 기록, 그 이전은 1시간 기록
        public static List<Row> Load(DateTime from, DateTime to)
        {
            var rows = new List<Row>();
            for (var d = from.Date; d <= to.Date; d = d.AddDays(1))
                rows.AddRange(ReadFile(MinuteFile(d)));
            if (from < DateTime.Today.AddDays(-8))
            {
                for (var m = new DateTime(from.Year, from.Month, 1); m <= to; m = m.AddMonths(1))
                    rows.AddRange(ReadFile(HourFile(m)));
            }
            return rows.Where(r => r.Time >= from && r.Time <= to).OrderBy(r => r.Time).ToList();
        }

        // 7일 지난 1분 기록 → 1시간 평균으로 줄이기, 13개월 지난 기록 → 삭제
        public static void Maintenance()
        {
            try
            {
                var ic = CultureInfo.InvariantCulture;
                var cutoff = DateTime.Today.AddDays(-7);
                if (Directory.Exists(Paths.MinuteDir))
                {
                    foreach (var f in Directory.GetFiles(Paths.MinuteDir, "*.csv"))
                    {
                        DateTime d;
                        if (!DateTime.TryParseExact(Path.GetFileNameWithoutExtension(f), "yyyy-MM-dd", ic, DateTimeStyles.None, out d)) continue;
                        if (d >= cutoff) continue;
                        var hours = Row.Aggregate(ReadFile(f), TimeSpan.FromHours(1));
                        if (hours.Count > 0) Append(HourFile(d), hours);
                        File.Delete(f);
                    }
                }
                var hcut = DateTime.Today.AddMonths(-13);
                hcut = new DateTime(hcut.Year, hcut.Month, 1);
                if (Directory.Exists(Paths.HourDir))
                {
                    foreach (var f in Directory.GetFiles(Paths.HourDir, "*.csv"))
                    {
                        DateTime d;
                        if (!DateTime.TryParseExact(Path.GetFileNameWithoutExtension(f), "yyyy-MM", ic, DateTimeStyles.None, out d)) continue;
                        if (d < hcut) File.Delete(f);
                    }
                }
            }
            catch (Exception ex) { Paths.Log("maintenance: " + ex.Message); }
        }
    }

    // 순간 측정값
    class Snap
    {
        public double Cpu, Ram, RamUsedGB, Gpu, DiskAct, DiskRead, DiskWrite, NetDown, NetUp;
    }

    // 시스템 전체 측정기 (가벼운 Windows 기본 기능만 사용)
    class Sampler : IDisposable
    {
        [DllImport("kernel32.dll")]
        static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

        [StructLayout(LayoutKind.Sequential)]
        class MEMORYSTATUSEX
        {
            public uint dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX));
            public uint dwMemoryLoad;
            public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
        }
        [DllImport("kernel32.dll")]
        static extern bool GlobalMemoryStatusEx([In, Out] MEMORYSTATUSEX m);

        [StructLayout(LayoutKind.Sequential)]
        struct SYSTEM_POWER_STATUS
        {
            public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag;
            public int BatteryLifeTime, BatteryFullLifeTime;
        }
        [DllImport("kernel32.dll")]
        static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS s);

        long pIdle, pKernel, pUser;
        PerformanceCounter diskIdle, diskRead, diskWrite;
        PerformanceCounterCategory gpuCat;
        Dictionary<string, CounterSample> gpuPrev = new Dictionary<string, CounterSample>();
        Dictionary<string, long[]> pNet = new Dictionary<string, long[]>();
        NetworkInterface[] nics;
        DateTime nicsAt = DateTime.MinValue;
        DateTime pTime;

        public Sampler()
        {
            GetSystemTimes(out pIdle, out pKernel, out pUser);
            try
            {
                diskIdle = new PerformanceCounter("PhysicalDisk", "% Idle Time", "_Total", true);
                diskRead = new PerformanceCounter("PhysicalDisk", "Disk Read Bytes/sec", "_Total", true);
                diskWrite = new PerformanceCounter("PhysicalDisk", "Disk Write Bytes/sec", "_Total", true);
                diskIdle.NextValue(); diskRead.NextValue(); diskWrite.NextValue();
            }
            catch (Exception ex) { Paths.Log("disk counters: " + ex.Message); diskIdle = diskRead = diskWrite = null; }
            try { if (PerformanceCounterCategory.Exists("GPU Engine")) gpuCat = new PerformanceCounterCategory("GPU Engine"); }
            catch { gpuCat = null; }
            ReadNet(true);
            SampleGpu();
            pTime = DateTime.UtcNow;
        }

        // GPU 엔진 전체를 한 번에 읽고, 직전 값과의 차이로 3D 사용률 계산 (약 7ms)
        double SampleGpu()
        {
            if (gpuCat == null) return double.NaN;
            try
            {
                var coll = gpuCat.ReadCategory()["Utilization Percentage"];
                if (coll == null) return double.NaN;
                var next = new Dictionary<string, CounterSample>();
                double sum = 0;
                bool any = false;
                foreach (InstanceData d in coll.Values)
                {
                    if (d.InstanceName.IndexOf("engtype_3D", StringComparison.OrdinalIgnoreCase) < 0) continue;
                    var cur = d.Sample;
                    next[d.InstanceName] = cur;
                    CounterSample prev;
                    if (gpuPrev.TryGetValue(d.InstanceName, out prev)) { sum += CounterSample.Calculate(prev, cur); any = true; }
                }
                gpuPrev = next;
                return any ? Math.Max(0, Math.Min(100, sum)) : double.NaN;
            }
            catch { return double.NaN; }
        }

        long[] ReadNet(bool reset)
        {
            long down = 0, up = 0;
            try
            {
                if (nics == null || (DateTime.UtcNow - nicsAt).TotalSeconds > 60)
                {
                    nics = NetworkInterface.GetAllNetworkInterfaces().Where(ni =>
                        ni.NetworkInterfaceType != NetworkInterfaceType.Loopback &&
                        ni.NetworkInterfaceType != NetworkInterfaceType.Tunnel &&
                        ni.OperationalStatus == OperationalStatus.Up).ToArray();
                    nicsAt = DateTime.UtcNow;
                }
                foreach (var ni in nics)
                {
                    var st = ni.GetIPStatistics();
                    long rx = st.BytesReceived, tx = st.BytesSent;
                    long[] prev;
                    if (!reset && pNet.TryGetValue(ni.Id, out prev))
                    {
                        if (rx >= prev[0]) down += rx - prev[0];
                        if (tx >= prev[1]) up += tx - prev[1];
                    }
                    pNet[ni.Id] = new long[] { rx, tx };
                }
            }
            catch { }
            return new long[] { down, up };
        }

        public Snap Sample()
        {
            var s = new Snap();
            var now = DateTime.UtcNow;
            double secs = Math.Max(0.5, (now - pTime).TotalSeconds);
            pTime = now;

            long idle, kernel, user;
            GetSystemTimes(out idle, out kernel, out user);
            long dIdle = idle - pIdle, dTotal = (kernel - pKernel) + (user - pUser);
            pIdle = idle; pKernel = kernel; pUser = user;
            s.Cpu = dTotal > 0 ? Math.Max(0, Math.Min(100, (1.0 - (double)dIdle / dTotal) * 100)) : 0;

            var m = new MEMORYSTATUSEX();
            if (GlobalMemoryStatusEx(m))
            {
                s.Ram = m.dwMemoryLoad;
                s.RamUsedGB = (m.ullTotalPhys - m.ullAvailPhys) / 1073741824.0;
            }
            else { s.Ram = s.RamUsedGB = double.NaN; }

            if (diskIdle != null)
            {
                try
                {
                    s.DiskAct = Math.Max(0, Math.Min(100, 100 - diskIdle.NextValue()));
                    s.DiskRead = diskRead.NextValue() / 1048576.0;
                    s.DiskWrite = diskWrite.NextValue() / 1048576.0;
                }
                catch { s.DiskAct = s.DiskRead = s.DiskWrite = double.NaN; }
            }
            else { s.DiskAct = s.DiskRead = s.DiskWrite = double.NaN; }

            var net = ReadNet(false);
            s.NetDown = net[0] / 1024.0 / secs;
            s.NetUp = net[1] / 1024.0 / secs;

            s.Gpu = SampleGpu();
            return s;
        }

        public static void Power(out double percent, out double charging)
        {
            percent = charging = double.NaN;
            SYSTEM_POWER_STATUS p;
            if (!GetSystemPowerStatus(out p)) return;
            if (p.BatteryFlag == 128 || p.BatteryLifePercent == 255) return;
            percent = p.BatteryLifePercent;
            charging = p.ACLineStatus == 1 ? 1 : 0;
        }

        public static double FreeGB()
        {
            try
            {
                var root = Path.GetPathRoot(Environment.SystemDirectory);
                return new DriveInfo(root).AvailableFreeSpace / 1073741824.0;
            }
            catch { return double.NaN; }
        }

        public void Dispose()
        {
            if (diskIdle != null) { diskIdle.Dispose(); diskRead.Dispose(); diskWrite.Dispose(); }
        }
    }

    // 1분마다 CPU/메모리를 가장 많이 쓴 프로그램 찾기
    class ProcTracker
    {
        Dictionary<int, long> prev;
        DateTime prevTime;

        public void Measure(out string cpuName, out double cpuPct, out string ramName, out double ramMB)
        {
            cpuName = ""; cpuPct = double.NaN; ramName = ""; ramMB = double.NaN;
            var now = DateTime.UtcNow;
            var cur = new Dictionary<int, long>();
            var cpuBy = new Dictionary<string, long>();
            var ramBy = new Dictionary<string, long>();
            foreach (var p in Process.GetProcesses())
            {
                try
                {
                    if (p.Id == 0) continue;
                    string name = p.ProcessName;
                    long ws = 0;
                    try { ws = p.WorkingSet64; } catch { }
                    long v;
                    ramBy[name] = (ramBy.TryGetValue(name, out v) ? v : 0) + ws;
                    long ticks;
                    try { ticks = p.TotalProcessorTime.Ticks; } catch { continue; }
                    cur[p.Id] = ticks;
                    if (prev != null)
                    {
                        long before;
                        long delta = prev.TryGetValue(p.Id, out before) ? ticks - before : ticks;
                        if (delta > 0) cpuBy[name] = (cpuBy.TryGetValue(name, out v) ? v : 0) + delta;
                    }
                }
                catch { }
                finally { p.Dispose(); }
            }
            if (ramBy.Count > 0)
            {
                var top = ramBy.OrderByDescending(kv => kv.Value).First();
                ramName = top.Key; ramMB = top.Value / 1048576.0;
            }
            if (prev != null && cpuBy.Count > 0)
            {
                double elapsed = (now - prevTime).Ticks * (double)Environment.ProcessorCount;
                var top = cpuBy.OrderByDescending(kv => kv.Value).First();
                if (elapsed > 0) { cpuName = top.Key; cpuPct = Math.Min(100, top.Value / elapsed * 100); }
            }
            prev = cur;
            prevTime = now;
        }
    }

    // 눈에 보이지 않게 항상 실행되는 기록기
    static class Recorder
    {
        public static bool IsRunning()
        {
            Mutex m;
            if (Mutex.TryOpenExisting(Paths.MutexName, out m)) { m.Dispose(); return true; }
            return false;
        }

        static DateTime Trunc(DateTime t) { return new DateTime(t.Year, t.Month, t.Day, t.Hour, t.Minute, 0); }

        // 트레이 메뉴의 "지금 점검하기"가 켜요
        public static volatile bool CheckRequested;
        // 비서 점검이 끝나면 호출 (작업 스레드에서)
        public static event Action<Report> CheckDone;
        static int checking;

        static void StartCheck()
        {
            if (Interlocked.Exchange(ref checking, 1) == 1) return;
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    var r = Assistant.RunCheck();
                    var h = CheckDone;
                    if (h != null) h(r);
                }
                catch (Exception ex) { Paths.Log("assistant: " + ex.Message); }
                finally { Interlocked.Exchange(ref checking, 0); }
            });
        }

        // 기록 + 하루 한 번 비서 점검. 꺼짐 표시가 생기면 끝나요.
        public static void Loop(int delaySec)
        {
            try { Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
            if (delaySec > 0) Thread.Sleep(delaySec * 1000);
            Directory.CreateDirectory(Paths.MinuteDir);
            Directory.CreateDirectory(Paths.HourDir);
            Store.Maintenance();
            Paths.Log("recorder started");

            var sampler = new Sampler();
            var procs = new ProcTracker();
            string a, c; double b, d;
            procs.Measure(out a, out b, out c, out d);
            var samples = new List<Snap>();
            DateTime curMin = Trunc(DateTime.Now);
            DateTime lastMaint = DateTime.Today;
            DateTime firstCheckAt = DateTime.Now.AddMinutes(3);

            while (true)
            {
                Thread.Sleep(5000);
                if (File.Exists(Paths.OffFlag)) break;
                try
                {
                    var now = DateTime.Now;
                    var m = Trunc(now);
                    if (m != curMin)
                    {
                        if (samples.Count > 0) Flush(curMin, samples, procs);
                        samples.Clear();
                        curMin = m;
                        if (now.Date != lastMaint) { Store.Maintenance(); lastMaint = now.Date; }
                        if (now >= firstCheckAt)
                        {
                            var last = Assistant.LoadReport();
                            if (last == null || (now - last.CheckedAt).TotalHours >= 24) StartCheck();
                        }
                    }
                    if (CheckRequested) { CheckRequested = false; StartCheck(); }
                    samples.Add(sampler.Sample());
                }
                catch (Exception ex) { Paths.Log("loop: " + ex.Message); }
            }
            if (samples.Count > 0) { try { Flush(curMin, samples, procs); } catch { } }
            sampler.Dispose();
            Paths.Log("recorder stopped");
        }

        static double Avg(List<Snap> l, Func<Snap, double> f)
        {
            double s = 0; int n = 0;
            foreach (var x in l) { double v = f(x); if (!double.IsNaN(v)) { s += v; n++; } }
            return n == 0 ? double.NaN : s / n;
        }

        static void Flush(DateTime minute, List<Snap> l, ProcTracker procs)
        {
            var r = new Row();
            r.Time = minute;
            r.Cpu = Avg(l, x => x.Cpu); r.Ram = Avg(l, x => x.Ram); r.RamUsedGB = Avg(l, x => x.RamUsedGB);
            r.Gpu = Avg(l, x => x.Gpu); r.DiskAct = Avg(l, x => x.DiskAct); r.DiskRead = Avg(l, x => x.DiskRead);
            r.DiskWrite = Avg(l, x => x.DiskWrite); r.NetDown = Avg(l, x => x.NetDown); r.NetUp = Avg(l, x => x.NetUp);
            double bat, chg;
            Sampler.Power(out bat, out chg);
            r.Battery = bat; r.Charging = chg;
            r.FreeGB = Sampler.FreeGB();
            procs.Measure(out r.TopCpuName, out r.TopCpuPct, out r.TopRamName, out r.TopRamMB);
            Store.Append(Store.MinuteFile(minute), new[] { r });
        }
    }
}
