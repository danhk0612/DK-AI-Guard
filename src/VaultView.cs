using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;

partial class App
{
    readonly DataGridView copies = Grid("보호 사본");
    readonly TextBox copyDetail = Reader("검증 및 복원 이력");
    readonly TextBox search = new TextBox { AccessibleName = "사본 검색", Width = 210 };
    VaultItem[] items = new VaultItem[0];
    bool vaultBusy;
    VaultItem SelectedCopy => copies.CurrentRow?.Tag as VaultItem;

    Vault OpenVault()
    {
        Directory.CreateDirectory(home);
        return new Vault(Path.Combine(home,"Quarantine"));
    }

    static string ReceiptMessage(Exception error)
    {
        return (Vault.IsSpaceFailure(error) ? "공간 부족 · 여유 공간 확보 후 " : "") +
            "파일 작업 완료 · 중단 확인으로 이력을 복구하세요.";
    }

    async void SaveCopy()
    {
        var f = Current;
        if (vaultBusy || f?.Sha256 == null || !f.Identity.HasValue || !ConfirmVault("사본 저장", "이 파일의 보호 사본을 저장할까요?\n" + f.Path +
            "\n추가 데이터 스트림도 함께 저장합니다. 원본은 그대로 남으며 실행을 막지 않습니다.")) return;
        vaultBusy = true;
        try
        {
            int days = retentionDays;
            await Task.Run(() => OpenVault().SaveFinding(f,days));
            footer.Text = "보호 사본 저장 및 검증 완료 · 원본 유지";
            Navigate(VaultPage);
        }
        catch (Exception e) when (Vault.IsSpaceFailure(e)) { footer.Text = "저장 공간 부족 · 원본 유지 · 여유 공간 확보 후 다시 검사하세요."; }
        catch (NotSupportedException) { footer.Text = "사본 저장 보류 · 스트림을 읽을 수 없거나 지원 범위를 넘었습니다. 원본 유지"; }
        catch { footer.Text = "저장 실패 · 파일 변경, 잠금, 링크 또는 권한을 확인하고 다시 검사하세요."; }
        finally { vaultBusy = false; }
        LoadCopies();
    }

    FlowLayoutPanel trialActions;

    void VaultView()
    {
        // Observe the clock even when the vault stays closed during a long tray session.
        refresh.Tick += (o,e) => ObserveRetentionClock(DateTime.UtcNow);
        var page = Rows(0,-100,115,0,0);
        page.Controls.Add(Bar(FieldLabel("검색"),search,ButtonFor("목록 조회", LoadCopies,true),ButtonFor("무결성 및 이력 확인",CheckCopy)));
        foreach (string name in new[] { "상태","원래 위치","사유","보관 기한" }) copies.Columns.Add(name,name);
        copies.Columns[1].FillWeight = 190;
        page.Controls.Add(copies);
        page.Controls.Add(copyDetail);
        page.Controls.Add(Bar(ButtonFor("원래 위치 복원",() => RestoreCopy(false)),ButtonFor("다른 위치 복원…",() => RestoreCopy(true)),
            ButtonFor("중단 확인",ReconcileCopy)));
        trialActions = Bar(ButtonFor("합성 격리 시험",SeparateTrial),ButtonFor("수동 격리 시험",() => RunTrial(false)),
            ButtonFor("자동 격리 시험",() => RunTrial(true)),ButtonFor("시험 중지",StopTrial));
        trialActions.Visible = false;
        page.Controls.Add(trialActions);
        FormClosing += (o,e) => StopTrial();
        search.TextChanged += (o,e) => FilterCopies();
        copies.SelectionChanged += (o,e) => DescribeCopy();
        copyDetail.Text = "목록 조회를 누르세요. 기존 파일을 덮어쓰지 않습니다.";
        Page("격리함","보호 사본은 원본 실행을 차단하지 않습니다. 복원 전 위치와 재검사 결과를 확인하세요.",page);
    }

    bool ConfirmVault(string action, string message, string acknowledgement = null)
    {
        using (var dialog = new Form { Text = "격리함 · " + action, StartPosition = FormStartPosition.CenterParent,
            ClientSize = new System.Drawing.Size(510,acknowledgement == null ? 245 : 350), Font = Font, BackColor = paper, ForeColor = ink,
            MinimizeBox = false, MaximizeBox = false, ShowInTaskbar = false, Padding = new Padding(16) })
        {
            var body = acknowledgement == null ? Rows(-100,0) : Rows(-100,0,0);
            var text = Reader("작업 내용");
            text.Text = message.Replace("\r\n","\n").Replace("\n","\r\n");
            var cancel = ButtonFor("취소", () => dialog.DialogResult = DialogResult.Cancel);
            var approve = ButtonFor(action, () => dialog.DialogResult = DialogResult.Yes,true);
            var actions = Bar(cancel,approve);
            actions.FlowDirection = FlowDirection.RightToLeft;
            body.Controls.Add(text);
            if (acknowledgement != null)
            {
                var consent = new CheckBox { Text = acknowledgement, AutoSize = true, AccessibleName = acknowledgement };
                approve.Enabled = false;
                consent.CheckedChanged += (o,e) => approve.Enabled = consent.Checked;
                body.Controls.Add(consent);
            }
            body.Controls.Add(actions);
            dialog.Controls.Add(body);
            dialog.CancelButton = cancel;
            dialog.Shown += (o,e) => cancel.Focus();
            GuardAutomation.Attach(dialog);
            return dialog.ShowDialog(this) == DialogResult.Yes;
        }
    }

    System.Threading.CancellationTokenSource trialStop;

    void StopTrial()
    {
        if (trialStop == null) return;
        trialStop.Cancel();
        footer.Text = "중지 요청 · 이미 분리된 문서는 목록에서 확인하세요.";
    }

    async void RunTrial(bool automatic)
    {
        string mode = automatic ? "자동" : "수동";
        if (vaultBusy || HoldActive()) return;
        var request = new TrialApproval(home,automatic);
        bool approved = ConfirmVault(mode + " 시험 시작",
            "새 전용 폴더에 합성 SKILL.md 한 개를 만듭니다.\n" +
            (automatic ? "변경 감지 후 추가 확인 없이 자동으로" : "파일을 직접 검사한 뒤 수동 요청에 따라") +
            " TEST001 일치 시 암호화하고 시험 원본을 분리합니다.\n" +
            "이번 1회만 동의합니다. 60초 이내에만 분리하며 시험 중지로 철회할 수 있습니다.\n" +
            "기존 파일에는 적용하지 않습니다. 격리함에서 원래 위치로 복원할 수 있습니다.\n" +
            "규칙 " + request.Version + " · 시험 대상\n" + request.Target,
            mode + " 격리 시험 1회에 동의합니다");
        request.Decide(approved);
        if (!approved || HoldActive()) return;
        string id = null;
        vaultBusy = true;
        trialStop = new System.Threading.CancellationTokenSource();
        var token = trialStop.Token;
        footer.Text = mode + " 시험 중 · 중지하려면 시험 중지를 누르세요.";
        try
        {
            var item = await Task.Run(() => OpenVault().ExecuteTrial(request,token));
            id = item.Id;
            search.Clear();
            footer.Text = mode + " 시험 분리 완료 · 원래 위치 복원 가능";
        }
        catch (OperationCanceledException) { footer.Text = "시험 중지 · 시험 문서가 남을 수 있습니다. 목록과 중단 상태를 확인하세요."; }
        catch (VaultReceiptException e) { footer.Text = ReceiptMessage(e); }
        catch (Exception e) when (Vault.IsSpaceFailure(e)) { footer.Text = "저장 공간 부족 · 목록과 중단 상태를 확인하세요."; }
        catch { footer.Text = "시험 보류 · 시험 폴더, 보호 사본 및 중단 상태를 확인하세요."; }
        finally { trialStop.Dispose(); trialStop = null; vaultBusy = false; }
        if (!IsDisposed) RefreshCopies(id);
    }

    async void SeparateTrial()
    {
        if (vaultBusy || HoldActive() || !ConfirmVault("시험 문서 분리", "시험용 문서 한 개를 만들어 현재 계정으로 암호화합니다. 검증 후 시험 원본만 분리합니다.\n" +
            "사용자 파일은 이동하지 않습니다. 원래 위치 복원으로 시험 문서를 되돌릴 수 있습니다. 진행할까요?")) return;
        vaultBusy = true;
        string id = null;
        try
        {
            var item = await Task.Run(() => OpenVault().SeparateTrial());
            id = item.Id;
            search.Clear();
            footer.Text = "합성 원본 분리 완료 · 원래 위치 복원 가능";
        }
        catch (VaultReceiptException e) { footer.Text = ReceiptMessage(e); }
        catch (Exception e) when (Vault.IsSpaceFailure(e)) { footer.Text = "저장 공간 부족 · 여유 공간 확보 후 목록과 중단 상태를 확인하세요."; }
        catch { footer.Text = "합성 격리 미완료 · 목록과 이력을 확인하세요."; }
        finally { vaultBusy = false; }
        RefreshCopies(id);
    }

    async void ReconcileCopy()
    {
        var item = SelectedCopy;
        if (vaultBusy || item == null) return;
        if (!item.NeedsRecovery) { footer.Text = "확인할 중단 작업이 없습니다."; return; }
        vaultBusy = true;
        try
        {
            var v = await Task.Run(OpenVault);
            string target = await Task.Run(() => v.StagedTarget(item.Id));
            if (target == null) footer.Text = await Task.Run(() => v.Recover(item.Id));
            else
            {
                var scan = await Task.Run(() => v.Review(item.Id));
                if (item != SelectedCopy) return;
                if (!ConfirmVault("중단된 복원 계속", "중단된 복원 기록과 임시 파일을 확인했습니다. 기존 파일은 덮어쓰지 않습니다.\n" +
                    "현재 규칙 " + scan.RuleVersion + " · 검토 단서 " + scan.review + "건\n" +
                    String.Join("\n",scan.Findings.ConvertAll(f => f.Location + " · " + f.Rule + " " + f.Reason)) +
                    "\n복원 위치  " + target + "\n" + MetadataSummary(item) + "\n복원 파일에는 현재 계정 전용 권한이 적용됩니다.\n복원하면 파일을 실행할 수 있습니다. 계속할까요?")) return;
                await Task.Run(() => v.ResumeRestore(item.Id,target));
                footer.Text = "중단된 복원 완료 · 보호 사본 유지";
            }
        }
        catch (VaultReceiptException e) { footer.Text = ReceiptMessage(e); }
        catch (Exception e) when (Vault.IsSpaceFailure(e)) { footer.Text = "공간 부족 · 여유 공간 확보 후 중단 확인을 다시 누르세요."; }
        catch (UnauthorizedAccessException) { footer.Text = "확인 보류 · 임시 파일과 저장소의 소유자 및 전용 권한을 확인하세요."; }
        catch { footer.Text = "확인 보류 · 경로, 잠금 또는 파일 변경을 확인하세요. 파일은 그대로 유지됩니다."; }
        finally { vaultBusy = false; }
        RefreshCopies(SelectedCopy?.Id);
    }

    void LoadCopies() => RefreshCopies(SelectedCopy?.Id);

    async void RefreshCopies(string selectedId)
    {
        if (vaultBusy) return;
        vaultBusy = true;
        try
        {
            items = await Task.Run(() => OpenVault().List());
            FilterCopies();
            foreach (DataGridViewRow row in copies.Rows)
                if ((row.Tag as VaultItem)?.Id == selectedId) { copies.CurrentCell = row.Cells[0]; break; }
            if (selectedId == null && Array.Exists(items, item => item.NeedsRecovery))
                footer.Text = "중단 작업이 있습니다. 해당 행을 선택하고 중단 확인을 누르세요.";
        }
        catch { copyDetail.Text = "보호 사본을 읽지 못했습니다. 계정과 저장소 권한을 확인하세요."; }
        finally { vaultBusy = false; }
    }

    void FilterCopies()
    {
        copies.Rows.Clear();
        foreach (var item in items)
            if ((item.OriginalPath + " " + item.Reason + " " + item.State).IndexOf(search.Text,StringComparison.CurrentCultureIgnoreCase) >= 0)
                copies.Rows[copies.Rows.Add(item.State,item.OriginalPath,item.Reason,item.ExpiresUtc?.ToLocalTime().ToString("yyyy-MM-dd") ?? "없음")].Tag = item;
        DescribeCopy();
    }

    void DescribeCopy()
    {
        var item = SelectedCopy;
        copyDetail.Text = item == null ? "표시할 사본이 없습니다." : item.Sha256 == null ? item.State :
            item.OriginalPath + "\r\n" + item.Reason + " · 규칙 " + item.RuleVersion + " · " + item.CreatedUtc.ToLocalTime() +
            "\r\nSHA-256 " + item.Sha256 + "\r\n" + MetadataSummary(item) + "\r\n" + RetentionPreview(item);
    }

    DateTime lastRetentionCheck = DateTime.UtcNow;

    void ObserveRetentionClock(DateTime now)
    {
        if (now >= lastRetentionCheck && now - lastRetentionCheck <= TimeSpan.FromDays(2))
            lastRetentionCheck = now;
    }

    static string MetadataSummary(VaultItem item)
    {
        string detail = item.OriginalModifiedUtc.HasValue
            ? "원본 수정 " + item.OriginalModifiedUtc.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") +
              " · 생성·수정 시각과 기본 속성 복원"
            : "이전 사본 · 원본 시각 정보 없음";
        return item.StreamCount == 0 ? detail : detail + "\r\n추가 데이터 스트림 " + item.StreamCount +
            "개 (" + item.StreamBytes + "바이트) · 텍스트 재검사 후 미확인 스트림도 함께 복원됩니다.";
    }

    string RetentionPreview(VaultItem item)
    {
        if (retentionDays == 0 || !includeExisting) return "기존 기한 유지 · 자동 삭제 잠금";
        DateTime now = DateTime.UtcNow;
        string result = Policy.Expiry(item.CreatedUtc,item.ExpiresUtc,now,lastRetentionCheck,retentionDays,true,includeExisting,false);
        if (result == "INVALID_PERIOD") return "기한 확인 필요 · 기존 기한 유지 · 삭제 잠금";
        if (result == "CLOCK_REVIEW") return "시계 확인 후 앱 재시작 필요 · 기존 기한 유지 · 삭제 잠금";
        lastRetentionCheck = now;
        var proposed = item.CreatedUtc.AddDays(retentionDays);
        if (!item.ExpiresUtc.HasValue || result == "SHORTENING_REVIEW")
            return "단축 제안 " + proposed.ToLocalTime().ToString("yyyy-MM-dd") + " · 기존 기한 유지 · 삭제 잠금";
        if (result == "EXPIRED_PREVIEW_ONLY") return "제안 기한 경과 · 실제 삭제 잠금";
        return "기존 항목 적용 미리보기 · " + proposed.ToLocalTime().ToString("yyyy-MM-dd") + " · 삭제 잠금";
    }

    async void CheckCopy()
    {
        var item = SelectedCopy;
        if (item == null || vaultBusy) return;
        vaultBusy = true;
        try
        {
            string text = await Task.Run(() => {
                var v = OpenVault();
                return v.Verify(item.Id) ? "검증 완료\r\n" + String.Join("\r\n",v.History(item.Id)) : "검증 실패 · 복원 금지";
            });
            if (item == SelectedCopy) copyDetail.Text = text;
        }
        catch { copyDetail.Text = "검증 또는 이력 확인 실패"; }
        finally { vaultBusy = false; }
    }

    async void RestoreCopy(bool alternate)
    {
        var item = SelectedCopy;
        if (item?.Sha256 == null || vaultBusy) return;
        if (item.HeldMissing && !alternate) { footer.Text = "분리 파일 없음 · 검증된 사본을 다른 위치로 복원하세요."; return; }
        if (item.NeedsRecovery) { footer.Text = "중단 확인 후 다시 시도하세요."; return; }
        vaultBusy = true;
        try
        {
            string path = item.OriginalPath;
            if (alternate)
                using (var d = new SaveFileDialog { FileName = Path.GetFileName(path), Title = "기존 파일이 없는 위치를 선택하세요", OverwritePrompt = false })
                {
                    if (d.ShowDialog(this) != DialogResult.OK) return;
                    path = d.FileName;
                }
            if (File.Exists(path)) { copyDetail.Text = "같은 이름의 파일이 있습니다. 다른 위치 복원을 선택하세요."; return; }
            var scan = await Task.Run(() => OpenVault().Review(item.Id));
            if (item != SelectedCopy) return;
            if (!ConfirmVault("복원 진행", "현재 규칙 " + scan.RuleVersion + " 재검사 · 검토 단서 " + scan.review + "건\n" +
                String.Join("\n",scan.Findings.ConvertAll(f => f.Location + " · " + f.Rule + " " + f.Reason)) + "\n" + path +
                "\n" + MetadataSummary(item) + "\n복원 파일에는 현재 계정 전용 권한이 적용됩니다.\n복원하면 파일을 실행할 수 있습니다. 영구 허용하지 않습니다. 복원할까요?")) return;
            await Task.Run(() => OpenVault().Restore(item.Id,path));
            footer.Text = item.HeldMissing ? "다른 위치에 사본 복원 완료 · 분리 파일 없음" :
                item.IsSeparated && alternate ? "다른 위치에 사본 복원 · 합성 원본은 분리 상태 유지" : "복원 완료 · 보호 사본 유지";
        }
        catch (VaultReceiptException e) { footer.Text = ReceiptMessage(e); }
        catch (Exception e) when (Vault.IsSpaceFailure(e)) { footer.Text = "저장 공간 부족 · 여유 공간 확보 후 목록과 중단 상태를 확인하세요."; }
        catch (UnauthorizedAccessException) { footer.Text = "복원 보류 · 파일과 폴더 권한을 확인하고 다른 위치를 선택하세요."; }
        catch { footer.Text = "복원 미확인 · 대상 경로와 이력을 확인하세요."; }
        finally { vaultBusy = false; }
        RefreshCopies(SelectedCopy?.Id);
    }
}
