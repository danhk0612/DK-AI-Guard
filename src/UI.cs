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
[assembly: AssemblyVersion("2.4.0.0")]
[assembly: AssemblyFileVersion("2.4.0.0")]
class App : Form
{
    static readonly Color ink = Color.FromArgb(24, 44, 71), teal = Color.FromArgb(0, 105, 102);
    Panel choices = new Panel();
    ComboBox scope = new ComboBox(), engine = new ComboBox();
    CheckedListBox list = new CheckedListBox();
    TextBox result = new TextBox(), path = new TextBox();
    Label status = new Label();
    Button file, folder, add, clear, start, stop, open;
    SkillScan scan;
    bool busy;
    string report;
    [STAThread]
    static void Main()
    {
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

    T Put<T>(Control parent, T c, int x, int y, int w, int h, string text = "")
        where T : Control
    {
        c.SetBounds(x, y, w, h);
        c.Text = text;
        parent.Controls.Add(c);
        return c;
    }

    Label Title(Control p, string t, int x, int y, int w)
    {
        var a = Put(p, new Label(), x, y, w, 24, t);
        a.Font = new Font(Font, FontStyle.Bold);
        return a;
    }

    Button Btn(Control p, string t, int x, int y, int w, Action click, bool primary = false)
    {
        var b = Put(p, new Button(), x, y, w, 33, t);
        b.FlatStyle = FlatStyle.Flat;
        b.BackColor = primary ? teal : Color.White;
        b.ForeColor = primary ? Color.White : ink;
        b.FlatAppearance.BorderColor = primary ? teal : Color.LightSteelBlue;
        b.Click += (o, e) => click();
        return b;
    }

    App()
    {
        Text = "DK AI Guard  2.4";
        Font = new Font("Malgun Gothic", 10f);
        ForeColor = ink;
        BackColor = Color.FromArgb(244, 247, 251);
        AutoScaleMode = AutoScaleMode.None;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(820, 660);
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        AutoScroll = true;
        AutoScrollMinSize = ClientSize;
        var header = Put(this, new Panel(), 0, 0, 820, 62);
        header.BackColor = ink;
        var name = Put(header, new Label(), 20, 12, 450, 40, "DK AI Guard");
        name.ForeColor = Color.White;
        name.Font = new Font("Segoe UI", 18, FontStyle.Bold);
        var tag = Put(header, new Label(), 460, 20, 335, 24, "사내 보안 점검     /     v2.4     ·     2026.12.23");
        tag.TextAlign = ContentAlignment.MiddleRight;
        tag.ForeColor = Color.LightCyan;
        Put(this, choices, 0, 62, 820, 367);
        Title(choices, "검사 대상", 20, 12, 150);
        Title(choices, "검사 방식", 420, 12, 200);
        Put(choices, scope, 20, 38, 382, 30);
        Put(choices, engine, 420, 38, 378, 30);
        scope.DropDownStyle = engine.DropDownStyle = ComboBoxStyle.DropDownList;
        scope.Items.AddRange(new string[] { "파일 또는 폴더 직접 선택", "전체 로컬 드라이브 (고정 및 이동식)", "네트워크 드라이브 전체", "드라이브 선택" });
        engine.Items.AddRange(new string[] { "AI 스킬 문구 검사", "Defender 사용자 지정 검사", "AI 스킬 검사 후 Defender 검사" });
        file = Btn(choices, "파일 추가", 20, 76, 100, PickFile);
        folder = Btn(choices, "폴더 추가", 128, 76, 100, PickFolder);
        Put(choices, path, 236, 80, 376, 28);
        add = Btn(choices, "경로 추가", 620, 76, 94, () => Add(path.Text));
        clear = Btn(choices, "초기화", 722, 76, 76, RefreshList);
        path.KeyDown += (o, e) =>
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.SuppressKeyPress = true;
                Add(path.Text);
            }
        };
        Put(choices, list, 20, 116, 778, 94);
        list.CheckOnClick = true;
        list.IntegralHeight = false;
        list.HorizontalScrollbar = true;
        list.BorderStyle = BorderStyle.FixedSingle;
        Put(choices, new Label(), 20, 216, 780, 24, @"체크한 항목만 검사합니다. NAS는 직접 선택에서 \\서버\공유폴더를 입력하고 경로 추가를 누르세요.");
        start = Btn(choices, "선택 항목 검사 시작", 20, 244, 198, () => Run(null), true);
        Put(choices, new Label(), 233, 250, 566, 30, "AI 검사는 참고용 문구를 찾습니다. 미검출만으로 안전을 보장할 수 없습니다.");
        Title(choices, "Windows Defender", 20, 296, 165);
        Btn(choices, "빠른 검사", 189, 288, 128, () => Run("QuickScan"));
        Btn(choices, "전체 검사", 326, 288, 128, () => Run("FullScan"));
        Btn(choices, "상태 및 탐지 기록", 463, 288, 173, () => Run("Status"));
        Btn(choices, "보안 정보 갱신", 645, 288, 153, () => Run("Update"));
        Put(choices, new Label(), 20, 333, 778, 27, "개발판  ·  로컬 문구 검사만 지원합니다. 외부 지표, 자동 감시, 자체 격리는 준비 중입니다.");
        Title(this, "실행 기록", 20, 433, 170);
        Put(this, result, 20, 463, 778, 125);
        result.Multiline = true;
        result.ReadOnly = true;
        result.BackColor = Color.White;
        result.ScrollBars = ScrollBars.Vertical;
        result.BorderStyle = BorderStyle.FixedSingle;
        result.Text = "AI 검사는 로컬 문구 검토용입니다. Defender는 별도로 선택한 경우에만 실행됩니다.";
        Put(this, status, 20, 606, 473, 29, "준비됨");
        status.AutoEllipsis = true;
        stop = Btn(this, "AI 검사 중지", 498, 599, 136, () =>
        {
            scan.cancel = true;
            stop.Enabled = false;
            status.Text = "중지 요청 중…";
        });
        open = Btn(this, "보고서 열기", 644, 599, 154, () =>
        {
            try
            {
                Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "notepad.exe"), "\"" + report + "\"") { UseShellExecute = false });
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message);
            }
        });
        stop.Enabled = open.Enabled = false;
        scope.SelectedIndexChanged += (o, e) => RefreshList();
        scope.SelectedIndex = engine.SelectedIndex = 0;
        SetupTray();
        FormClosing += (o, e) =>
        {
            if (busy && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                MessageBox.Show("검사 작업이 끝난 뒤 닫아 주세요. AI 검사는 중지할 수 있습니다.");
            }
        };
    }

    void SetupTray()
    {
        var tray = new NotifyIcon
        {
            Text = "DK AI Guard · 수동 검사",
            Icon = SystemIcons.Shield
        };
        var menu = new ContextMenuStrip();
        Action restore = () =>
        {
            Show();
            WindowState = FormWindowState.Normal;
            Activate();
            tray.Visible = false;
        };
        menu.Items.Add("열기", null, (o, e) => restore());
        menu.Items.Add("Defender 상태 조회", null, (o, e) =>
        {
            restore();
            if (!busy)
                Run("Status");
        });
        menu.Items.Add("종료", null, (o, e) =>
        {
            restore();
            Close();
        });
        tray.ContextMenuStrip = menu;
        tray.DoubleClick += (o, e) => restore();
        Btn(this, "트레이로", 676, 426, 122, () =>
        {
            tray.Visible = true;
            Hide();
        });
        FormClosed += (o, e) =>
        {
            tray.Visible = false;
            tray.Dispose();
            menu.Dispose();
        };
    }

    void RefreshList()
    {
        list.Items.Clear();
        path.Clear();
        int n = scope.SelectedIndex;
        file.Enabled = folder.Enabled = path.Enabled = add.Enabled = n == 0;
        clear.Text = n == 0 ? "초기화" : "새로고침";
        if (n == 0)
            return;
        try
        {
            foreach (var drive in DriveInfo.GetDrives())
            {
                DriveType type = drive.DriveType;
                bool local = type == DriveType.Fixed || type == DriveType.Removable, net = type == DriveType.Network;
                if (n == 1 && local || n == 2 && net || n == 3 && (local || net))
                    list.Items.Add(drive.Name, n != 3);
            }
        }
        catch (Exception e)
        {
            MessageBox.Show(e.Message);
        }

        if (list.Items.Count == 0)
            MessageBox.Show("표시할 드라이브가 없습니다. 파일 또는 폴더 직접 선택에서 UNC 경로를 추가할 수 있습니다.");
    }

    void Add(string value)
    {
        string p = value.Trim().Trim('"');
        if (p == "")
            return;
        try
        {
            if (!System.Text.RegularExpressions.Regex.IsMatch(p, @"^(?:[a-zA-Z]:[\\/]|\\\\(?!\.{1,2}\\)[^\\?]+\\[^\\]+)") || p.Contains("*") || p.Contains("?"))
                throw new Exception("드라이브 문자 또는 UNC로 시작하는 전체 경로를 입력하세요.");
            p = Path.GetFullPath(p);
            int i = list.Items.IndexOf(p);
            if (i < 0)
                list.Items.Add(p, true);
            else
                list.SetItemChecked(i, true);
            path.Clear();
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message);
        }
    }

    void PickFile()
    {
        using (var d = new OpenFileDialog
        {
            Multiselect = true,
            RestoreDirectory = true,
            DereferenceLinks = false
        }

        )
            if (d.ShowDialog() == DialogResult.OK)
                foreach (string f in d.FileNames)
                    Add(f);
    }

    void PickFolder()
    {
        using (var d = new FolderBrowserDialog
        {
            ShowNewFolderButton = false
        }

        )
            if (d.ShowDialog() == DialogResult.OK)
                Add(d.SelectedPath);
    }

    void Display(string msg)
    {
        BeginInvoke((Action)(() => result.AppendText(msg + "\r\n")));
    }

    async void Run(string op)
    {
        if (busy)
            return;
        var paths = list.CheckedItems.Cast<string>().ToArray();
        bool deep = scope.SelectedIndex == 0;
        int method = engine.SelectedIndex;
        bool ai = op == null && method != 1, custom = op == null && method != 0;
        if (op == null && (paths.Length == 0 || path.Text.Trim() != ""))
        {
            MessageBox.Show("검사할 경로를 추가한 뒤 체크하세요.");
            return;
        }

        string task = op == null ? engine.Text : op == "QuickScan" ? "Defender 빠른 검사" : op == "FullScan" ? "Defender 전체 검사" : op == "Status" ? "Defender 상태 조회" : "Defender 보안 정보 갱신";
        string msg = task + (op == null ? "  ·  " + paths.Length + "개 대상" : "");
        if (custom || op == "QuickScan" || op == "FullScan")
            msg += "\nDefender는 사내 정책에 따라 자동으로 격리할 수 있습니다.";
        if (op != "Status" && MessageBox.Show(this, msg + "\n실행할까요?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return;
        status.ForeColor = ink;
        busy = true;
        choices.Enabled = open.Enabled = false;
        stop.Enabled = ai;
        result.Clear();
        status.Text = task + " 진행 중";
        scan = new SkillScan();
        var s = scan;
        s.self = Application.ExecutablePath;
        s.show = Display;
        s.progress = t => BeginInvoke((Action)(() => status.Text = t));
        try
        {
            s.outputDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DK-AI-Guard", "Reports");
            Directory.CreateDirectory(s.outputDir);
            report = Path.Combine(s.outputDir, Environment.MachineName + "-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".txt");
            using (var w = new StreamWriter(new FileStream(report, FileMode.CreateNew, FileAccess.Write, FileShare.Read), Encoding.UTF8))
            {
                s.log = w;
                await Task.Run(() =>
                {
                    s.Line("INFO", task + " | " + Environment.MachineName + " | " + DateTime.Now + " | 2.4");
                    s.Line("INFO", "보고서에 내부 경로 포함 · ACTIVE는 조회 당시 상태, ACTION_FAILED는 최근 실패 기록, CHECK_PATH는 확인할 원본 경로입니다.", false);
                    if (ai)
                    {
                        s.Line("INFO", "로컬 텍스트 규칙만 사용 · 4MB 초과, 링크, 오프라인, .git 제외. 스킬 밖 드라이브 탐색 시 node_modules, .venv 제외. 압축파일 및 바이너리 미지원.");
                        foreach (string p in paths)
                        {
                            if (s.cancel)
                                break;
                            s.Scan(p, deep);
                        }

                        s.Summary();
                    }

                    if (custom && !s.cancel)
                    {
                        Invoke((Action)(() =>
                        {
                            stop.Enabled = false;
                            status.Text = "Defender 사용자 지정 검사 중";
                        }));
                        foreach (string p in paths)
                        {
                            if (s.cancel)
                                break;
                            Defender.Run(s, "CustomScan", p);
                        }

                        if (!s.cancel)
                            Defender.Run(s, "Status", null);
                    }

                    if (op != null)
                        Defender.Run(s, op, null);
                    if (s.failures > 0)
                        s.Line("NEXT", "보고서에서 ACTION_FAILED와 CHECK_PATH를 검색하세요. 과거 실패 이력과 현재 활성 상태는 다릅니다.");
                    if (s.blocked > 0)
                        s.Line("NEXT", "보고서에서 AV_BLOCK을 확인하고 Windows 보안의 보호 기록과 대조하세요.");
                    s.Line("ASSESSMENT", s.Verdict());
                    s.Line("END", (s.cancel ? "작업 중단" : "작업 종료") + " | 오류 " + s.errors + "건 | " + DateTime.Now);
                });
            }

            open.Enabled = true;
            status.ForeColor = s.Level == 3 ? Color.DarkRed : s.Level > 0 ? Color.SaddleBrown : ink;
            status.Text = (s.cancel ? "중단 · " : "") + s.Verdict();
        }
        catch (Exception ex)
        {
            status.Text = "작업 실패";
            result.AppendText(ex.Message);
        }
        finally
        {
            busy = false;
            choices.Enabled = true;
            stop.Enabled = false;
        }
    }
}
