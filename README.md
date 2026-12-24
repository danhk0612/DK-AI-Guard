# DK AI Guard

Windows에서 AI 개발 도구가 읽거나 실행하는 스킬, 플러그인, MCP 설정을 점검하는 프로젝트입니다. 단일 EXE로 실행하며 검사 결과와 권장 조치를 한국어로 표시합니다. 일반 파일에 대한 백신 검사는 사용자가 선택한 경우 Microsoft Defender에 맡깁니다.

**[2.5.1-rc.1 공개 시험판](https://github.com/danhk0612/DK-AI-Guard/releases/tag/v2.5.1-rc.1)** · [사용 및 업데이트 안내](docs/RELEASE.md)

이전 AI Skill Check v2.3에 포함된 외부 CSV와 자동 다운로드, 관련 해시 목록은 이 저장소에 없습니다. 로컬 규칙은 검토할 단서를 표시합니다. 미검출이 안전을 보장하지 않습니다.

| 구분 | 현재 상태 |
|---|---|
| 로컬 검사 | 사용자 AI 후보 자동 발견, 선택한 프로젝트·드라이브에서 AI 파일 탐색, 참조 스크립트와 행별 근거 확인 |
| 트레이와 감시 | 선택한 폴더만 변경 후 재검사. 숨김, 로그인 시작, 감시 재연결은 별도 선택. 실행 전 차단 보장 없음 |
| Defender | 별도 선택 시 상태·7일 이력, 빠른·전체·사용자 지정 검사 및 정의 업데이트. 조직 정책에 따라 조치 가능 |
| 보호 사본 | 로컬 텍스트를 사용자 전용으로 보관·검증·복원. 원본 유지. 기한은 선택 사항이며 자동 삭제 없음 |
| 격리 시험 | 대상 경로와 방식을 확인하고 1회 동의한 합성 문서만 수동·자동 분리. 중지·복원·이력 복구 지원 |
| 추가 스트림 | 지원하는 로컬 파일과 복원 전 사본의 텍스트 단서·출처 표시 확인. 이진 값 등은 미확인으로 표시 |
| 동의 시험 | 설정에서 단일 TEST001 결과로 수동·자동 동의를 모의 판정. 오탐 의심 시 앱 종료까지 격리 시험 보류 가능 |
| 보류 | 사용자 파일의 원본 분리, 자동 조치, 외부 지표 공급, 코드 서명 |

## 실행과 업데이트

모든 사용자가 같은 Release EXE를 사용합니다. 내장 규칙과 수동 업데이트를 제공하므로 별도 키나 서비스 가입이 필요하지 않습니다. 코드 서명이 없는 시험판입니다. [GitHub Releases](https://github.com/danhk0612/DK-AI-Guard/releases)에 해당 버전이 게시된 뒤 파일과 SHA-256을 확인하세요.

1. Windows에서 `DK-AI-Guard.exe`를 실행합니다. 검사 결과의 **검토 필요**와 **미확인**을 확인합니다.
2. **설정 → 버전 및 업데이트**에서 현재 버전과 교체 방법을 확인합니다.
3. **합성 시험 도구 표시**는 기본 꺼짐입니다. 도구를 표시해도 파일 변경에 동의한 것으로 처리하지 않습니다.

## 개발 시작

Windows Codex는 [AGENTS.md](AGENTS.md)와 [인계 문서](docs/WINDOWS-CODEX.md)를 먼저 읽습니다. 격리와 복원 요구사항은 [보호 정책](docs/PROTECTION.md)을 따릅니다.

Windows 10/11, .NET SDK와 .NET Framework 4.8 대상 팩이 있는 개발 PC에서 저장소 루트 기준으로 실행합니다.

```powershell
dotnet build .\src\DK-AI-Guard.csproj -c Release
powershell.exe -NoProfile -File .\tests\Smoke.ps1
powershell.exe -NoProfile -File .\tests\Discovery.ps1
powershell.exe -NoProfile -File .\tests\Rules.ps1
powershell.exe -NoProfile -File .\tests\Defender.ps1

# 전체 회귀 검사. 각 스크립트는 별도 Windows PowerShell 프로세스에서 실행합니다.
foreach ($test in Get-ChildItem .\tests\*.ps1) {
    powershell.exe -NoProfile -File $test.FullName
    if ($LASTEXITCODE) { throw $test.Name }
}
```

출력은 `src\bin\Release\net48\DK-AI-Guard.exe`입니다. 검사는 합성 자료를 사용하며 Defender 검사를 호출하지 않습니다. Layout.ps1은 창을 표시하지 않고 컨트롤 트리를 렌더링합니다. 기존 검사 보고서는 가져오지 않습니다. 새 보고서는 `%LOCALAPPDATA%\DK-AI-Guard\Reports`에 저장합니다. 전체 경로가 포함되므로 외부 공유 전 검토하세요.

기본 검사 버튼은 사용자 프로필과 로컬 `CODEX_HOME`의 정해진 AI 후보만 확인합니다. 저장소는 ‘파일 또는 폴더 직접 선택’에서 루트를 추가하세요. 파일 하나를 선택하면 다른 파일을 추적하지 않습니다. 프로젝트·드라이브 탐색은 AI 관련 문서와 경로 위주로 검사합니다. Defender 사용자 지정 검사는 선택 경로 전체에 적용될 수 있습니다.

이전 [P0·P1 실기 기록](docs/P0-P1.md)은 2.4에 한정됩니다. 2.5에서는 [보호 정책](docs/PROTECTION.md)과 [규칙 출처 검토](docs/RULE-SOURCES.md)를 참조하세요. 외부 규칙 갱신은 꺼져 있습니다. 코드 서명과 규칙 서명은 향후 별도로 검토합니다.
