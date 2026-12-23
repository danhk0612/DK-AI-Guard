# DK AI Guard

Windows에서 AI 개발 도구가 읽거나 실행하는 스킬, 플러그인, MCP 설정을 점검하는 프로젝트입니다. 직원이 단일 EXE를 열어 한국어로 결과를 이해하고 필요한 조치를 선택하는 것을 목표로 합니다. 일반 파일에 대한 백신 검사는 사용자가 선택한 경우 Microsoft Defender에 맡깁니다.

**상태 — 2.4 개발용 기준선. 배포판이 아닙니다.** 이전 AI Skill Check v2.3에 포함된 외부 CSV와 자동 다운로드, 관련 해시 목록은 이 저장소에 없습니다. 이 버전의 문구 검사는 기능 확인용입니다. 미검출이 안전을 보장하지 않습니다.

| 구분 | 현재 상태 |
|---|---|
| 로컬 검사 | 파일·폴더·드라이브·UNC 탐색, 일부 진단 스크립트 명칭 검토, 오류 분리 |
| 트레이 | ‘트레이로’ 버튼, 더블클릭 복귀, 상태 조회, 종료. 숨겨도 실시간 보호가 시작되지는 않음 |
| Defender | 별도 선택 시 상태·7일 이력, 빠른·전체·사용자 지정 검사 및 정의 업데이트. 조직 정책에 따라 조치 가능 |
| 다음 단계 | AI 경로 자동 발견, 변경 감시, 판정 근거와 출처, 격리함, 복원·삭제 정책 |
| 보류 | 외부 지표 배포, 서명, 설치 자동 시작, 공개 릴리스 |

## 개발 시작

Windows Codex는 [AGENTS.md](AGENTS.md)와 [인계 문서](docs/WINDOWS-CODEX.md)를 먼저 읽습니다. 격리와 복원 요구사항은 [보호 정책](docs/PROTECTION.md)을 따릅니다.

Windows 10/11, .NET SDK와 .NET Framework 4.8 대상 팩이 있는 개발 PC에서 저장소 루트 기준으로 실행합니다.

```powershell
dotnet build .\src\DK-AI-Guard.csproj -c Release
powershell.exe -NoProfile -File .\tests\Smoke.ps1
```

출력은 `src\bin\Release\net48\DK-AI-Guard.exe`입니다. 테스트는 임시 폴더 안의 합성 문서만 이용하며 Defender 검사를 호출하지 않습니다. 기존 검사 보고서는 가져오지 않습니다. 새 보고서는 `%LOCALAPPDATA%\DK-AI-Guard\Reports`에 저장합니다. 전체 경로가 포함되므로 외부 공유 전 검토하세요.

소스는 Linux에서 Roslyn과 net48 참조 어셈블리로 컴파일하고 내장 클래스의 기초 테스트를 통과했습니다. Windows SDK 프로젝트 빌드와 실제 GUI·Defender·RaiDrive 동작은 Windows에서 검증해야 합니다.
