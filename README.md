# DevMemoir Windows MVP 구현 작업 폴더

이 폴더에는 Windows MVP 앱의 첫 구현 후보, 설계 문서와 모의 데이터 시제품이 있다. Git 저장소가 초기화되었으며 앱은 아직 실제 개발 세션에서 검증되지 않았다. AI 작업의 단일 진입점은 [AGENTS.md](AGENTS.md)다.

- [구현 상태와 실행 안내](docs/implementation-status-2026-11-28.md): 완료된 코드·검증 증거·남은 MVP 검증
- [Windows 앱](src/DevMemoir.App/): WPF UI, Windows Graphics Capture, SQLite 저장·복구
- 빌드: .NET 10 SDK가 있는 Windows에서 `dotnet build DevMemoir.sln`. 실행 폴더 게시와 자체 점검 방법은 [실행 안내](docs/implementation-status-2026-11-28.md#실행)를 따른다. 일반 실행은 실제 화면을 기록할 수 있으므로 자체 점검 플래그와 구분한다.
- [제품 및 릴리스 명세 초안](docs/product-spec-v0.3.md): 최신 사용자 결정, M1과 M2의 기능·완료 기준, 이후 범위
- [Windows 구현 설계 초안](docs/windows-implementation-v0.1.md): 캡처·저장·보관·내보내기 구조, 검증 게이트
- [문서 지도](docs/README.md): 문서별 소유권과 변경 매핑
- [SDD 작업 절차](docs/sdd/workflow.md) 및 [요구사항 추적표](docs/sdd/traceability.md): 명세에서 구현·검증으로 이어지는 경로
- [MCP 연동 설계](docs/integrations/mcp-design-v0.1.md): Obsidian 사서·개발 조율자와의 경계
- [코드·문서 비평 보고서 2026-11-29](docs/reviews/code-doc-critique-2026-11-29.md): 문제·근거·우선순위와 사람 결정이 필요한 제안
- [인터랙티브 MVP 시제품](prototype/devmemoir-mvp.html) 및 [검증 안내](prototype/README.md): 타임라인부터 내보내기까지의 모의 조작

이 문서들은 Obsidian 볼트의 프로젝트 페이지를 직접 변경하지 않는다. 볼트 사서 처리는 별도 요청이 있을 때만 진행한다.
