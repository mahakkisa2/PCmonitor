// 내 PC 모니터 - 화면 (열었을 때만 실행)
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using System.Windows.Forms.DataVisualization.Charting;

namespace PCMonitor
{
    static class Program
    {
        [DllImport("user32.dll")]
        static extern bool SetProcessDPIAware();

        [STAThread]
        static void Main(string[] args)
        {
            int idx = Array.IndexOf(args, "--record");
            if (idx >= 0)
            {
                int delay = 0;
                int di = Array.IndexOf(args, "--delay");
                if (di >= 0 && di + 1 < args.Length) int.TryParse(args[di + 1], out delay);
                TrayContext.RunRecorder(delay);
                return;
            }
            if (Array.IndexOf(args, "--check") >= 0)
            {
                // 점검만 실행하고 끝내기 (창 없음)
                try { Assistant.RunCheck(); } catch (Exception ex) { Paths.Log("check: " + ex.Message); }
                return;
            }
            try { SetProcessDPIAware(); } catch { }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            var form = new MainForm();
            if (Array.IndexOf(args, "--graphs") >= 0) form.StartWithGraphs = true;
            int si = Array.IndexOf(args, "--snapshot");
            if (si >= 0 && si + 1 < args.Length)
            {
                // 점검용: 화면을 그림 파일로 저장하고 종료
                string file = args[si + 1];
                form.Shown += delegate
                {
                    var t = new Timer { Interval = 3000 };
                    t.Tick += delegate
                    {
                        t.Stop();
                        using (var bmp = new Bitmap(form.Width, form.Height))
                        {
                            form.DrawToBitmap(bmp, new Rectangle(0, 0, form.Width, form.Height));
                            bmp.Save(file, System.Drawing.Imaging.ImageFormat.Png);
                        }
                        form.Close();
                    };
                    t.Start();
                };
            }
            Application.Run(form);
        }
    }

    partial class MainForm : Form
    {
        class ChartInfo
        {
            public Chart Chart;
            public string Title, Unit, Fmt;
            public Func<Row, double>[] Getters;
            public string[] Names;
            public Func<Row, string> Extra;
        }

        static readonly string[] RangeNames = { "1시간", "6시간", "하루", "일주일", "한 달", "1년" };
        static readonly TimeSpan[] RangeSpans = { TimeSpan.FromHours(1), TimeSpan.FromHours(6), TimeSpan.FromDays(1), TimeSpan.FromDays(7), TimeSpan.FromDays(30), TimeSpan.FromDays(365) };
        static readonly TimeSpan[] Buckets = { TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(10), TimeSpan.FromHours(1), TimeSpan.FromHours(6) };

        static readonly Color Ink = Color.FromArgb(232, 230, 225);
        static readonly Color Muted = Color.FromArgb(158, 156, 150);
        static readonly Color Line = Color.FromArgb(56, 56, 54);
        static readonly Color Page = Color.FromArgb(24, 24, 23);
        static readonly Color Selected = Color.FromArgb(64, 64, 61);
        static readonly Color Surface = Color.FromArgb(33, 33, 32);
        static readonly Color BtnBg = Color.FromArgb(40, 40, 38);
        static readonly Color Grid = Color.FromArgb(46, 46, 44);
        static readonly Color Good = Color.FromArgb(151, 196, 89);
        static readonly Color Bad = Color.FromArgb(240, 149, 149);

        readonly List<ChartInfo> charts = new List<ChartInfo>();
        readonly List<Button> rangeButtons = new List<Button>();
        int rangeIdx = 0;
        float S = 1f;
        Label liveLabel, statusLabel, lastLabel;
        Button recButton;
        Sampler live;
        Timer liveTimer, reloadTimer;

        public bool StartWithGraphs;
        Panel graphView;
        Button reportTab, graphTab;

        int Px(float v) { return (int)Math.Round(v * S); }

        public MainForm()
        {
            using (var g = CreateGraphics()) S = g.DpiX / 96f;
            Text = "PC 비서";
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            Font = new Font("Malgun Gothic", 9f);
            BackColor = Page;
            ForeColor = Ink;
            StartPosition = FormStartPosition.CenterScreen;
            var wa = Screen.PrimaryScreen.WorkingArea;
            Size = new Size(Math.Min(Px(1280), wa.Width - Px(40)), Math.Min(Px(880), wa.Height - Px(40)));
            MinimumSize = new Size(Px(760), Px(560));

            graphView = new Panel { Dock = DockStyle.Fill, BackColor = Page, Visible = false };
            BuildCharts();
            BuildGraphBar();
            BuildReportView();
            Controls.Add(graphView);
            Controls.Add(reportView);
            BuildHeader();

            Load += delegate
            {
                UpdateRecState();
                BuildReport();
                liveTimer = new Timer { Interval = 2000 };
                liveTimer.Tick += delegate { UpdateLive(); };
                reloadTimer = new Timer { Interval = 60000 };
                reloadTimer.Tick += delegate
                {
                    UpdateRecState();
                    if (graphView.Visible) ReloadCharts();
                    else ReloadReportIfChanged();
                };
                reloadTimer.Start();
                if (StartWithGraphs) ShowGraphs(); else ShowReport();
            };
            FormClosed += delegate
            {
                if (liveTimer != null) liveTimer.Stop();
                if (reloadTimer != null) reloadTimer.Stop();
                if (live != null) live.Dispose();
            };
        }

        Button MakeButton(string text)
        {
            var b = new Button();
            b.Text = text;
            b.AutoSize = true;
            b.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderColor = Color.FromArgb(78, 78, 75);
            b.FlatAppearance.MouseOverBackColor = Color.FromArgb(54, 54, 52);
            b.BackColor = BtnBg;
            b.Padding = new Padding(Px(6), Px(2), Px(6), Px(2));
            b.Margin = new Padding(0, 0, Px(6), 0);
            b.Cursor = Cursors.Hand;
            return b;
        }

        void ShowReport()
        {
            graphView.Visible = false;
            reportView.Visible = true;
            reportTab.BackColor = Selected; graphTab.BackColor = BtnBg;
            if (liveTimer != null) liveTimer.Stop();
            if (live != null) { live.Dispose(); live = null; }
        }

        void ShowGraphs()
        {
            reportView.Visible = false;
            graphView.Visible = true;
            graphTab.BackColor = Selected; reportTab.BackColor = BtnBg;
            ReloadCharts();
            if (live == null) live = new Sampler();
            liveTimer.Start();
        }

        void BuildHeader()
        {
            var header = new Panel { Dock = DockStyle.Top, Height = Px(56), Padding = new Padding(Px(16), Px(12), Px(16), Px(4)), BackColor = Page };

            var row1 = new Panel { Dock = DockStyle.Top, Height = Px(36) };
            var left = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, AutoSize = false };
            var title = new Label { Text = "PC 비서", Font = new Font("Malgun Gothic", 13f, FontStyle.Bold), AutoSize = true, Margin = new Padding(0, Px(2), Px(18), 0) };
            left.Controls.Add(title);
            reportTab = MakeButton("비서 보고");
            reportTab.Click += delegate { ShowReport(); };
            graphTab = MakeButton("그래프");
            graphTab.Click += delegate { ShowGraphs(); };
            left.Controls.Add(reportTab);
            left.Controls.Add(graphTab);
            var right = new FlowLayoutPanel { Dock = DockStyle.Right, AutoSize = true, WrapContents = false, FlowDirection = FlowDirection.LeftToRight };
            statusLabel = new Label { AutoSize = true, Margin = new Padding(0, Px(6), Px(8), 0) };
            recButton = MakeButton("기록 끄기");
            recButton.Margin = new Padding(0);
            recButton.Click += delegate { ToggleRecording(); };
            right.Controls.Add(statusLabel);
            right.Controls.Add(recButton);
            row1.Controls.Add(left);
            row1.Controls.Add(right);

            header.Controls.Add(row1);
            Controls.Add(header);
        }

        // 그래프 화면 위쪽: 기간 버튼 + 지금 값
        void BuildGraphBar()
        {
            var bar = new Panel { Dock = DockStyle.Top, Height = Px(68), Padding = new Padding(Px(16), Px(4), Px(16), 0), BackColor = Page };
            var ranges = new FlowLayoutPanel { Dock = DockStyle.Top, Height = Px(34), WrapContents = false };
            for (int i = 0; i < RangeNames.Length; i++)
            {
                var b = MakeButton(RangeNames[i]);
                int k = i;
                b.Click += delegate { rangeIdx = k; ReloadCharts(); };
                rangeButtons.Add(b);
                ranges.Controls.Add(b);
            }
            var row2 = new Panel { Dock = DockStyle.Top, Height = Px(30) };
            liveLabel = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, ForeColor = Muted, Text = "지금  측정 준비 중…" };
            lastLabel = new Label { Dock = DockStyle.Right, AutoSize = false, Width = Px(320), TextAlign = ContentAlignment.MiddleRight, ForeColor = Muted };
            row2.Controls.Add(liveLabel);
            row2.Controls.Add(lastLabel);
            bar.Controls.Add(row2);
            bar.Controls.Add(ranges);
            graphView.Controls.Add(bar);
        }

        void BuildCharts()
        {
            var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 4, Padding = new Padding(Px(10), 0, Px(10), Px(10)), BackColor = Page };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            for (int i = 0; i < 4; i++) grid.RowStyles.Add(new RowStyle(SizeType.Percent, 25));

            Add(grid, "CPU 사용률", "%", "0", 100, new[] { "CPU" }, new Func<Row, double>[] { r => r.Cpu }, new[] { Color.FromArgb(96, 165, 240) },
                r => string.IsNullOrEmpty(r.TopCpuName) ? "" : string.Format("\n가장 많이 쓴 프로그램: {0} ({1:0}%)", r.TopCpuName, r.TopCpuPct));
            Add(grid, "메모리(램) 사용률", "%", "0", 100, new[] { "메모리" }, new Func<Row, double>[] { r => r.Ram }, new[] { Color.FromArgb(239, 159, 39) },
                r => (double.IsNaN(r.RamUsedGB) ? "" : string.Format("\n사용 중: {0:0.0}GB", r.RamUsedGB)) +
                     (string.IsNullOrEmpty(r.TopRamName) ? "" : string.Format("\n가장 많이 쓴 프로그램: {0} ({1:0.0}GB)", r.TopRamName, r.TopRamMB / 1024)));
            Add(grid, "그래픽(GPU) 사용률", "%", "0", 100, new[] { "GPU" }, new Func<Row, double>[] { r => r.Gpu }, new[] { Color.FromArgb(165, 156, 245) }, null);
            Add(grid, "디스크 사용률", "%", "0", 100, new[] { "디스크" }, new Func<Row, double>[] { r => r.DiskAct }, new[] { Color.FromArgb(70, 200, 150) }, null);
            Add(grid, "디스크 읽기 / 쓰기", "MB/s", "0.0", double.NaN, new[] { "읽기", "쓰기" }, new Func<Row, double>[] { r => r.DiskRead, r => r.DiskWrite },
                new[] { Color.FromArgb(70, 200, 150), Color.FromArgb(240, 128, 90) }, null);
            Add(grid, "인터넷 다운로드 / 업로드", "KB/s", "0", double.NaN, new[] { "다운로드", "업로드" }, new Func<Row, double>[] { r => r.NetDown, r => r.NetUp },
                new[] { Color.FromArgb(237, 120, 160), Color.FromArgb(165, 156, 245) }, null);
            Add(grid, "배터리", "%", "0", 100, new[] { "배터리" }, new Func<Row, double>[] { r => r.Battery }, new[] { Color.FromArgb(151, 196, 89) },
                r => double.IsNaN(r.Charging) ? "" : (r.Charging >= 0.5 ? "\n충전 중" : "\n배터리 사용 중"));
            Add(grid, "C 드라이브 남은 공간", "GB", "0.0", double.NaN, new[] { "남은 공간" }, new Func<Row, double>[] { r => r.FreeGB }, new[] { Color.FromArgb(110, 170, 235) }, null);

            graphView.Controls.Add(grid);
        }

        void Add(TableLayoutPanel grid, string title, string unit, string fmt, double maxY, string[] names, Func<Row, double>[] getters, Color[] colors, Func<Row, string> extra)
        {
            var ch = new Chart { Dock = DockStyle.Fill, BackColor = Surface, Margin = new Padding(Px(6)) };
            ch.AntiAliasing = AntiAliasingStyles.All;
            ch.TextAntiAliasingQuality = TextAntiAliasingQuality.High;
            ch.BorderlineColor = Line;
            ch.BorderlineDashStyle = ChartDashStyle.Solid;
            ch.BorderlineWidth = 1;

            var area = new ChartArea("a") { BackColor = Surface };
            area.Position = new ElementPosition(0, 14, 100, 86);
            area.AxisX.LabelStyle.Font = new Font("Malgun Gothic", 8f);
            area.AxisY.LabelStyle.Font = new Font("Malgun Gothic", 8f);
            area.AxisX.LabelStyle.ForeColor = Muted;
            area.AxisY.LabelStyle.ForeColor = Muted;
            area.AxisX.LineColor = Line;
            area.AxisY.LineColor = Color.Transparent;
            area.AxisX.MajorGrid.LineColor = Grid;
            area.AxisY.MajorGrid.LineColor = Grid;
            area.AxisX.MajorTickMark.Enabled = false;
            area.AxisY.MajorTickMark.Enabled = false;
            area.AxisY.Minimum = 0;
            if (!double.IsNaN(maxY)) { area.AxisY.Maximum = maxY; area.AxisY.Interval = 25; }
            area.AxisX.IsMarginVisible = false;
            ch.ChartAreas.Add(area);

            var t = new Title(title) { Alignment = ContentAlignment.TopLeft, Font = new Font("Malgun Gothic", 9.5f, FontStyle.Bold), ForeColor = Ink };
            t.Position = new ElementPosition(1.5f, 2, 97, 12);
            ch.Titles.Add(t);

            if (names.Length > 1)
            {
                var lg = new Legend("l") { Docking = Docking.Top, Alignment = StringAlignment.Far, BackColor = Color.Transparent, Font = new Font("Malgun Gothic", 8f), ForeColor = Muted };
                lg.Position = new ElementPosition(66, 2, 33, 12);
                ch.Legends.Add(lg);
            }

            for (int i = 0; i < names.Length; i++)
            {
                var s = new Series(names[i]) { ChartType = SeriesChartType.Line, ChartArea = "a", Color = colors[i], BorderWidth = Math.Max(1, Px(1.6f)), XValueType = ChartValueType.DateTime, IsVisibleInLegend = names.Length > 1 };
                if (names.Length > 1) s.Legend = "l";
                s.EmptyPointStyle.Color = Color.Transparent;
                s.EmptyPointStyle.BorderWidth = 0;
                ch.Series.Add(s);
            }

            grid.Controls.Add(ch);
            charts.Add(new ChartInfo { Chart = ch, Title = title, Unit = unit, Fmt = fmt, Getters = getters, Names = names, Extra = extra });
        }

        void ReloadCharts()
        {
            for (int i = 0; i < rangeButtons.Count; i++)
            {
                rangeButtons[i].BackColor = i == rangeIdx ? Selected : BtnBg;
                rangeButtons[i].Font = new Font("Malgun Gothic", 9f, i == rangeIdx ? FontStyle.Bold : FontStyle.Regular);
            }
            var to = DateTime.Now;
            var from = to - RangeSpans[rangeIdx];
            var bucket = Buckets[rangeIdx];
            List<Row> rows;
            try { rows = Row.Aggregate(Store.Load(from, to), bucket); }
            catch (Exception ex) { Paths.Log("load: " + ex.Message); rows = new List<Row>(); }

            string xFmt = RangeSpans[rangeIdx].TotalDays <= 1 ? "HH:mm" : (RangeSpans[rangeIdx].TotalDays <= 31 ? "M/d" : "yy/M");
            string tipFmt = bucket.TotalMinutes < 60 ? "M월 d일 HH:mm" : "M월 d일 HH시";

            foreach (var ci in charts) Fill(ci, rows, from, to, bucket, xFmt, tipFmt);

            if (rows.Count == 0) lastLabel.Text = "아직 기록이 없어요. 1~2분 뒤에 첫 기록이 생겨요.";
            else lastLabel.Text = "마지막 기록 " + rows[rows.Count - 1].Time.ToString(tipFmt) + " · 1분마다 자동 새로고침";
        }

        void Fill(ChartInfo ci, List<Row> rows, DateTime from, DateTime to, TimeSpan bucket, string xFmt, string tipFmt)
        {
            var ch = ci.Chart;
            var area = ch.ChartAreas[0];
            ch.Series.SuspendUpdates();
            foreach (var s in ch.Series) s.Points.Clear();

            DateTime? prev = null;
            int n = ci.Getters.Length;
            var stats = new List<double>[n];
            var lasts = new double[n];
            for (int k = 0; k < n; k++) { stats[k] = new List<double>(); lasts[k] = double.NaN; }
            foreach (var r in rows)
            {
                bool gap = prev.HasValue && (r.Time - prev.Value).TotalMinutes > bucket.TotalMinutes * 2.5;
                var tip = r.Time.ToString(tipFmt);
                for (int k = 0; k < ci.Getters.Length; k++)
                {
                    double v = ci.Getters[k](r);
                    if (!double.IsNaN(v)) tip += string.Format("\n{0}: {1} {2}", ci.Names[k], v.ToString(ci.Fmt), ci.Unit);
                }
                if (ci.Extra != null) tip += ci.Extra(r);

                for (int k = 0; k < ci.Getters.Length; k++)
                {
                    var s = ch.Series[k];
                    double v = ci.Getters[k](r);
                    if (gap)
                    {
                        int gi = s.Points.AddXY(prev.Value.AddMinutes(bucket.TotalMinutes).ToOADate(), 0);
                        s.Points[gi].IsEmpty = true;
                    }
                    int i = s.Points.AddXY(r.Time.ToOADate(), double.IsNaN(v) ? 0 : v);
                    if (double.IsNaN(v)) s.Points[i].IsEmpty = true;
                    else
                    {
                        s.Points[i].ToolTip = tip;
                        stats[k].Add(v); lasts[k] = v;
                    }
                }
                prev = r.Time;
            }
            ch.Series.ResumeUpdates();

            area.AxisX.Minimum = from.ToOADate();
            area.AxisX.Maximum = to.ToOADate();
            area.AxisX.LabelStyle.Format = xFmt;
            area.AxisX.IntervalAutoMode = IntervalAutoMode.VariableCount;

            string u = ci.Unit == "%" ? "%" : " " + ci.Unit;
            if (stats[0].Count == 0) ch.Titles[0].Text = ci.Title + "    기록 없음";
            else if (n == 1)
            {
                ch.Titles[0].Text = string.Format("{0}    지금 {1}{4} · 평균 {2}{4} · 최고 {3}{4}",
                    ci.Title, lasts[0].ToString(ci.Fmt), stats[0].Average().ToString(ci.Fmt), stats[0].Max().ToString(ci.Fmt), u);
            }
            else
            {
                // 두 줄 그래프: "지금 a / b · 최고 a / b 단위" (범례 순서와 같음)
                var now = new List<string>(); var max = new List<string>();
                for (int k = 0; k < n; k++)
                {
                    now.Add(double.IsNaN(lasts[k]) ? "-" : lasts[k].ToString(ci.Fmt));
                    max.Add(stats[k].Count == 0 ? "-" : stats[k].Max().ToString(ci.Fmt));
                }
                ch.Titles[0].Text = string.Format("{0}    지금 {1} · 최고 {2}{3}", ci.Title, string.Join(" / ", now), string.Join(" / ", max), u);
            }
            ch.Invalidate();
        }

        void UpdateLive()
        {
            try
            {
                var s = live.Sample();
                var parts = new List<string>();
                parts.Add(string.Format("CPU {0:0}%", s.Cpu));
                if (!double.IsNaN(s.Ram)) parts.Add(string.Format("메모리 {0:0}% ({1:0.0}GB)", s.Ram, s.RamUsedGB));
                if (!double.IsNaN(s.Gpu)) parts.Add(string.Format("GPU {0:0}%", s.Gpu));
                if (!double.IsNaN(s.DiskAct)) parts.Add(string.Format("디스크 {0:0}%", s.DiskAct));
                parts.Add(string.Format("다운로드 {0}", Rate(s.NetDown)));
                parts.Add(string.Format("업로드 {0}", Rate(s.NetUp)));
                double bat, chg;
                Sampler.Power(out bat, out chg);
                if (!double.IsNaN(bat)) parts.Add(string.Format("배터리 {0:0}%{1}", bat, chg >= 0.5 ? " 충전 중" : ""));
                liveLabel.Text = "지금   " + string.Join("   ·   ", parts);
            }
            catch (Exception ex) { if (live != null) liveLabel.Text = "지금   측정 실패: " + ex.Message; }
        }

        static string Rate(double kbs)
        {
            if (double.IsNaN(kbs)) return "-";
            return kbs >= 1024 ? string.Format("{0:0.0}MB/s", kbs / 1024) : string.Format("{0:0}KB/s", kbs);
        }

        void UpdateRecState()
        {
            bool off = File.Exists(Paths.OffFlag);
            bool running = Recorder.IsRunning();
            if (off)
            {
                statusLabel.Text = "○ 비서 쉬는 중 (기록·점검 꺼짐)";
                statusLabel.ForeColor = Muted;
                recButton.Text = "비서 깨우기";
            }
            else if (running)
            {
                statusLabel.Text = "● 비서가 지켜보는 중";
                statusLabel.ForeColor = Good;
                recButton.Text = "비서 쉬게 하기";
            }
            else
            {
                statusLabel.Text = "○ 비서가 멈춰 있어요";
                statusLabel.ForeColor = Bad;
                recButton.Text = "비서 깨우기";
            }
        }

        void ToggleRecording()
        {
            bool off = File.Exists(Paths.OffFlag);
            bool running = Recorder.IsRunning();
            try
            {
                if (!off && running)
                {
                    var ans = MessageBox.Show(this, "비서를 쉬게 하면 기록과 매일 점검이 멈춰요.\n다시 깨울 때까지의 추이는 남지 않고, 컴퓨터를 다시 켜도 쉬는 상태로 유지돼요.\n\n비서를 쉬게 할까요?",
                        "비서 쉬게 하기", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                    if (ans != DialogResult.Yes) return;
                    Directory.CreateDirectory(Paths.Root);
                    File.WriteAllText(Paths.OffFlag, "off");
                    statusLabel.Text = "기록 멈추는 중…";
                    var t = new Timer { Interval = 6000 };
                    t.Tick += delegate { t.Stop(); t.Dispose(); UpdateRecState(); };
                    t.Start();
                    return;
                }
                if (off) File.Delete(Paths.OffFlag);
                if (!Recorder.IsRunning())
                    Process.Start(new ProcessStartInfo(Application.ExecutablePath, "--record --delay 0") { UseShellExecute = false });
                statusLabel.Text = "기록 시작하는 중…";
                var t2 = new Timer { Interval = 2000 };
                t2.Tick += delegate { t2.Stop(); t2.Dispose(); UpdateRecState(); };
                t2.Start();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "기록 상태를 바꾸지 못했어요.\n" + ex.Message, "내 PC 모니터", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
    }
}
