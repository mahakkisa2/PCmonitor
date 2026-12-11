// PC 비서 - 작업 표시줄 트레이 아이콘과 알림 (기록기 프로세스 안에서 실행)
using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace PCMonitor
{
    class TrayContext : ApplicationContext
    {
        readonly NotifyIcon icon;
        readonly Control invoker;

        public TrayContext()
        {
            invoker = new Control();
            var h = invoker.Handle; // 다른 스레드에서 화면 작업을 넘겨받기 위해 미리 만들어 둠

            var menu = new ContextMenuStrip();
            menu.Items.Add("PC 비서 열기", null, delegate { OpenApp(); });
            menu.Items.Add("지금 점검하기", null, delegate
            {
                Recorder.CheckRequested = true;
                icon.ShowBalloonTip(3000, "PC 비서", "점검을 시작했어요. 1분쯤 걸려요.", ToolTipIcon.None);
            });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("기록과 점검 끄기", null, delegate
            {
                var ans = MessageBox.Show("기록과 자동 점검을 끌까요?\n다시 켤 때까지 추이가 남지 않고, 컴퓨터를 다시 켜도 꺼진 상태로 유지돼요.\n(PC 비서 앱의 '기록 켜기'로 다시 켤 수 있어요.)",
                    "PC 비서", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (ans != DialogResult.Yes) return;
                try { Directory.CreateDirectory(Paths.Root); File.WriteAllText(Paths.OffFlag, "off"); } catch { }
            });

            icon = new NotifyIcon();
            try { icon.Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { icon.Icon = SystemIcons.Application; }
            icon.Text = "PC 비서 · 컴퓨터를 지켜보는 중";
            icon.ContextMenuStrip = menu;
            icon.DoubleClick += delegate { OpenApp(); };
            icon.BalloonTipClicked += delegate { OpenApp(); };
            icon.Visible = true;

            Recorder.CheckDone += OnCheckDone;
        }

        void OnCheckDone(Report r)
        {
            var fresh = Assistant.TakeNewAlerts(r);
            UpdateText(r);
            if (fresh.Count == 0) return;
            string text = fresh[0].Title + (fresh.Count > 1 ? string.Format(" 외 {0}개", fresh.Count - 1) : "") + "\n눌러서 자세히 보기";
            var lv = fresh.Max(f => f.Level);
            try
            {
                invoker.BeginInvoke((MethodInvoker)delegate
                {
                    icon.ShowBalloonTip(10000, lv == Level.Critical ? "PC 비서 · 바로 확인해 주세요" : "PC 비서 · 확인할 일이 있어요", text,
                        lv == Level.Critical ? ToolTipIcon.Warning : ToolTipIcon.Info);
                });
            }
            catch { }
        }

        void UpdateText(Report r)
        {
            int n = r.Findings.Count(f => f.Level >= Level.Info);
            string t = n == 0 ? "PC 비서 · 모두 좋아요" : string.Format("PC 비서 · 확인할 일 {0}개", n);
            try { invoker.BeginInvoke((MethodInvoker)delegate { icon.Text = t.Length > 63 ? t.Substring(0, 63) : t; }); } catch { }
        }

        void OpenApp()
        {
            try { Process.Start(new ProcessStartInfo(Application.ExecutablePath) { UseShellExecute = false }); } catch { }
        }

        // 기록 루프가 끝나면(기록 끄기) 트레이도 정리
        public void Finish()
        {
            try
            {
                invoker.BeginInvoke((MethodInvoker)delegate
                {
                    icon.Visible = false;
                    icon.Dispose();
                    ExitThread();
                });
            }
            catch { }
        }

        public static void RunRecorder(int delaySec)
        {
            bool created;
            using (var mutex = new Mutex(true, Paths.MutexName, out created))
            {
                if (!created) return;
                if (File.Exists(Paths.OffFlag)) return;
                Application.EnableVisualStyles();
                var ctx = new TrayContext();
                var worker = new Thread(delegate ()
                {
                    try { Recorder.Loop(delaySec); }
                    catch (Exception ex) { Paths.Log("recorder: " + ex.Message); }
                    ctx.Finish();
                });
                worker.IsBackground = true;
                worker.Start();
                Application.Run(ctx);
            }
        }
    }
}
