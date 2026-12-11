// PC 비서 - 비서 보고 화면 (주인이 알아보기 쉽게 "번역"해서 보여주는 곳)
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace PCMonitor
{
    partial class MainForm
    {
        Panel reportView;
        FlowLayoutPanel stack;
        System.Windows.Forms.Timer resizeTimer;
        int builtWidth = -1;
        DateTime shownCheckedAt = DateTime.MinValue;
        bool checkRunning;

        // ── 다크 모드: 창 제목 표시줄과 스크롤바도 어둡게 ──
        [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
        [System.Runtime.InteropServices.DllImport("uxtheme.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern int SetWindowTheme(IntPtr hwnd, string app, string idList);

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try
            {
                int on = 1;
                if (DwmSetWindowAttribute(Handle, 20, ref on, 4) != 0) DwmSetWindowAttribute(Handle, 19, ref on, 4);
            }
            catch { }
            try { SetWindowTheme(reportView.Handle, "DarkMode_Explorer", null); } catch { }
        }

        static Color LevelColor(Level lv)
        {
            switch (lv)
            {
                case Level.Critical: return Color.FromArgb(240, 149, 149);
                case Level.Warn: return Color.FromArgb(239, 170, 70);
                case Level.Info: return Color.FromArgb(133, 183, 235);
                default: return Color.FromArgb(151, 196, 89);
            }
        }

        void BuildReportView()
        {
            reportView = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Page };
            stack = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Location = new Point(Px(16), Px(4)), Padding = new Padding(0, 0, 0, Px(16)), BackColor = Page
            };
            reportView.Controls.Add(stack);
            resizeTimer = new System.Windows.Forms.Timer { Interval = 250 };
            resizeTimer.Tick += delegate { resizeTimer.Stop(); if (ContentWidth() != builtWidth) BuildReport(); };
            reportView.Resize += delegate { resizeTimer.Stop(); resizeTimer.Start(); };
        }

        int ContentWidth() { return Math.Max(Px(400), Math.Min(Px(900), reportView.ClientSize.Width - Px(48))); }

        // ── 카드 도우미 ──
        Panel Card(int w, out FlowLayoutPanel body)
        {
            // 바깥 판(테두리 색) 안에 1px 안쪽으로 흰 판을 넣어 테두리를 만들어요
            var card = new Panel { BackColor = Line, Padding = new Padding(1), Margin = new Padding(0, 0, 0, Px(12)), AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
            card.MinimumSize = new Size(w, 0);
            card.MaximumSize = new Size(w, 0);
            var inner = new Panel { BackColor = Surface, Padding = new Padding(Px(18), Px(14), Px(18), Px(14)), Margin = new Padding(0), Location = new Point(1, 1), AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
            inner.MinimumSize = new Size(w - 2, 0);
            inner.MaximumSize = new Size(w - 2, 0);
            body = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(0), Padding = new Padding(0), BackColor = Surface, Location = new Point(Px(18), Px(14)) };
            inner.Controls.Add(body);
            card.Controls.Add(inner);
            return card;
        }

        Label Lbl(string text, int width, float size, FontStyle style, Color color, int top = 0)
        {
            return new Label
            {
                Text = text, AutoSize = true, MaximumSize = new Size(width, 0), Font = new Font("Malgun Gothic", size, style),
                ForeColor = color, Margin = new Padding(0, top, 0, 0)
            };
        }

        Control Divider(int width)
        {
            return new Panel { Width = width, Height = 1, BackColor = Line, Margin = new Padding(0, Px(10), 0, Px(10)) };
        }

        // ── 화면 그리기 ──
        void BuildReport()
        {
            int w = ContentWidth();
            builtWidth = w;
            int inner = w - Px(36);
            var report = Assistant.LoadReport();
            shownCheckedAt = report != null ? report.CheckedAt : DateTime.MinValue;

            reportView.SuspendLayout();
            stack.SuspendLayout();
            foreach (Control c in stack.Controls.Cast<Control>().ToList()) c.Dispose();
            stack.Controls.Clear();
            stack.Left = Math.Max(Px(16), (reportView.ClientSize.Width - w) / 2);

            // 1) 한 줄 요약
            FlowLayoutPanel body;
            var summary = Card(w, out body);
            string head; Color headColor;
            var todo = report == null ? new List<Finding>() : report.Findings.Where(f => f.Level >= Level.Info).OrderByDescending(f => f.Level).ToList();
            if (report == null) { head = "아직 첫 점검 전이에요"; headColor = Ink; }
            else
            {
                var worst = report.Worst;
                int warnCount = todo.Count(f => f.Level >= Level.Warn);
                headColor = LevelColor(worst);
                if (worst == Level.Critical) head = "바로 확인이 필요한 일이 있어요";
                else if (worst == Level.Warn) head = string.Format("대체로 괜찮지만, 확인할 일이 {0}개 있어요", warnCount);
                else if (worst == Level.Info) head = string.Format("좋아요. 참고할 일이 {0}개 있어요", todo.Count);
                else head = "모두 좋아요. 컴퓨터가 건강해요";
            }
            body.Controls.Add(Lbl(head, inner, 14f, FontStyle.Bold, headColor));
            string sub = report == null
                ? "비서가 매일 한 번 컴퓨터를 점검해요. 지금 바로 점검할 수도 있어요."
                : string.Format("마지막 점검 {0} · 매일 한 번 자동으로 점검해요", report.CheckedAt.ToString("M월 d일 HH:mm"));
            body.Controls.Add(Lbl(sub, inner, 9f, FontStyle.Regular, Muted, Px(4)));
            var checkBtn = MakeButton(checkRunning ? "점검하는 중…" : "지금 점검하기");
            checkBtn.Margin = new Padding(0, Px(12), 0, 0);
            checkBtn.Click += delegate { RunCheckFromUI(); };
            body.Controls.Add(checkBtn);
            stack.Controls.Add(summary);

            // 2) 할 일
            if (todo.Count > 0)
            {
                var card = Card(w, out body);
                body.Controls.Add(Lbl("비서가 찾은 것", inner, 10.5f, FontStyle.Bold, Ink));
                bool first = true;
                foreach (var f in todo)
                {
                    if (!first) body.Controls.Add(Divider(inner)); else body.Controls.Add(new Panel { Height = Px(8), Width = 1, Margin = new Padding(0) });
                    first = false;
                    string tag = f.Level == Level.Critical ? "긴급" : f.Level == Level.Warn ? "확인 필요" : "참고";
                    body.Controls.Add(Lbl("● " + tag, inner, 8.5f, FontStyle.Bold, LevelColor(f.Level)));
                    body.Controls.Add(Lbl(f.Title, inner, 10.5f, FontStyle.Bold, Ink, Px(2)));
                    if (f.Detail.Length > 0) body.Controls.Add(Lbl(f.Detail, inner, 9f, FontStyle.Regular, Muted, Px(4)));
                    if (f.Action.Length > 0)
                    {
                        var b = MakeButton(f.ActionLabel);
                        b.Margin = new Padding(0, Px(8), 0, 0);
                        var ff = f;
                        b.Click += delegate { DoAction(ff); };
                        body.Controls.Add(b);
                    }
                }
                stack.Controls.Add(card);
            }

            // 3) 지난 7일 요약
            stack.Controls.Add(WeekCard(w, inner));

            // 4) 잘 되고 있는 것
            if (report != null)
            {
                var oks = report.Findings.Where(f => f.Level == Level.Ok).ToList();
                if (oks.Count > 0)
                {
                    var card = Card(w, out body);
                    body.Controls.Add(Lbl("잘 되고 있는 것", inner, 10.5f, FontStyle.Bold, Ink));
                    foreach (var f in oks)
                    {
                        body.Controls.Add(Lbl("✓  " + f.Title, inner, 9.5f, FontStyle.Regular, Ink, Px(8)));
                        if (f.Detail.Length > 0) body.Controls.Add(Lbl(f.Detail, inner - Px(20), 8.5f, FontStyle.Regular, Muted, Px(2)));
                    }
                    stack.Controls.Add(card);
                }
            }

            // 5) 비서가 한 일
            {
                var card = Card(w, out body);
                body.Controls.Add(Lbl("비서가 한 일 (최근 2주)", inner, 10.5f, FontStyle.Bold, Ink));
                var hist = Assistant.LoadHistory(14);
                if (hist.Count == 0)
                    body.Controls.Add(Lbl("아직 없어요. 7일 지난 임시파일 정리처럼 안전한 일만 알아서 하고, 그 밖의 일은 주인이 버튼을 눌러야 해요.", inner, 9f, FontStyle.Regular, Muted, Px(8)));
                foreach (var h in hist.Take(12))
                    body.Controls.Add(Lbl(h.Key.ToString("M/d HH:mm") + "   " + h.Value, inner, 9f, FontStyle.Regular, Ink, Px(8)));
                stack.Controls.Add(card);
            }

            stack.ResumeLayout();
            reportView.ResumeLayout();
        }

        Control WeekCard(int w, int inner)
        {
            FlowLayoutPanel body;
            var card = Card(w, out body);
            body.Controls.Add(Lbl("지난 7일 요약", inner, 10.5f, FontStyle.Bold, Ink));
            List<Row> rows;
            try { rows = Store.Load(DateTime.Now.AddDays(-7), DateTime.Now); } catch { rows = new List<Row>(); }
            if (rows.Count < 10)
            {
                body.Controls.Add(Lbl("기록이 더 쌓이면 일주일 동안의 흐름을 정리해 드릴게요.", inner, 9f, FontStyle.Regular, Muted, Px(8)));
                return card;
            }
            var lines = new List<string>();
            double hours = rows.Count / 60.0;
            lines.Add(string.Format("컴퓨터를 켜 둔 시간  약 {0}", hours >= 1 ? hours.ToString("0") + "시간" : (rows.Count + "분")));
            var cpu = rows.Where(r => !double.IsNaN(r.Cpu)).ToList();
            if (cpu.Count > 0) lines.Add(string.Format("CPU  평균 {0:0}% · 가장 바빴을 때 {1:0}%", cpu.Average(r => r.Cpu), cpu.Max(r => r.Cpu)));
            var ram = rows.Where(r => !double.IsNaN(r.Ram)).ToList();
            if (ram.Count > 0)
            {
                double frac = (double)ram.Count(r => r.Ram >= 85) / ram.Count * 100;
                lines.Add(string.Format("메모리  평균 {0:0}% · 85% 넘은 시간 {1:0}%", ram.Average(r => r.Ram), frac));
            }
            var top = rows.Where(r => !string.IsNullOrEmpty(r.TopRamName)).GroupBy(r => r.TopRamName).OrderByDescending(g => g.Count()).FirstOrDefault();
            if (top != null) lines.Add(string.Format("메모리를 가장 많이 쓴 프로그램  {0} (평균 {1:0.0}GB)", top.Key, top.Average(r => r.TopRamMB) / 1024));
            var free = rows.Where(r => !double.IsNaN(r.FreeGB)).ToList();
            if (free.Count > 1)
            {
                double diff = free.Last().FreeGB - free.First().FreeGB;
                lines.Add(string.Format("저장공간  {0:0.0}GB 남음 ({1})", free.Last().FreeGB,
                    Math.Abs(diff) < 0.1 ? "변화 거의 없음" : (diff < 0 ? string.Format("{0:0.0}GB 줄었음", -diff) : string.Format("{0:0.0}GB 늘었음", diff))));
            }
            foreach (var l in lines) body.Controls.Add(Lbl(l, inner, 9.5f, FontStyle.Regular, Ink, Px(8)));
            var b = MakeButton("그래프로 자세히 보기");
            b.Margin = new Padding(0, Px(12), 0, 0);
            b.Click += delegate { ShowGraphs(); };
            body.Controls.Add(b);
            return card;
        }

        void ReloadReportIfChanged()
        {
            var r = Assistant.LoadReport();
            var t = r != null ? r.CheckedAt : DateTime.MinValue;
            if (t != shownCheckedAt) BuildReport();
        }

        // ── 점검 / 조치 ──
        void RunCheckFromUI()
        {
            if (checkRunning) return;
            checkRunning = true;
            BuildReport();
            ThreadPool.QueueUserWorkItem(delegate
            {
                try { Assistant.RunCheck(); }
                catch (Exception ex) { Paths.Log("ui check: " + ex.Message); }
                try { BeginInvoke((MethodInvoker)delegate { checkRunning = false; BuildReport(); }); } catch { }
            });
        }

        void Open(string target)
        {
            try { Process.Start(target); }
            catch (Exception ex) { MessageBox.Show(this, "열지 못했어요.\n" + ex.Message, "PC 비서", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }

        void DoAction(Finding f)
        {
            switch (f.Action)
            {
                case "empty_recycle":
                    {
                        long items;
                        long size = Assistant.RecycleBinBytes(out items);
                        if (items == 0) { MessageBox.Show(this, "휴지통이 이미 비어 있어요.", "PC 비서"); RunCheckFromUI(); return; }
                        var ans = MessageBox.Show(this, string.Format("휴지통에 있는 파일 {0}개({1})를 영구 삭제해요.\n삭제하면 되살릴 수 없어요.\n\n휴지통을 비울까요?", items, Assistant.Size(size)),
                            "휴지통 비우기", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
                        if (ans != DialogResult.Yes) return;
                        if (!Assistant.EmptyRecycleBin(Handle)) MessageBox.Show(this, "휴지통을 비우지 못했어요.", "PC 비서");
                        RunCheckFromUI();
                        break;
                    }
                case "downloads_installers":
                    {
                        var list = Assistant.OldInstallers();
                        if (list.Count == 0) { RunCheckFromUI(); return; }
                        var names = string.Join("\n", list.Take(12).Select(x => "  · " + x.Name + "  (" + Assistant.Size(x.Length) + ")"));
                        if (list.Count > 12) names += string.Format("\n  · 외 {0}개", list.Count - 12);
                        var ans = MessageBox.Show(this, string.Format("다운로드 폴더의 오래된 설치 파일 {0}개({1})를 휴지통으로 옮겨요.\n휴지통에서 되살릴 수 있어요.\n\n{2}\n\n옮길까요?",
                            list.Count, Assistant.Size(list.Sum(x => x.Length)), names), "설치 파일 정리", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                        if (ans != DialogResult.Yes) return;
                        Assistant.MoveToRecycleBin(Handle, list);
                        RunCheckFromUI();
                        break;
                    }
                case "open_downloads": Open(Assistant.DownloadsDir()); break;
                case "open_startup": Open("ms-settings:startupapps"); break;
                case "open_update": Open("ms-settings:windowsupdate"); break;
                case "open_security": Open("windowsdefender:"); break;
                case "open_graphs": ShowGraphs(); break;
            }
        }
    }
}
