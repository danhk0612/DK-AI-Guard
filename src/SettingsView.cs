using System;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Microsoft.Win32;

partial class App
{
    const string startupKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string startupName = "DK-AI-Guard";
    static string StartupCommand => "\"" + Application.ExecutablePath + "\"";

    static string StartupValue()
    {
        using (var key = Registry.CurrentUser.OpenSubKey(startupKey))
            return key?.GetValue(startupName) as string;
    }

    static void ChangeStartup(bool enable)
    {
        using (var key = Registry.CurrentUser.CreateSubKey(startupKey))
        {
            var value = key.GetValue(startupName);
            if (value != null && !StartupCommand.Equals(value))
                throw new InvalidOperationException();
            if (enable) key.SetValue(startupName,StartupCommand);
            else if (value != null) key.DeleteValue(startupName);
        }
    }

    void SettingsView()
    {
        var page = Rows(32,32,32,0,32,0,54,54,0,0,0,0);
        var days = new NumericUpDown { AccessibleName = "보호 사본 보관 일수", Minimum = 0, Maximum = 3650, Width = 85, Margin = Padding.Empty };
        foreach (Control c in days.Controls) c.AccessibleName = days.AccessibleName;
        var existingItems = new CheckBox { Text = "기존 사본에도 적용할 경우의 기한 미리보기", AutoSize = true };
        var startup = new CheckBox { Text = "Windows 로그인 시 현재 EXE 실행", AutoSize = true };
        var minimize = new CheckBox { Text = "창을 닫으면 트레이에 유지", AutoSize = true };
        var resume = new CheckBox { Text = "다음 실행 시 감시 폴더 자동 연결", AutoSize = true };
        bool registered = false;
        try
        {
            string existing = StartupValue();
            startup.Checked = registered = existing == StartupCommand;
            startup.Enabled = existing == null || registered;
        }
        catch { startup.Enabled = false; }
        Shown += (o,e) => {
            try
            {
                var prefs = Preferences.Load(prefsPath);
                minimize.Checked = keepTray = prefs.KeepTray;
                resume.Checked = resumeWatch = prefs.ResumeWatch;
                days.Value = retentionDays = prefs.RetentionDays;
                existingItems.Checked = includeExisting = prefs.IncludeExisting;
                if (resumeWatch) foreach (var path in prefs.Paths) AttachWatch(path,false);
            }
            catch
            {
                foreach (var w in monitors) w.Dispose();
                monitors.Clear();
                watchers.Rows.Clear();
                minimize.Checked = resume.Checked = keepTray = resumeWatch = false;
                days.Value = retentionDays = 0;
                existingItems.Checked = includeExisting = false;
                footer.Text = "설정 읽기 실패 · 자동 감시를 끄고 기본값을 사용합니다.";
            }
        };
        page.Controls.Add(startup);
        page.Controls.Add(minimize);
        page.Controls.Add(resume);
        page.Controls.Add(Bar(FieldLabel("신규 사본 보관"),days,FieldLabel("일  ·  0은 무기한  /  만료 후에도 삭제 잠금")));
        page.Controls.Add(existingItems);
        page.Controls.Add(Bar(ButtonFor("설정 적용",() => {
            if (!Ask("로그인 시작 " + (startup.Checked ? "켬" : "끔") + "\n트레이 유지 " + (minimize.Checked ? "켬" : "끔") +
                "\n다음 실행 시 감시 " + (resume.Checked ? String.Join("\n",monitors.Select(w => w.Root)) : "끔") +
                "\n신규 사본 보관 " + (days.Value == 0 ? "무기한" : days.Value + "일") +
                "\n기존 사본 " + (existingItems.Checked ? "기한 변경 미리보기만" : "변경 없음") +
                "\n실제 삭제 없이 이 설정을 적용할까요?")) return;
            bool oldTray = keepTray, oldResume = resumeWatch, oldExisting = includeExisting;
            int oldDays = retentionDays;
            try
            {
                keepTray = minimize.Checked;
                resumeWatch = resume.Checked;
                retentionDays = (int)days.Value;
                includeExisting = existingItems.Checked;
                SavePreferences();
            }
            catch
            {
                startup.Checked = registered;
                minimize.Checked = keepTray = oldTray;
                resume.Checked = resumeWatch = oldResume;
                existingItems.Checked = includeExisting = oldExisting;
                days.Value = retentionDays = oldDays;
                footer.Text = "설정 저장 실패 · 변경 전 값으로 되돌렸습니다. 권한과 잠금을 확인하세요.";
                return;
            }
            if (startup.Enabled && startup.Checked != registered)
            {
                try { ChangeStartup(startup.Checked); registered = startup.Checked; }
                catch { startup.Checked = registered; footer.Text = "트레이·감시 설정 적용 · 로그인 시작 변경 실패"; return; }
            }
            DescribeCopy();
            footer.Text = "설정 적용 완료 · 실제 삭제 잠금";
        },true)));
        page.Controls.Add(Caption("알림 전용  ·  보호 사본을 저장해도 원본은 남습니다. 자동 격리와 삭제는 꺼져 있습니다."));
        page.Controls.Add(Caption(RuleUpdates.Status));
        page.Controls.Add(Bar(ButtonFor("버전 및 업데이트", ShowReleaseInfo),
            FieldLabel("DK AI Guard " + Application.ProductVersion + "  ·  코드 서명 없음")));
        var showTrials = new CheckBox { Text = "합성 시험 도구 표시", AccessibleName = "합성 시험 도구 표시", AutoSize = true };
        var consent = Bar(ButtonFor("원본 격리 모의 동의", () => ConsentTest(false)),
            ButtonFor("자동 격리 모의 동의", () => ConsentTest(true)), ButtonFor("동의 철회", RevokeConsent));
        var preview = Bar(ButtonFor("자동 조치 모의 실행", PreviewActions), ButtonFor("오탐 의심 · 시험 보류", HoldTrials));
        consent.Visible = preview.Visible = false;
        showTrials.CheckedChanged += (o,e) => {
            trialActions.Visible = consent.Visible = preview.Visible = showTrials.Checked;
            if (!showTrials.Checked) RevokeConsent();
            else footer.Text = "격리함에서 합성 시험을 실행할 수 있습니다. 도구 표시만으로 조치에 동의하지 않습니다.";
        };
        page.Controls.Add(showTrials);
        page.Controls.Add(consent);
        page.Controls.Add(preview);
        var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
        page.Dock = DockStyle.Top;
        page.AutoSize = true;
        page.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        scroll.Controls.Add(page);
        var container = Rows(-100);
        container.Controls.Add(scroll);
        Page("설정","로그인 시작, 트레이 유지, 감시 재연결은 각각 선택할 수 있습니다. 기본값은 모두 꺼짐입니다.",container);
    }

    void ShowReleaseInfo()
    {
        using (var dialog = new Form { Text = "버전 및 업데이트", StartPosition = FormStartPosition.CenterParent,
            ClientSize = new System.Drawing.Size(540,285), Font = Font, BackColor = paper, ForeColor = ink,
            MinimizeBox = false, MaximizeBox = false, ShowInTaskbar = false, Padding = new Padding(16) })
        {
            var body = Rows(-100,0);
            var info = Reader("배포 정보");
            info.Text = "DK AI Guard " + Application.ProductVersion + "  ·  코드 서명 없음\r\n" +
                RuleUpdates.Status + "\r\n\r\n" +
                "1. 공식 저장소의 Releases에서 버전과 SHA-256을 확인하세요.\r\n" +
                "2. 새 EXE를 별도 폴더에 저장하고 실행 전에 해시를 비교하세요.\r\n" +
                "3. 트레이에서 완전 종료한 뒤 기존 EXE를 따로 보관하고 같은 위치에 새 EXE를 놓으세요.\r\n\r\n" +
                "파일이 다르거나 실행이 차단되면 중지하세요. 보호 설정을 바꾸지 마세요.\r\n" +
                "https://github.com/danhk0612/DK-AI-Guard/releases";
            var close = ButtonFor("닫기", () => dialog.Close());
            dialog.CancelButton = close;
            body.Controls.Add(info);
            body.Controls.Add(Bar(close));
            dialog.Controls.Add(body);
            GuardAutomation.Attach(dialog);
            dialog.ShowDialog(this);
        }
    }

    ActionConsent simulation;

    bool holdTrials;

    bool HoldActive()
    {
        if (holdTrials) footer.Text = "오탐 검토 중 · 앱을 완전히 종료할 때까지 격리 시험과 모의 동의를 보류합니다.";
        return holdTrials;
    }

    void HoldTrials()
    {
        if (HoldActive()) return;
        holdTrials = true;
        RevokeConsent();
        try
        {
            Policy.Record(Path.Combine(home,"Policy"),"오탐 의심 · 시험 보류","REVIEW_HOLD");
            footer.Text = "오탐 검토 중 · 시험 중지 요청 및 동의 철회 · 검사와 알림 유지 · 앱 종료까지 보류";
        }
        catch { footer.Text = "기록 실패 · 시험 보류와 동의 철회는 유지됩니다."; }
    }

    void RevokeConsent()
    {
        StopTrial();
        simulation?.Revoke();
        footer.Text = trialStop == null ? "모의 동의 모두 철회 · 알림 전용" : "모의 동의 철회 · 시험 중지 요청 · 격리함에서 결과를 확인하세요.";
    }

    void ConsentTest(bool auto)
    {
        if (HoldActive()) return;
        var f = Current;
        if (f?.Rule != "TEST001")
        {
            footer.Text = "검사 결과에서 합성 시험 파일의 TEST001을 선택하세요. 실제 조치 0";
            return;
        }
        bool yes = ConfirmVault(auto ? "자동 격리 시험 동의" : "원본 격리 시험 동의",
            (auto ? "자동 격리 모의 판정 · 이 실행에서 최대 10분 · 설정에서 철회 가능" :
                "원본 격리 모의 판정 · 1분 이내 지금 한 번만 사용") +
            "\n합성 규칙 TEST001 v1 · 아래 파일 한 개만 대상입니다.\n" + f.Path +
            "\n실제 이동·삭제 권한은 부여되지 않습니다. 취소하면 해당 동의를 철회합니다.");
        try
        {
            if (simulation == null && yes) simulation = new ActionConsent(OpenVault());
            string result = simulation?.Request(f,auto,yes) ?? "CANCELLED";
            if (!auto && result == "TEST_CONSENT") result = simulation.Preview(f,false);
            RecordSimulation(auto ? "자동 동의" : "원본 모의",result);
        }
        catch { RevokeConsent(); footer.Text = "동의 시험 실패 · 동의 철회"; }
    }

    void RecordSimulation(string scope, string result)
    {
        string reason = result == "TEST_CONSENT" ? "합성 파일만 10분간 모의 실행 가능" :
            result == "TEST_ONLY" ? "합성 조건 일치 1건" : result == "CANCELLED" ? "취소" :
            result == "NO_CONSENT" ? "미동의" : result == "EXPIRED" ? "동의 만료" :
            result == "INCOMPLETE" ? "단일 파일 재검사 필요" :
            result == "RESTORED" ? "복원 이력으로 제외" : "대상 또는 안전 조건 불일치";
        footer.Text = Policy.Record(Path.Combine(home,"Policy"),scope + " · " + reason + " · 실제 조치 0",result);
    }

    void PreviewActions()
    {
        if (HoldActive()) return;
        var f = Current;
        bool yes = ConfirmVault("모의 실행", "선택한 결과 한 건의 자동 격리 조건을 확인합니다.\n" +
            (f?.Path ?? "선택한 결과 없음") + "\n실제 이동·삭제는 없습니다. 취소하면 자동 동의가 철회됩니다.");
        try
        {
            if (!yes) simulation?.Request(null,true,false);
            RecordSimulation("자동 모의",yes ? (simulation?.Preview(f,true) ?? "NO_CONSENT") : "CANCELLED");
        }
        catch { RevokeConsent(); footer.Text = "모의 실행 기록 실패 · 동의 철회"; }
    }
}
