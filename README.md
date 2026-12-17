# DevMemoir

개발하면서 지나간 화면 장면을 시간과 작업 맥락으로 기록해 두었다가, 블로그·영상 같은 콘텐츠의 자료로 다시 꺼내 쓰게 해 주는 Windows 우선 데스크톱 앱입니다.

## 무엇을 해 주나

- **기록**: 기록을 켜 두면 활성 창의 화면을 앱·창 전환, 클릭 뒤 변화, 입력 멈춤, 유휴 확인 시점에 자동으로 남깁니다. 촬영 전에 프로젝트를 고를 필요는 없습니다.
- **다시 찾기**: 기록 시작·끝 시간으로 묶인 세션 카드에서 장면 갤러리와 장면 상세로 들어갑니다.
- **콘텐츠로 정리**: 프로젝트 → 콘텐츠 → 장면 순서로 묶고, 콘텐츠마다 장면 순서와 캡션을 따로 둡니다. 한 장면을 원본 복제 없이 여러 콘텐츠에 쓸 수 있습니다.
- **꺼내 쓰기**: 선택한 장면 이미지와 캡션을 복사해 게시물 편집기에 붙여넣습니다. 보조 수단으로 PNG와 `manifest.json` 자료 폴더를 내보냅니다.
- **사생활과 용량**: 자료는 로컬(`%LOCALAPPDATA%\DevMemoir`)에 저장하며, AI API 전송 기능은 아직 없습니다(제품 원칙상 기본 Off). 앱·창을 직접 제외하고 일시정지·삭제할 수 있습니다. 입력 문자열·키 값·클립보드 내용은 수집하지 않습니다. 콘텐츠에 사용처를 적고(사용 기록) 한 달이 지난 원본은 사용자가 정한 용량을 넘을 때만 정리하고, 최대 용량에 도달하면 기록을 멈춥니다.

## 현재 상태

**M1(첫 완결 가치 흐름) 기능 코드의 첫 구현 후보이며, 실제 사용 검증 전**입니다. MVP 완료나 출시 준비 상태가 아닙니다.

- 확인된 것: 솔루션 빌드, 그리고 임시 폴더와 앱이 만든 테스트 창만 쓰는 저장·UI·캡처 자체 점검입니다. 사용자 화면은 촬영하지 않았습니다.
- 아직 확인하지 않은 것:
  - 일반 앱·브라우저·터미널, 여러 모니터, 관리자 창, 잠금 화면, OS 접근 철회에서의 실제 캡처와 실패 처리
  - 30–60분 실제 개발 세션의 캡처 누락, CPU 사용량, 시간당 저장량
  - 제외한 앱·창이 캡처와 내보내기에서 실제로 0건인지
  - 실제 게시물 편집기에 붙여넣기, 내보낸 자료로 콘텐츠 한 편 만들기
  - 기본 용량 프리셋·유휴 간격 등의 실측 조정
- 앞으로의 범위: M2에서 작업 관계·날짜별 갤러리, 유사 이미지 묶음, 반복 알림을, M3에서 기록한 장면을 골라 새 콘텐츠 초안을 만드는 이미지 정제 명령과 정지 캡처 기반 영상 스토리보드·MP4 렌더링을 다룹니다. 단계별 범위는 [제품 명세](docs/product-spec-v0.3.md)에 있습니다.

검증 기록과 남은 확인 목록 전체는 [구현 상태와 검증 기록](docs/implementation-status-2026-11-28.md)에 있습니다.

## 빠른 시작

Windows와 [.NET 10 SDK](https://dotnet.microsoft.com/download)가 필요합니다. 현재 대상 프레임워크는 `net10.0-windows10.0.26100.0`이며 Windows 11에서만 자체 점검했습니다. 배포 대상 Windows 버전은 M0 호환성 시험 뒤에 정합니다.

```powershell
# 저장소 루트에서 빌드
dotnet build DevMemoir.sln

# 자체 점검: 임시 폴더와 앱이 만든 테스트 창만 사용하며, 종료 코드 0이면 통과
$exe = "src/DevMemoir.App/bin/Debug/net10.0-windows10.0.26100.0/DevMemoir.App.exe"
(Start-Process $exe -ArgumentList "--self-test-store" -Wait -PassThru).ExitCode
(Start-Process $exe -ArgumentList "--self-test-ui" -Wait -PassThru).ExitCode
(Start-Process $exe -ArgumentList "--self-test-capture" -Wait -PassThru).ExitCode

# 일반 실행
& $exe
```

- 자체 점검 결과는 `%TEMP%`에 남습니다. 파일은 `devmemoir-store-check.json`, `devmemoir-capture-check.json`, `devmemoir-ui-*.png`이고, UI 점검이 실패하면 `devmemoir-ui-error.txt`도 생깁니다.
- 일반 실행은 실제 화면을 기록할 수 있습니다. 처음 실행하면 기록은 꺼져 있고, 시작 버튼을 눌러 기록 범위를 확인하고 허용해야 촬영이 시작됩니다.
- 실행 폴더 게시(`dotnet publish`) 방법은 [실행 안내](docs/implementation-status-2026-11-28.md#실행)를 참고하세요.

## 문서 지도

| 알고 싶은 것 | 문서 |
|---|---|
| 문서별 담당 범위와 우선순위 | [문서 지도](docs/README.md) |
| 제품 목적, 확정 결정, M0–M6 범위, 요구사항 | [제품 명세 v0.3](docs/product-spec-v0.3.md) |
| 캡처·저장·내보내기 기술 설계 | [Windows 구현 설계 v0.1](docs/windows-implementation-v0.1.md) |
| 구현된 범위, 검증 결과, 실행 방법 | [구현 상태와 검증 기록](docs/implementation-status-2026-11-28.md) |
| 명세에서 구현·검증까지의 절차와 추적 | [SDD 작업 절차](docs/sdd/workflow.md), [요구사항 추적표](docs/sdd/traceability.md) |
| 착수 게이트와 열린 위험, 비평 | [MVP 착수 전 설계 검토](docs/reviews/pre-mvp-design-review-2026-11-28.md), [M1 가치 검증 시나리오](docs/reviews/m1-value-test-scenario.md), [코드·문서 비평 2026-11-29](docs/reviews/code-doc-critique-2026-11-29.md) |
| 볼트 사서·개발 조율자와의 연동 경계(미구현 제안) | [MCP 연동 설계 v0.1](docs/integrations/mcp-design-v0.1.md) |
| 화면 흐름을 모의 데이터로 미리 보기 | [인터랙티브 시제품](prototype/devmemoir-mvp.html), [시제품 안내](prototype/README.md) |
| AI 에이전트 작업 규칙 | [AGENTS.md](AGENTS.md) |
