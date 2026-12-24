using System;
using System.IO;
using System.Text;
using System.Diagnostics;
using System.Threading.Tasks;

public static class Defender
{
    public const string Script = @"$ErrorActionPreference='Stop'
[Console]::OutputEncoding=[Text.UTF8Encoding]::new($false)
try {
 $op=$env:SKILLCHECK_OPERATION
 if($op -eq 'Update'){Update-MpSignature}
 $before=Get-MpComputerStatus
 if($null -eq $before.AntivirusEnabled){throw 'Defender 상태 미확인'}
 if($op -in 'QuickScan','FullScan','CustomScan'){
  if(!$before.AntivirusEnabled){throw 'Defender 비활성 상태입니다. 사내 백신 정책을 확인하세요.'}
  if($op -eq 'CustomScan'){
   Start-MpScan -ScanType CustomScan -ScanPath $env:SKILLCHECK_PATH
   '!PENDING 사용자 지정 검사 명령 반환. 완료 여부는 Defender 이벤트 1001에서 확인하세요.'
   return
  }else{
   $field=$op+'EndTime'
   Start-MpScan -ScanType $op
   $after=Get-MpComputerStatus
   if($after.$field -and $after.$field -gt $before.$field){'검사 종료 시각 갱신 '+$after.$field}
   else{'!PENDING 새 종료 시각 미확인. Windows 보안에서 진행 상태를 확인하세요.'}
  }
 }
 $s=Get-MpComputerStatus
 if($null -eq $s.AntivirusEnabled -or $null -eq $s.RealTimeProtectionEnabled){throw 'Defender 보호 상태 미확인'}
 '상태 조회 '+(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')+' | Defender '+$s.AntivirusEnabled+'   실시간 보호 '+$s.RealTimeProtectionEnabled
 if(!$s.AntivirusEnabled -or !$s.RealTimeProtectionEnabled){'!OFF 백신 또는 실시간 보호 비활성. 사내 정책을 확인하세요.'}
 '보안 정보 업데이트 '+$s.AntivirusSignatureLastUpdated+'   재시작 필요 '+$s.RebootRequired
 '빠른 검사 종료 '+$s.QuickScanEndTime+'   전체 검사 종료 '+$s.FullScanEndTime
 $all=@(Get-MpThreat)
 $map=@{}
 foreach($t in $all){
   if($null -eq $t.IsActive){throw '활성 위협 상태 미확인'}
   $map[[string]$t.ThreatID]=$t.ThreatName
 }
 $active=@($all|Where-Object {$_.IsActive})
 foreach($t in $active){'!ACTIVE '+$t.ThreatName+' | ID '+$t.ThreatID+' | 실행 이력 '+$t.DidThreatExecute
   foreach($v in $t.Resources){if($v){'!PATH '+($v -replace '[\r\n]',' ')}}}
 $since=(Get-Date).AddDays(-7)
 $history=@(Get-MpThreatDetection|Where-Object {$_.InitialDetectionTime -ge $since}|Sort-Object InitialDetectionTime -Descending)
 $labels=@{0='미확인';1='탐지';2='치료';3='격리';4='제거';5='허용';6='차단';102='격리 실패';103='제거 실패';104='허용 실패';107='차단 실패'}
 $execs=@{0='미확인';1='차단';2='허용';3='실행 중';4='실행 중 아님'}
 $failed=0
 $shown=@{}
 $seen=@{}
 $stats=@{}
 foreach($d in $history){
   $id=[string]$d.ThreatID
   $name=$map[$id]
   if(!$name){$name='이름 미확인'}
   $status=$labels[[int]$d.ThreatStatusID]
   if(!$status){$status='기타'}
   $stats[$status]=1+[int]$stats[$status]
   $execution=$execs[[int]$d.CurrentThreatExecutionStatusID]
   $code='0x{0:X8}' -f ([long]$d.ThreatStatusErrorCode -band 4294967295L)
   if($code -eq '0x800700DF'){$code+=' 파일 크기 제한'}
   $flag='!HISTORY '
   $fail=($d.ActionSuccess -eq $false -or [int]$d.ThreatStatusID -ge 100)
   if($fail){$flag='!FAIL ';$failed++}
   if(!$fail -and !$shown.ContainsKey($id)){$shown[$id]=$true;'!NAME '+$name+' | ID '+$id}
   $flag+$name+' | '+$status+' ('+$d.ThreatStatusID+') | ID '+$id+' | '+$d.InitialDetectionTime+' | 조치 성공 '+$d.ActionSuccess+' | '+$code
   '!DETAIL 실행 상태 '+$execution+' ('+$d.CurrentThreatExecutionStatusID+') | 조치 코드 '+$d.CleaningActionID+' | 추가 조치 '+$d.AdditionalActionsBitMask+' | 관련 프로세스 '+($d.ProcessName -replace '[\r\n]',' ')
   foreach($v in $d.Resources){
     if(!$v){continue}
     $v=$v -replace '[\r\n]',' '
     '!PATH '+$v
     if($fail -and $v -match '^(?:containerfile|file):_(.+)$'){
       $base=($Matches[1] -split '->',2)[0]
       $seen[$base]=$true
     }
   }
 }
 '최근 7일 탐지 '+$history.Count+'건 (다른 검사 포함) | 조치 실패 이력 '+$failed+'건'
 foreach($k in ($stats.Keys|Sort-Object)){'  '+$k+' '+$stats[$k]+'건'}
 if($failed){
  '실패 관련 원본 경로 '+$seen.Count+'개 (중복 제외, 현재 존재 여부 미확인)'
  foreach($p in ($seen.Keys|Sort-Object)){'!SOURCE '+$p}
 }
 '!COUNT '+$active.Count
} catch { exit 1 }";
    public static void Parse(SkillScan s, string line)
    {
        int cut = line.IndexOf(' ');
        string tag = cut < 0 ? "" : line.Substring(0, cut), v = line.Substring(cut + 1);
        switch (tag)
        {
            case "!COUNT":
                s.active = int.Parse(v);
                s.gotStatus = true;
                s.Line("DEFENDER", "조회 시점 활성 위협 " + v + "건");
                break;
            case "!OFF":
                s.protectionOff++;
                s.Line("PROTECTION", v);
                break;
            case "!ACTIVE":
                s.Line("ACTIVE", v);
                break;
            case "!PENDING":
                s.uncheckedScan++;
                s.Line("UNCONFIRMED", v);
                break;
            case "!FAIL":
                s.failures++;
                s.Line("ACTION_FAILED", v, s.failures <= 15);
                break;
            case "!NAME":
                s.Line("RECENT_NAME", v);
                break;
            case "!SOURCE":
                s.Line("CHECK_PATH", v, false);
                break;
            case "!PATH":
            case "!DETAIL":
            case "!HISTORY":
                s.Line(tag.Substring(1), v, false);
                break;
            default:
                s.Line("DEFENDER", line);
                break;
        }
    }

    public static void Run(SkillScan s, string op, string path)
    {
        s.gotStatus = false;
        s.active = 0;
        s.Line("DEFENDER", op + " " + path);
        try
        {
            string sys = Environment.SystemDirectory;
            string exe = Path.Combine(sys, @"WindowsPowerShell\v1.0\powershell.exe");
            var start = new ProcessStartInfo(exe, "-NoLogo -NoProfile -NonInteractive -Command \"" + Script.Replace("\r", " ").Replace("\n", "\r\n") + "\"")
            {
                WorkingDirectory = sys,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            start.EnvironmentVariables["SKILLCHECK_OPERATION"] = op;
            start.EnvironmentVariables["SKILLCHECK_PATH"] = path ?? "";
            start.EnvironmentVariables["PSModulePath"] = Path.Combine(Path.GetDirectoryName(exe), "Modules");
            using (var p = Process.Start(start))
            {
                var err = p.StandardError.ReadToEndAsync();
                ReadResult(s, op, p.StandardOutput, () =>
                {
                    p.WaitForExit();
                    return p.ExitCode == 0 && String.IsNullOrWhiteSpace(err.Result);
                });
            }
        }
        catch (Exception)
        {
            s.Error("Defender 요청 실패. 상태 미확인. 권한 및 조직 정책을 확인하세요.");
        }
    }

    // A partial stream is not proof of a successful status query.
    static void ReadResult(SkillScan s, string op, TextReader output, Func<bool> succeeded)
    {
        string line, last = null;
        while ((line = output.ReadLine()) != null)
        {
            last = line;
            if (!line.StartsWith("!COUNT ", StringComparison.Ordinal))
                Parse(s, line);
        }

        int count;
        if (succeeded() && last != null)
        {
            if (op == "CustomScan" && last.StartsWith("!PENDING ", StringComparison.Ordinal))
                return;
            if (last.StartsWith("!COUNT ", StringComparison.Ordinal) &&
                int.TryParse(last.Substring(7), out count) && count >= 0)
            {
                Parse(s, last);
                return;
            }
        }
        s.Error("Defender 요청 실패 또는 결과 불완전. 상태 미확인. 권한 및 조직 정책을 확인하세요.");
    }
}
