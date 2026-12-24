# 규칙 공급 후보 검토

확인일 2026-12-23 · 아래는 공개 원문을 확인한 개발 검토 기록이다. 실제 공급 승인은 없으며 데이터, 예제, 외부 규칙을 제품에 가져오지 않았다. 프로젝트 라이선스가 개별 제보·외부 링크·의존성이나 호스팅 서비스 이용 조건까지 보장하지 않는다.

| 후보 및 원문 | 사내 무료 이용·가공 | 자동 수집 | 재배포 및 출처 표시 | AI 적용 범위와 오탐 검토 |
|---|---|---|---|---|
| [OpenSSF malicious-packages](https://github.com/ossf/malicious-packages) · [LICENSE](https://raw.githubusercontent.com/ossf/malicious-packages/main/LICENSE) | Apache-2.0 적용분 가능 | 보류. 개별 제보 출처·API 조건 확인 필요 | Apache 조건 및 제3자 고지 확인 후 가능 | AI 플러그인·스킬 잠금 파일의 생태계·패키지·버전이 모두 일치하는지 확인. 이름만 같은 패키지와 철회 항목 제외 |
| [GitHub Advisory Database](https://github.com/github/advisory-database) · [LICENSE.md](https://raw.githubusercontent.com/github/advisory-database/main/LICENSE.md) | CC BY 4.0 적용분 가능 | [공식 API](https://docs.github.com/en/rest/security-advisories/global-advisories)는 malware 유형 별도 요청 지원. 서비스 조건 검토 전 중단 | 저작자와 출처, 라이선스 링크, 변경 내역 표시. 추가 제한 금지 | AI 관련 의존성으로 한정. 일반 취약점과 악성 패키지 구분, 생태계·영향 범위·철회 확인 |
| [Cisco Skill Scanner](https://github.com/cisco-ai-defense/skill-scanner) · [LICENSE](https://raw.githubusercontent.com/cisco-ai-defense/skill-scanner/main/LICENSE) | Apache-2.0 적용분 가능 | 보류. 각 규칙 파일·모델·외부 서비스 권리 별도 확인 | Apache 조건 및 별도 저작권 확인 후 가능 | 스킬 문서와 스크립트의 복합 근거 후보. 보안 교육용 예시와 부정 지시 오탐 측정 필요 |
| [Skillwright Scanner](https://github.com/seven-hills-software/skillwright-scanner) · [LICENSE](https://raw.githubusercontent.com/seven-hills-software/skillwright-scanner/main/LICENSE) | Apache-2.0 적용분 가능 | 보류. 동명 프로젝트와 별도 규칙·자산 출처 확인 필요 | Apache 조건 및 고지 보존 후 가능 | 지시문·숨겨진 텍스트 등 로컬 규칙 후보. 다국어, 예제 비밀값과 정상 문서 비교 필요 |

[Apache 2.0 제4조](https://www.apache.org/licenses/LICENSE-2.0)에 따라 재배포 시 라이선스 사본, 수정 표시, 관련 저작권·고지와 적용되는 NOTICE를 포함한다. [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/) 조건을 별도로 적용한다. 자동 수집 시 [GitHub 호출 제한](https://docs.github.com/en/rest/using-the-rest-api/rate-limits-for-the-rest-api)과 각 서비스 약관을 검토한다. 검토를 마치기 전에는 JFrog 자료와 마찬가지로 내장·수집하지 않는다.

## 외부 규칙 자동 갱신을 도입할 때의 조건

2.5.1-rc.1은 내장 규칙과 수동 EXE 교체만 제공한다. 아래 조건은 이 배포 방식의 선행 조건이 아니다.

1. 대상 파일별 출처·고정 리비전·사용권·고지·변경 이력과 담당자 승인을 확인한다. 오탐률은 아직 측정하지 않았다.
2. 배포용 공개키, 공급처, 키 교체 및 철회 절차를 결정한다. 로컬 합성 프로토콜 DKAI-TEST는 시험 전용이다. 실행 파일 서명과 규칙 서명을 독립 관리한다.
3. 손상·이전 버전·호환성·유효기간·다운로드 중단·오프라인·저장 실패·검사 중 버전 고정과 정상 문서 회귀를 다시 검증한다. 검토용 문구는 서명돼도 자동 격리 근거로 승격하지 않는다.
