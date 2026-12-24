# DK AI Guard

Windows에서 AI 개발 도구가 읽는 스킬, 플러그인, MCP 설정과 참조 스크립트를 검사하고 검토할 이유를 한국어로 알려 줍니다.

## [⬇ Windows용 DK-AI-Guard.exe 다운로드](https://github.com/danhk0612/DK-AI-Guard/releases/download/v2.5.1-rc.1/DK-AI-Guard.exe)

**v2.5.1-rc.1 공개 시험판** · 단일 EXE · 별도 설치 및 키 등록 불필요 · 코드 서명 없음

[릴리스 정보](https://github.com/danhk0612/DK-AI-Guard/releases/tag/v2.5.1-rc.1) · [SHA256.txt 다운로드](https://github.com/danhk0612/DK-AI-Guard/releases/download/v2.5.1-rc.1/SHA256.txt) · [사용 및 업데이트 안내](docs/RELEASE.md)

Windows 11과 .NET Framework 4.8 호환 환경에서 검증했습니다. 실행 전에 아래 방법으로 파일을 확인하세요. 해시가 다르거나 Windows에서 실행을 차단하면 보호 설정을 바꾸지 말고 중지하세요.

<details>
<summary>다운로드한 파일의 SHA-256 확인 방법</summary>

다운로드 폴더에서 PowerShell을 열고 다음 명령을 실행하세요.

```powershell
Get-FileHash -LiteralPath .\DK-AI-Guard.exe -Algorithm SHA256
```

결과의 `Hash`가 아래 값과 일치하는지 확인하세요. 해시는 파일을 대조하는 용도이며 게시자의 신원을 보증하지 않습니다.

```text
43B6D395ABDE5A82354B18D501D591C684880CFA8A7CD06E4641881A4CD092BB
```

</details>

## 처음 사용하기

1. **DK-AI-Guard.exe**를 더블클릭합니다.
2. **AI 환경 검사**로 기본 경로를 확인하거나 **대상 선택**에서 프로젝트 폴더를 추가합니다.
3. **검사 결과**에서 **검토 필요**와 **미확인** 항목을 선택해 경로, 근거, 권장 조치를 확인합니다.

기본 동작은 **알림만**입니다. 검토 단서는 악성 확정 판정이 아니며 미검출이 안전을 보장하지 않습니다. 일반 백신과 함께 사용하세요.

## 주요 기능과 제한

| 기능 | 동작 |
|---|---|
| AI 환경 검사 | 사용자 프로필과 로컬 `CODEX_HOME`에서 AI 관련 파일을 찾고, 선택한 프로젝트의 참조 스크립트와 추가 데이터 스트림을 검사합니다. |
| 변경 감시 | 선택한 폴더의 변경 후 재검사합니다. 실행 전 차단을 보장하지 않습니다. 트레이 유지와 로그인 시작은 별도로 선택합니다. |
| 보호 사본과 복원 | 현재 Windows 계정으로 사본을 암호화하고 복원 전 무결성과 내용을 확인합니다. **원본은 그대로 남습니다.** |
| Microsoft Defender | 사용자가 선택하면 상태와 이력을 조회하고 검사를 요청합니다. Defender 검사에는 Windows의 조치 정책이 적용됩니다. |
| 업데이트 | 내장 규칙을 사용합니다. **설정 → 버전 및 업데이트**에서 새 EXE로 교체하는 방법을 확인할 수 있습니다. |

실제 사용자 파일의 원본 격리와 자동 삭제는 지원하지 않습니다. **설정 → 합성 시험 도구 표시**를 켜면 앱이 만든 시험 문서로 격리와 복원을 확인할 수 있습니다.

## 문제 신고

[GitHub Issues](https://github.com/danhk0612/DK-AI-Guard/issues)에 버전과 재현 절차를 남겨 주세요. 전체 보고서에는 사용자 경로가 포함됩니다. **기록 → 요약 내보내기** 결과를 검토하고 실제 파일, 격리물, 키는 첨부하지 마세요.

<details>
<summary>개발 환경과 회귀 검사</summary>

Windows 10/11 개발 PC에 .NET SDK와 .NET Framework 4.8 대상 팩을 준비합니다. 저장소 루트에서 PowerShell로 실행합니다.

```powershell
dotnet build .\src\DK-AI-Guard.csproj -c Release
if ($LASTEXITCODE) { throw 'Build failed' }

foreach ($test in Get-ChildItem .\tests\*.ps1) {
    powershell.exe -NoProfile -File $test.FullName
    if ($LASTEXITCODE) { throw $test.Name }
}
```

출력은 `src\bin\Release\net48\DK-AI-Guard.exe`입니다. 위 검사는 합성 자료를 사용하며 Defender 검사를 호출하지 않습니다. `Layout.ps1`은 창을 표시하지 않고 화면 구조를 검사합니다.

[개발 규칙](AGENTS.md) · [작업 인계](docs/WINDOWS-CODEX.md) · [보호 정책](docs/PROTECTION.md) · [규칙 출처 검토](docs/RULE-SOURCES.md) · [2.4 실기 기록](docs/P0-P1.md)

</details>
