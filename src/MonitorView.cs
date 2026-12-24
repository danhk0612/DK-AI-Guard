using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Windows.Forms;

partial class App
{
    readonly DataGridView watchers = Grid("감시 경로");
    readonly List<WatchService> monitors = new List<WatchService>();
    readonly Timer refresh = new Timer { Interval = 1500 };
    readonly Label monitorState = Caption("감시 꺼짐 · 폴더를 추가하면 해당 위치만 감시합니다.");
    readonly string prefsPath = Path.Combine(home, "settings.dat");
    bool resumeWatch, includeExisting;
    int retentionDays;

    WatchService SelectedWatch => watchers.CurrentRow?.Tag as WatchService;

    protected override void WndProc(ref Message m)
    {
        // User-initiated wakes can send RESUMESUSPEND after RESUMEAUTOMATIC.
        // Handle only the common event and leave all disk work to the watch timer.
        const int wmPowerBroadcast = 0x0218, resumeAutomatic = 0x0012;
        if (m.Msg == wmPowerBroadcast && m.WParam.ToInt64() == resumeAutomatic)
        {
            foreach (var monitor in monitors) monitor.Retry();
            m.Result = new IntPtr(1);
            return;
        }
        base.WndProc(ref m);
    }

    void MonitorView()
    {
        var page = Rows(0,48,-100,0);
        page.Controls.Add(Bar(ButtonFor("감시 폴더 추가", () => {
            using (var dialog = new FolderBrowserDialog { ShowNewFolderButton = false })
                if (dialog.ShowDialog(this) == DialogResult.OK && Ask("아래 폴더와 하위 AI 파일을 지금부터 확인할까요?\n" + dialog.SelectedPath))
                    AddWatch(dialog.SelectedPath);
        },true),ButtonFor("일시 중지", () => SelectedWatch?.Pause()),ButtonFor("재개", () => SelectedWatch?.Resume()),
            ButtonFor("다시 연결", () => SelectedWatch?.Retry())));
        page.Controls.Add(monitorState);
        foreach (string title in new[] {"경로","상태","마지막 확인","최근 결과"}) watchers.Columns.Add(title,title);
        watchers.Columns[0].FillWeight = 165;
        page.Controls.Add(watchers);
        page.Controls.Add(Bar(ButtonFor("최근 근거 보기", () => {
            var w = SelectedWatch;
            if (w == null || w.LastScan == null) { monitorState.Text = "아직 검사 기록이 없습니다."; return; }
            ShowResults(w.LastScan,null);
            Navigate(ResultPage);
        }), ButtonFor("감시 중지 및 목록 제거", RemoveWatch)));
        Page("변경 감시","작은 AI 폴더를 선택하세요. 변경 후 해당 폴더를 다시 검사하며 실행 전 차단을 보장하지 않습니다.",page);
        refresh.Tick += (o,e) => RefreshMonitors();
        refresh.Start();
    }

    void SavePreferences(WatchService removing = null)
    {
        Directory.CreateDirectory(home);
        new Preferences { KeepTray = keepTray, ResumeWatch = resumeWatch,
            RetentionDays = retentionDays, IncludeExisting = includeExisting,
            Paths = resumeWatch ? monitors.Where(k => k != removing).Select(k => k.Root).ToArray() : new string[0] }.Save(prefsPath);
    }

    void AddWatch(string path)
    {
        AttachWatch(path,resumeWatch);
    }

    void AttachWatch(string path, bool persist)
    {
        if (monitors.Count >= 32) throw new InvalidOperationException();
        string root = Path.GetFullPath(path).TrimEnd('\\') + "\\";
        if (monitors.Any(k => root.StartsWith(k.Root + "\\",StringComparison.OrdinalIgnoreCase) ||
            (k.Root + "\\").StartsWith(root,StringComparison.OrdinalIgnoreCase)))
        {
            monitorState.Text = "이미 감시 중인 경로와 겹칩니다.";
            return;
        }
        WatchService service = null;
        service = new WatchService(root,home,scan => {
            if (IsDisposed || Disposing || !IsHandleCreated) return;
            BeginInvoke((Action)(() => {
                if (service == null || !monitors.Contains(service) || service.Paused) return;
                footer.Text = "변경 감시 · " + scan.Outcome;
                try
                {
                    string report = NewReport();
                    using (var w = new StreamWriter(new FileStream(report,FileMode.CreateNew,FileAccess.Write)))
                    {
                        w.WriteLine("변경 감시 · " + service.Root);
                        w.WriteLine(scan.Outcome);
                        foreach (var f in scan.Findings)
                            w.WriteLine(String.Join(" | ",f.Tool,f.Path,f.Rule,f.Version,f.Location,f.Reason,f.Action));
                    }
                    Remember(ScanRecord.Create(report,"변경 감시",new[] { service.Root },scan.Outcome));
                }
                catch { footer.Text += " · 기록 저장 실패"; }
                if (!Visible && (scan.review > 0 || scan.UncheckedCount > 0))
                    tray.ShowBalloonTip(4000,"변경 감시",scan.Outcome,ToolTipIcon.Warning);
                RefreshMonitors();
            }));
        });
        monitors.Add(service);
        if (persist)
        {
            try { SavePreferences(); }
            catch
            {
                monitors.Remove(service);
                service.Dispose();
                footer.Text = "목록 저장 실패 · 새 감시를 취소했습니다. 권한과 잠금을 확인하세요.";
                return;
            }
        }
        watchers.Rows[watchers.Rows.Add(service.Root,service.Status,"대기","—")].Tag = service;
        RefreshMonitors();
    }

    void RemoveWatch()
    {
        var w = SelectedWatch;
        if (w == null) return;
        try { if (resumeWatch) SavePreferences(w); }
        catch
        {
            w.Pause();
            footer.Text = "감시 일시 중지 · 목록 저장 실패로 재시작 시 다시 연결될 수 있습니다. 권한 확인 후 제거하세요.";
            return;
        }
        w.Dispose();
        monitors.Remove(w);
        watchers.Rows.Remove(watchers.CurrentRow);
        RefreshMonitors();
    }

    void RefreshMonitors()
    {
        foreach (DataGridViewRow row in watchers.Rows.Cast<DataGridViewRow>().ToArray())
        {
            var w = row.Tag as WatchService;
            if (w == null) continue;
            row.Cells[1].Value = w.Status;
            row.Cells[2].Value = w.LastChecked?.ToString("MM-dd HH:mm:ss") ?? "대기";
            row.Cells[3].Value = w.LastScan?.Outcome ?? "—";
        }
        string status = monitors.Count == 0 ? "감시 꺼짐" : "선택 " + monitors.Count + "곳 · 일시 중지 " +
            monitors.Count(k => k.Paused) + "곳 · 연결 확인 필요 " +
            monitors.Count(k => !k.Paused && !k.Status.StartsWith("감시 중")) + "곳";
        monitorState.Text = status + " · 알림만";
        tray.Text = "DK AI Guard · " + status;
    }

    void MinimizeToTray()
    {
        tray.Visible = true;
        Hide();
    }

    void RestoreWindow()
    {
        Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
        tray.Visible = false;
    }

    void SetupTray()
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add("열기",null,(o,e) => RestoreWindow());
        menu.Items.Add("AI 환경 검사",null,(o,e) => { RestoreWindow(); Navigate(ScanPage); BeginScan(true); });
        menu.Items.Add("감시 일시 중지",null,(o,e) => { foreach (var w in monitors) w.Pause(); RefreshMonitors(); });
        menu.Items.Add("감시 재개",null,(o,e) => { foreach (var w in monitors) w.Resume(); RefreshMonitors(); });
        menu.Items.Add("Defender 상태",null,(o,e) => { RestoreWindow(); Navigate(DefenderPage); DefenderTask("Status"); });
        menu.Items.Add("완전 종료",null,(o,e) => { exiting = true; Close(); });
        tray.ContextMenuStrip = menu;
        tray.DoubleClick += (o,e) => RestoreWindow();
        FormClosing += (o,e) => {
            if (e.CloseReason != CloseReason.UserClosing) return;
            if (keepTray && !exiting) { e.Cancel = true; MinimizeToTray(); return; }
            if (busy || vaultBusy)
            {
                e.Cancel = true;
                exiting = false;
                RestoreWindow();
                footer.Text = "작업이 끝난 뒤 종료하세요. AI 검사는 검사 화면에서 중지할 수 있습니다.";
            }
        };
        FormClosed += (o,e) => {
            refresh.Dispose();
            foreach (var w in monitors) w.Dispose();
            tray.Visible = false;
            tray.Dispose();
            menu.Dispose();
        };
    }
}
