using System;
using System.IO;
using System.Drawing;
using System.Windows.Forms;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Reflection;

[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]
[assembly: AssemblyTitle("DK AI Guard")]
[assembly: AssemblyProduct("DK AI Guard")]
[assembly: AssemblyVersion("2.5.1.0")]
[assembly: AssemblyFileVersion("2.5.1.0")]
[assembly: AssemblyInformationalVersion("2.5.1-rc.1")]
partial class App : Form
{
    [STAThread]
    static void Main()
    {
        AppContext.SetSwitch("Switch.UseLegacyAccessibilityFeatures", false);
        AppContext.SetSwitch("Switch.UseLegacyAccessibilityFeatures.2", false);
        AppContext.SetSwitch("Switch.UseLegacyAccessibilityFeatures.3", false);
        AppContext.SetSwitch("Switch.System.IO.UseLegacyPathHandling", false);
        AppContext.SetSwitch("Switch.System.IO.BlockLongPaths", false);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        try
        {
            Application.Run(new App());
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "DK AI Guard");
        }
    }

    static readonly Color accent = SystemInformation.HighContrast ? SystemColors.Highlight : Color.FromArgb(0, 91, 111);
    static readonly Color paper = SystemColors.Window, ink = SystemColors.WindowText;
    static readonly string home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DK-AI-Guard");
    static readonly string reports = Path.Combine(home, "Reports");
    readonly Panel content = new Panel { Dock = DockStyle.Fill };
    readonly List<Control> pages = new List<Control>();
    readonly List<Button> navigation = new List<Button>();
    readonly Dictionary<int,Control> focus = new Dictionary<int,Control>();
    readonly Label footer = Caption("준비됨  ·  자동 조치 꺼짐");
    readonly NotifyIcon tray = new NotifyIcon { Icon = SystemIcons.Shield, Text = "DK AI Guard" };
    readonly List<ScanRecord> records = new List<ScanRecord>();
    readonly ListBox targets = new ListBox { Dock = DockStyle.Fill, HorizontalScrollbar = true, IntegralHeight = false, AccessibleName = "선택한 검사 대상" };
    readonly TextBox input = new TextBox { Width = 290, AccessibleName = "드라이브 또는 UNC 전체 경로" };
    readonly ComboBox scope = Options("검사 범위", "기본 AI 위치", "파일 · 폴더 · UNC", "드라이브 선택", "전체 로컬 드라이브", "네트워크 드라이브");
    readonly TextBox filter = new TextBox { Width = 210, AccessibleName = "검사 결과 검색" };
    readonly ComboBox category = Options("판정 필터", "전체 판정", "검토 필요", "참고", "미확인", "합성 확인");
    readonly DataGridView results = Grid("검사 결과"), history = Grid("검사 기록");
    readonly TextBox detail = Reader("근거와 권장 조치"), historyDetail = Reader("검사 범위와 결과"), defenderLog = Reader("Defender 상태 및 보호 이력");
    readonly Label summary = Caption("검사를 시작하면 결과가 여기에 표시됩니다."), state = Caption("사용자 프로필과 CODEX_HOME의 AI 관련 위치만 확인합니다.");
    readonly System.Data.DataTable data = new System.Data.DataTable();
    readonly DataGridView defaultScope = Grid("기본 검사 범위");
    readonly Panel picker = new Panel { Dock = DockStyle.Fill };
    Button start, stop, saveCopy, more, choose;
    readonly CheckBox followUp = new CheckBox { Text = "검사 후 Defender 실행 확인", AutoSize = true,
        AccessibleName = "AI 검사 후 Defender 사용자 지정 검사 확인", Margin = new Padding(8,10,3,3) };
    FlowLayoutPanel selectors, pathEntry, selectionActions;
    SkillScan active;
    ScanRecord last;
    bool busy, exiting, keepTray;
    int selected = -1;
    const int ScanPage = 0, ResultPage = 1, MonitorPage = 2, VaultPage = 3, HistoryPage = 4, DefenderPage = 5, SettingsPage = 6;

    static Label Caption(string text)
    {
        return new Label { Text = text, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
            AutoEllipsis = true, UseMnemonic = false, Margin = new Padding(3, 5, 3, 5) };
    }

    static Button ButtonFor(string text, Action action, bool primary = false)
    {
        var b = new Button { Text = text, AccessibleName = text.Replace("&",""), AccessibleRole = AccessibleRole.PushButton, AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink, MinimumSize = new Size(72, 34),
            Padding = new Padding(8, 3, 8, 3), FlatStyle = FlatStyle.Flat,
            BackColor = primary ? accent : paper, ForeColor = primary ? SystemColors.HighlightText : ink };
        b.FlatAppearance.BorderColor = primary ? accent : SystemColors.ControlLight;
        b.Click += (o,e) => Safe(action);
        return b;
    }

    static void Safe(Action action)
    {
        try { action(); }
        catch (Exception e) { MessageBox.Show("작업을 마치지 못했습니다. 경로와 권한을 확인하세요.\n" + e.GetType().Name, "DK AI Guard"); }
    }

    static Label FieldLabel(string text)
    {
        return new Label { Text = text, AutoSize = true, Margin = new Padding(4,9,5,3) };
    }

    static FlowLayoutPanel Bar(params Control[] controls)
    {
        var p = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = Padding.Empty };
        p.Controls.AddRange(controls);
        return p;
    }

    static ComboBox Options(string name, params string[] items)
    {
        var b = new ComboBox { AccessibleName = name, Width = 200, DropDownStyle = ComboBoxStyle.DropDownList };
        b.Items.AddRange(items);
        b.SelectedIndex = 0;
        return b;
    }

    static TextBox Reader(string name)
    {
        return new TextBox { Multiline = true, ReadOnly = true, BackColor = paper, BorderStyle = BorderStyle.FixedSingle,
            Dock = DockStyle.Fill, AccessibleName = name, ScrollBars = ScrollBars.Vertical };
    }

    static DataGridView Grid(string name)
    {
        var grid = new DataGridView { AccessibleName = name, Dock = DockStyle.Fill, ReadOnly = true, MultiSelect = false,
            AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToResizeRows = false,
            RowHeadersVisible = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            BackgroundColor = paper, BorderStyle = BorderStyle.None, CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal,
            GridColor = SystemColors.ControlLight, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
            ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize };
        grid.RowTemplate.Height = Math.Max(34,SystemFonts.MessageBoxFont.Height * 2);
        grid.ColumnHeadersDefaultCellStyle.Padding = new Padding(4,6,4,6);
        grid.EnableHeadersVisualStyles = false;
        grid.ColumnHeadersDefaultCellStyle.BackColor = SystemColors.Control;
        grid.ColumnHeadersDefaultCellStyle.ForeColor = SystemColors.ControlText;
        grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = SystemColors.Control;
        grid.ColumnHeadersDefaultCellStyle.SelectionForeColor = SystemColors.ControlText;
        grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
        grid.DefaultCellStyle.Padding = new Padding(5,2,5,2);
        return grid;
    }

    static TableLayoutPanel Rows(params float[] heights)
    {
        var p = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = heights.Length, Margin = Padding.Empty };
        p.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (float h in heights) p.RowStyles.Add(h == 0 ? new RowStyle(SizeType.AutoSize) :
            h < 0 ? new RowStyle(SizeType.Percent, -h) : new RowStyle(SizeType.Absolute, h));
        return p;
    }

    void Page(string title, string description, TableLayoutPanel body)
    {
        int index = pages.Count;
        var button = ButtonFor(title, () => Navigate(index));
        body.Enter += (o,e) => { if (ActiveControl != null && body.Contains(ActiveControl)) focus[index] = ActiveControl; };
        button.AutoSize = false;
        button.Dock = DockStyle.Fill;
        button.TextAlign = ContentAlignment.MiddleLeft;
        button.FlatAppearance.BorderSize = 0;
        button.Margin = new Padding(4,1,4,1);
        navigation.Add(button);
        var page = Rows(48, 48, -100);
        page.BackColor = paper;
        page.Padding = new Padding(22,14,22,12);
        var heading = Caption(title);
        heading.Font = new Font(Font.FontFamily, 18, FontStyle.Bold);
        page.Controls.Add(heading);
        page.Controls.Add(Caption(description));
        page.Controls.Add(body);
        page.Visible = false;
        pages.Add(page);
        content.Controls.Add(page);
    }

    void Navigate(int index)
    {
        if (selected >= 0)
        {
            Control c = ActiveControl;
            if (c != null && pages[selected].Contains(c)) focus[selected] = c;
            navigation[selected].BackColor = paper;
            navigation[selected].ForeColor = ink;
            pages[selected].Hide();
        }
        selected = index;
        navigation[index].BackColor = accent;
        navigation[index].ForeColor = SystemColors.HighlightText;
        pages[index].Show();
        pages[index].BringToFront();
        Control previous;
        if (focus.TryGetValue(index, out previous) && previous.CanFocus) previous.Focus();
        else pages[index].SelectNextControl(null, true, true, true, true);
    }

    App()
    {
        SuspendLayout();
        Text = "DK AI Guard";
        Icon = SystemIcons.Shield;
        Font = new Font(SystemFonts.MessageBoxFont.FontFamily, 10f);
        BackColor = paper;
        ForeColor = ink;
        AutoScaleDimensions = new SizeF(96,96);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(1060,700);
        MinimumSize = new Size(740,550);
        AutoScroll = true;
        var layout = new TableLayoutPanel { Font = Font, BackColor = paper, Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 164));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 39));
        var rail = Rows(84,48,48,48,48,48,48,48,-100,48);
        rail.Padding = new Padding(8);
        rail.BackColor = SystemColors.Control;
        var name = Caption("DK AI Guard");
        name.Font = new Font(Font.FontFamily, 13, FontStyle.Bold);
        rail.Controls.Add(name);
        layout.Controls.Add(rail,0,0);
        layout.Controls.Add(content,1,0);
        layout.Controls.Add(footer,0,1);
        layout.SetColumnSpan(footer,2);
        footer.Padding = new Padding(12,0,0,0);
        footer.BackColor = SystemColors.Control;
        Controls.Add(layout);
        ScanView();
        ResultView();
        MonitorView();
        VaultView();
        HistoryView();
        DefenderView();
        SettingsView();
        foreach (var b in navigation) rail.Controls.Add(b);
        rail.Controls.Add(ButtonFor("트레이로", MinimizeToTray),0,9);
        GuardAutomation.Attach(layout);
        SetupTray();
        Navigate(ScanPage);
        Shown += (o,e) => { start.Focus(); LoadHistory(); };
        ResumeLayout(true);
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        // WinForms scales the non-client area as well. Fit the final bounds above the taskbar.
        Rectangle area = Screen.FromControl(this).WorkingArea;
        if (area.Contains(Bounds)) return;
        MinimumSize = new Size(Math.Min(MinimumSize.Width, area.Width), Math.Min(MinimumSize.Height, area.Height));
        int width = Math.Min(Width, area.Width);
        int height = Math.Min(Height, area.Height);
        SetBounds(area.X + (area.Width - width) / 2, area.Y + (area.Height - height) / 2, width, height);
    }

    void ScanView()
    {
        var page = Rows(0,56,-100,0);
        start = ButtonFor("AI 환경 검사", () => BeginScan(true), true);
        stop = ButtonFor("검사 중지", () => {
            if (active != null) active.cancel = true;
            stop.Enabled = false;
            state.Text = "중지 요청 중 · 현재 읽기가 끝날 때까지 기다려 주세요.";
        });
        stop.Enabled = false;
        choose = ButtonFor("대상 선택…", () => { scope.SelectedIndex = 1; input.Focus(); });
        page.Controls.Add(Bar(start, choose,
            stop, ButtonFor("결과 보기", () => Navigate(ResultPage))));
        page.Controls.Add(state);
        var body = Rows(0,0,-100,0);
        var area = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        defaultScope.Columns.Add("종류","기본 검사 범위");
        defaultScope.Columns.Add("위치","확인할 위치");
        defaultScope.Columns[1].FillWeight = 220;
        defaultScope.RowTemplate.Height = 43;
        defaultScope.Rows.Add("스킬", ".agents · .codex · .cursor · .claude · .gemini 의 skills 폴더");
        defaultScope.Rows.Add("지침과 규칙", "AGENTS.md · CLAUDE.md · .cursor/rules");
        defaultScope.Rows.Add("플러그인", "Codex · Claude · Cursor 플러그인 및 Gemini 확장");
        defaultScope.Rows.Add("MCP 설정 후보", "config.toml · mcp.json · .mcp.json · settings.json");
        defaultScope.Rows.Add("사용자 지정", "로컬 CODEX_HOME의 스킬 · 설정 · 플러그인");
        defaultScope.DefaultCellStyle.SelectionBackColor = SystemColors.Control;
        defaultScope.DefaultCellStyle.SelectionForeColor = ink;
        defaultScope.DefaultCellStyle.WrapMode = DataGridViewTriState.True;
        defaultScope.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells;
        defaultScope.DefaultCellStyle.Padding = new Padding(6,10,6,10);
        area.Controls.Add(defaultScope);
        area.Controls.Add(targets);
        selectors = Bar(scope, ButtonFor("파일 추가", PickFiles), ButtonFor("폴더 추가", PickFolder),
            ButtonFor("선택 제거", () => { if (targets.SelectedIndex >= 0) targets.Items.RemoveAt(targets.SelectedIndex); }));
        pathEntry = Bar(FieldLabel("경로"),input, ButtonFor("경로 추가", () => AddTarget(input.Text)));
        targets.BorderStyle = BorderStyle.FixedSingle;
        selectionActions = Bar(ButtonFor("선택한 대상 검사", () => BeginScan(false)), ButtonFor("목록 비우기", () => targets.Items.Clear()),followUp);
        body.Controls.Add(selectors,0,0);
        body.Controls.Add(pathEntry,0,1);
        body.Controls.Add(area,0,2);
        body.Controls.Add(selectionActions,0,3);
        picker.Controls.Add(body);
        page.Controls.Add(picker);
        page.Controls.Add(Bar(ButtonFor("마지막 보고서", () => OpenReport(last))));
        scope.SelectedIndexChanged += (o,e) => Safe(RefreshTargets);
        input.KeyDown += (o,e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; Safe(() => AddTarget(input.Text)); } };
        RefreshTargets();
        Page("검사","AI 환경 검사는 스킬, 플러그인, 프로젝트 지침과 MCP 설정 후보를 읽기 전용으로 확인합니다.",page);
    }

    void RefreshTargets()
    {
        targets.Items.Clear();
        followUp.Checked = false;
        input.Clear();
        bool basic = scope.SelectedIndex == 0;
        selectors.Visible = selectionActions.Visible = !basic;
        pathEntry.Visible = scope.SelectedIndex == 1;
        defaultScope.Visible = basic;
        targets.Visible = !basic;
        state.Text = basic ? "사용자 프로필과 CODEX_HOME의 AI 관련 위치만 확인합니다." :
            "아래 목록 전체를 검사합니다. 기본 AI 위치로 돌아가려면 검사 범위에서 선택하세요.";
        if (basic) return;
        if (scope.SelectedIndex == 1) return;
        foreach (var drive in DriveInfo.GetDrives())
        {
            bool network = drive.DriveType == DriveType.Network;
            bool local = drive.DriveType == DriveType.Fixed || drive.DriveType == DriveType.Removable;
            if ((scope.SelectedIndex == 3 && local) || (scope.SelectedIndex == 4 && network)) targets.Items.Add(drive.Name);
        }
        if (scope.SelectedIndex == 2) PickDrive();
    }

    void PickDrive()
    {
        using (var dialog = new Form { Text = "드라이브 선택", StartPosition = FormStartPosition.CenterParent, ClientSize = new Size(350,300) })
        {
            var list = new CheckedListBox { Dock = DockStyle.Fill, CheckOnClick = true, AccessibleName = "검사할 드라이브" };
            foreach (var d in DriveInfo.GetDrives())
                if (new[] {DriveType.Fixed,DriveType.Removable,DriveType.Network}.Contains(d.DriveType)) list.Items.Add(d.Name);
            var ok = ButtonFor("선택 적용", () => dialog.DialogResult = DialogResult.OK);
            ok.Dock = DockStyle.Bottom;
            dialog.Controls.Add(list);
            dialog.Controls.Add(ok);
            GuardAutomation.Attach(dialog);
            if (dialog.ShowDialog(this) == DialogResult.OK)
                foreach (var p in list.CheckedItems) targets.Items.Add(p);
        }
    }

    void AddTarget(string value)
    {
        string p = value.Trim().Trim('"');
        if (!System.Text.RegularExpressions.Regex.IsMatch(p, @"^(?:[a-zA-Z]:[\\/]|\\\\(?!\.{1,2}\\)[^\\?]+\\[^\\]+)") || p.Contains("*") || p.Contains("?"))
            throw new ArgumentException();
        p = Path.GetFullPath(p);
        if (scope.SelectedIndex != 1) scope.SelectedIndex = 1;
        if (!targets.Items.Contains(p)) targets.Items.Add(p);
        input.Clear();
    }

    void PickFiles()
    {
        using (var d = new OpenFileDialog { Multiselect = true, RestoreDirectory = true, DereferenceLinks = false })
            if (d.ShowDialog(this) == DialogResult.OK) foreach (string path in d.FileNames) AddTarget(path);
    }

    void PickFolder()
    {
        using (var d = new FolderBrowserDialog { ShowNewFolderButton = false })
            if (d.ShowDialog(this) == DialogResult.OK) AddTarget(d.SelectedPath);
    }

    string NewReport()
    {
        Directory.CreateDirectory(reports);
        return Path.Combine(reports, DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N") + ".txt");
    }

    async void BeginScan(bool automatic)
    {
        if (busy) { footer.Text = "다른 작업이 진행 중입니다."; return; }
        int mode = automatic ? 0 : scope.SelectedIndex;
        string[] paths = mode == 0 ? new string[0] : targets.Items.Cast<string>().ToArray();
        if (mode != 0 && (paths.Length == 0 || input.Text.Trim().Length > 0))
        {
            state.Text = "검사할 대상을 목록에 추가하세요.";
            return;
        }
        if (paths.Any(p => String.Equals(p.TrimEnd('\\'),Path.GetPathRoot(p).TrimEnd('\\'),StringComparison.OrdinalIgnoreCase)) && !Ask("목록의 드라이브에서 AI 관련 파일을 탐색합니다. 오래 걸릴 수 있습니다. 시작할까요?")) return;
        busy = true;
        stop.Enabled = true;
        start.Enabled = picker.Enabled = choose.Enabled = false;
        bool askDefender = mode != 0 && followUp.Checked;
        string kind = scope.Items[mode].ToString();
        var s = active = new SkillScan { excludedRoot = home, self = Application.ExecutablePath };
        s.progress = t => BeginInvoke((Action)(() => { if (active == s) state.Text = t; }));
        state.Text = footer.Text = "검사 중  ·  " + kind;
        try
        {
            ClearResults(state.Text);
            string report = NewReport();
            await Task.Run(() => {
                using (var w = new StreamWriter(new FileStream(report, FileMode.CreateNew, FileAccess.Write), Encoding.UTF8))
                {
                    s.log = w;
                    s.Line("INFO", kind + " | " + DateTime.Now + " | 규칙 " + s.RuleVersion);
                    if (mode == 0)
                        s.Discover(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Environment.GetEnvironmentVariable("CODEX_HOME"));
                    else foreach (string path in paths)
                    {
                        if (s.cancel) break;
                        s.Scan(path, mode == 1);
                    }
                    s.Summary();
                    s.Line("AI_RESULT",s.Outcome);
                }
            });
            state.Text = footer.Text = s.Outcome;
            ShowResults(s, report);
            Remember(ScanRecord.Create(report, kind, paths, s.Outcome));
            if (selected == ScanPage) Navigate(ResultPage);
        }
        catch (Exception ex)
        {
            askDefender = false;
            state.Text = footer.Text = "검사 또는 기록 실패 · 저장 위치와 권한을 확인하세요. " + ex.GetType().Name;
            ClearResults(state.Text);
        }
        finally
        {
            active = null;
            busy = stop.Enabled = false;
            start.Enabled = picker.Enabled = choose.Enabled = true;
        }
        if (askDefender && !s.cancel) DefenderTask("CustomScan", paths);
    }

    bool Ask(string text)
    {
        return MessageBox.Show(this,text,Text,MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2) == DialogResult.Yes;
    }

    string shownReport;
    void ResultView()
    {
        var p = Rows(50,0,-100,115,0);
        p.Controls.Add(summary);
        category.Width = 140;
        p.Controls.Add(Bar(category,FieldLabel("검색"),filter,ButtonFor("미확인 보기", () => category.SelectedIndex = 3)));
        foreach (string name in new[] {"도구","판정","파일","이유","규칙","번호"})
            data.Columns.Add(name, name == "번호" ? typeof(int) : typeof(string));
        results.DataSource = data.DefaultView;
        results.DataBindingComplete += (o,e) => {
            if (results.Columns.Contains("번호"))
            {
                results.Columns["번호"].Visible = false;
                results.Columns["파일"].FillWeight = 190;
                results.Columns["이유"].FillWeight = 155;
                results.Columns["규칙"].FillWeight = 65;
            }
        };
        results.SelectionChanged += (o,e) => Describe();
        filter.TextChanged += (o,e) => ApplyFilter();
        category.SelectedIndexChanged += (o,e) => ApplyFilter();
        p.Controls.Add(results);
        p.Controls.Add(detail,0,3);
        more = ButtonFor("상세 보기", () => {
            using (var popup = new Form { Text = "근거와 다음 조치", ClientSize = new Size(550,300), StartPosition = FormStartPosition.CenterParent })
            {
                var box = Reader("검사 상세");
                box.Text = detail.Text;
                popup.Controls.Add(box);
                GuardAutomation.Attach(popup);
                popup.ShowDialog(this);
            }
        });
        saveCopy = ButtonFor("보호 사본 저장", SaveCopy);
        saveCopy.Enabled = false;
        p.Controls.Add(Bar(ButtonFor("검사로", () => Navigate(ScanPage)),more,
            ButtonFor("경로 복사", () => { if (Current != null) Clipboard.SetText(Current.Path); }),
            saveCopy, ButtonFor("보고서", () => OpenText(shownReport))),0,4);
        Action responsive = () => {
            bool slim = p.Width < p.Font.Height * 39 || p.Height < p.Font.Height * 22;
            detail.Visible = !slim;
            p.RowStyles[3].Height = slim ? 0 : p.Font.Height * 6;
            more.Visible = slim;
        };
        p.Resize += (o,e) => responsive();
        p.VisibleChanged += (o,e) => responsive();
        Page("검사 결과","참고는 명칭·출처 단서입니다. 미확인 항목은 별도로 확인하세요. 미검출이 안전을 보장하지 않습니다.",p);
    }

    List<Finding> findings = new List<Finding>();
    Finding Current
    {
        get
        {
            var row = results.CurrentRow?.DataBoundItem as System.Data.DataRowView;
            if (row == null || row.Row.RowState == System.Data.DataRowState.Detached) return null;
            int i = (int)row["번호"];
            return i < findings.Count ? findings[i] : null;
        }
    }

    void Describe()
    {
        var f = Current;
        if (saveCopy != null) saveCopy.Enabled = f?.Sha256 != null && f.Identity.HasValue;
        detail.Text = f == null ? "표에서 항목을 선택하세요." :
            f.Tool + "  ·  " + f.Rule + "  ·  규칙 " + f.Version + "  ·  " + f.Location +
            "\r\n" + f.Path + "\r\n" + f.Reason + "\r\n다음 조치  " + f.Action +
            (f.Sha256 != null && !f.Identity.HasValue ? "\r\n파일 식별 정보 미확인 · 보호 사본 저장 불가" : "");
    }

    void ApplyFilter()
    {
        string pattern = new string(filter.Text.Take(180).ToArray()).Replace("'","''");
        pattern = System.Text.RegularExpressions.Regex.Replace(pattern, @"[\[\]*%]", m => "[" + m.Value + "]");
        data.DefaultView.RowFilter = (category.SelectedIndex > 0 ? "판정 = '" + category.Text + "' AND " : "") +
            "(도구 LIKE '%" + pattern + "%' OR 파일 LIKE '%" + pattern + "%' OR 이유 LIKE '%" + pattern + "%' OR 규칙 LIKE '%" + pattern + "%')";
        Describe();
    }

    void ClearResults(string message)
    {
        shownReport = null;
        data.Clear();
        findings = new List<Finding>();
        summary.Text = detail.Text = message;
        saveCopy.Enabled = false;
    }

    void ShowResults(SkillScan scan, string report)
    {
        shownReport = report;
        category.SelectedIndex = 0;
        filter.Clear();
        data.BeginLoadData();
        data.Clear();
        findings = scan.Findings;
        for (int i = 0; i < findings.Count; i++)
        {
            var f = findings[i];
            data.Rows.Add(f.Tool, f.Category, f.Path, f.Reason, f.Rule, i);
        }
        data.EndLoadData();
        summary.Text = scan.Outcome + (scan.cancel ? " · 다시 검사하세요." :
            scan.UncheckedCount > 0 ? " · 미확인 보기에서 경로를 확인하세요." :
            scan.texts == 0 ? " · 대상 선택에서 폴더를 추가하세요." : findings.Count == 0 ? " · 검토할 항목 없음" : "");
        Describe();
    }

    void Remember(ScanRecord item)
    {
        last = item;
        records.Insert(0,item);
        var row = new DataGridViewRow();
        row.CreateCells(history,item.Time.ToString("yyyy-MM-dd HH:mm:ss"),item.Scope,item.Summary);
        row.Tag = item;
        history.Rows.Insert(0,row);
        if (records.Count > 500)
        {
            var oldest = records[records.Count-1];
            records.RemoveAt(records.Count-1);
            var stale = history.Rows.Cast<DataGridViewRow>().FirstOrDefault(r => r.Tag == oldest);
            if (stale != null) history.Rows.Remove(stale);
        }
        ShowHistory();
        item.Save();
    }

    void LoadHistory()
    {
        try
        {
            foreach (var item in ScanRecord.Load(reports))
            {
                records.Add(item);
                history.Rows[history.Rows.Add(item.Time.ToString("yyyy-MM-dd HH:mm:ss"),item.Scope,item.Summary)].Tag = item;
            }
            last = records.FirstOrDefault();
            ShowHistory();
        }
        catch { footer.Text = "기록 읽기 실패 · 저장 폴더 권한을 확인하세요."; }
    }

    ScanRecord Record => history.CurrentRow?.Tag as ScanRecord;
    void ShowHistory()
    {
        var item = Record;
        historyDetail.Text = item == null ? "검사 후 기록이 표시됩니다." : item.Summary + "\r\n" + String.Join("\r\n",item.Paths);
    }

    void HistoryView()
    {
        var page = Rows(-100,100,0);
        foreach (string name in new[] {"검사 시각","범위","결과"}) history.Columns.Add(name,name);
        history.Columns[2].FillWeight = 200;
        history.SelectionChanged += (o,e) => ShowHistory();
        page.Controls.Add(history);
        page.Controls.Add(historyDetail);
        page.Controls.Add(Bar(ButtonFor("보고서 열기", () => OpenReport(Record)), ButtonFor("대상 다시 선택", () => {
            var r = Record;
            if (r == null) return;
            scope.SelectedIndex = r.Paths.Length == 0 ? 0 : 1;
            RefreshTargets();
            foreach (string path in r.Paths) AddTarget(path);
            Navigate(ScanPage);
        }),ButtonFor("요약 내보내기", Export)));
        Page("기록","최근 AI 검사 기록입니다. 공유용 요약에는 경로, 사용자명과 파일 본문이 포함되지 않습니다.",page);
    }

    void Export()
    {
        if (Record == null) return;
        using (var d = new SaveFileDialog { Filter = "텍스트|*.txt", FileName = "DK-AI-Guard-summary.txt" })
            if (d.ShowDialog(this) == DialogResult.OK)
                using (var w = new StreamWriter(new FileStream(d.FileName,FileMode.CreateNew,FileAccess.Write),Encoding.UTF8))
                    w.WriteLine(Record.Share);
    }

    void OpenReport(ScanRecord item) { OpenText(item?.Report); }
    void OpenText(string path)
    {
        if (String.IsNullOrEmpty(path) || !File.Exists(path)) { footer.Text = "열 수 있는 보고서가 없습니다."; return; }
        Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"notepad.exe"), "\"" + path + "\"") { UseShellExecute = false });
    }

    string defenderReport;
    void DefenderView()
    {
        var page = Rows(0,0,-100);
        page.Controls.Add(Bar(ButtonFor("상태 및 이력 조회", () => DefenderTask("Status"),true),
            ButtonFor("빠른 검사", () => DefenderTask("QuickScan")),ButtonFor("전체 검사", () => DefenderTask("FullScan"))));
        page.Controls.Add(Bar(ButtonFor("대상 지정 검사", () => DefenderTask("CustomScan")), ButtonFor("보안 정보 갱신", () => DefenderTask("Update")), ButtonFor("보고서", () => OpenText(defenderReport))));
        defenderLog.Text = "미조회 · 대상 지정 검사는 검사 화면에 추가한 경로에 적용됩니다.";
        page.Controls.Add(defenderLog);
        Page("Defender","Windows의 별도 기능입니다. 검사 시 조직 정책에 따라 파일이 격리될 수 있습니다. 복원은 Windows 보안에서 처리하세요.",page);
    }

    async void DefenderTask(string op, string[] approvedPaths = null)
    {
        if (busy) { footer.Text = "진행 중인 작업이 끝난 뒤 다시 시도하세요."; return; }
        string[] paths = approvedPaths ?? (scope.SelectedIndex == 0 ? new string[0] : targets.Items.Cast<string>().ToArray());
        if (op == "CustomScan" && (paths.Length == 0 || input.Text.Trim().Length != 0)) { defenderLog.Text = "검사 화면에서 대상을 먼저 추가하세요."; return; }
        if (op != "Status" && !Ask(op == "Update" ? "Defender 보안 정보를 갱신할까요?" :
            "Defender " + (op == "FullScan" ? "전체" : op == "QuickScan" ? "빠른" : "사용자 지정") +
            " 검사를 실행할까요? 조직 정책에 따라 자동 조치될 수 있습니다.\n" +
            (op == "CustomScan" ? String.Join("\n",paths) : ""))) return;
        Navigate(DefenderPage);
        defenderReport = null;
        busy = true;
        start.Enabled = false;
        defenderLog.Text = "Defender 요청 중…";
        try
        {
            var s = new SkillScan();
            using (var log = new StringWriter())
            {
                s.log = log;
                await Task.Run(() => {
                    if (op == "CustomScan")
                    {
                        foreach (var p in paths) Defender.Run(s,op,p);
                        Defender.Run(s,"Status",null);
                    }
                    else Defender.Run(s,op,null);
                });
                string status = (s.gotStatus ? "조회 시점 활성 " + s.active + "건 · 과거 실패 " + s.failures + "건" : "상태 미확인") +
                    (s.protectionOff > 0 ? " · 보호 비활성" : "") + (s.uncheckedScan > 0 ? " · 검사 완료 미확인" : "") +
                    (s.errors > 0 ? " · 요청 오류 " + s.errors : "");
                defenderLog.Text = status + "\r\n" + log;
                footer.Text = status;
                try
                {
                    defenderReport = NewReport();
                    using (var w = new StreamWriter(new FileStream(defenderReport,FileMode.CreateNew,FileAccess.Write),Encoding.UTF8))
                        w.WriteLine(defenderLog.Text);
                }
                catch { defenderReport = null; footer.Text = status + " · 보고서 저장 실패"; }
            }
        }
        catch { defenderLog.Text = "요청 실패 · 상태 미확인"; }
        finally { busy = false; start.Enabled = true; }
    }
}
