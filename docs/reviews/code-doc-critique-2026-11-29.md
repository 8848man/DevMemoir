# 코드·문서 비평 보고서 · 2026-11-29

상태: 검토 의견 · 작성: Claude(Orca 워커, 볼트 과제 디스패치) · 대상: `src/`, `README.md`, `docs/` · 기준 커밋 `3025c5b`

이 보고서는 저장소의 현재 코드와 문서를 읽고 문제·근거·우선순위·제안을 정리한다. 사람 결정이 필요 없는 정정은 같은 브랜치(`claude/critique-fixes-2026-11-29`)에서 고쳤다(아래 "이번 변경에서 고친 항목"). 제품 방향, 기존 결정, 개인정보 정책에 걸리는 항목은 **제안만** 남긴다. 제안을 확정할 때는 [SDD 작업 절차](../sdd/workflow.md)대로 제품 명세·구현 설계·추적표를 같이 갱신한다.

우선순위: **P1** 데이터·개인정보·정책 결과를 바꿀 수 있음 / **P2** 실제 사용 시 성능·안정성 문제 가능 / **P3** 정리·일관성.

## 1. 이번 변경에서 고친 항목

| # | 문제 | 근거 | 조치 |
|---|---|---|---|
| F1 | 두 번째 인스턴스 실행 시 종료 경로에서 예외. `new Mutex(true, …, out firstInstance)`가 `false`를 돌려주면 이 프로세스는 뮤텍스를 소유하지 않는다. 그런데도 `OnExit`가 `ReleaseMutex()`를 호출하므로 `ApplicationException`이 난다. | `src/DevMemoir.App/App.xaml.cs` `OnStartup`/`OnExit` | 소유하지 않은 뮤텍스는 즉시 `Dispose`하고, 소유한 경우에만 `_instanceLock`에 둔다. |
| F2 | 500ms마다 `Process.GetCurrentProcess()`를 새로 만들고 `Dispose`하지 않는다. | `MainWindow.xaml.cs` `Tick` | 자기 프로세스 이름을 정적 필드에 한 번만 캐시한다. |
| F3 | `RefreshAll`이 디스크 전체를 훑는 `UsedBytes()`를 연속 두 번 호출한다. | `MainWindow.xaml.cs` `RefreshAll` | 한 번 계산한 값을 두 표시에 함께 쓴다. |
| F4 | `CaptureRow` 매핑 코드가 세 곳에 중복된다. `ListContentCaptures`만 순서 열을 null 검사 없이 읽는다. | `Data/AppStore.cs` `QueryCaptures`, `Data/ContentCatalog.cs` `ListContentCaptures`·`ListProjectOnlyCaptures` | `ReadCaptureRows` 하나로 합쳤다. 열 순서는 세 쿼리가 같다. |
| F5 | 호출처가 없는 `AppStore.Reorder`(구 전역 선택 순서) | 저장소 전체 검색 결과 0건 | 삭제. `Select`·`ListSelectedCaptures`·`AddPublication`은 이전 데이터 이전과 저장 자체 점검이 쓰므로 유지했다. |
| F6 | UI 자체 점검의 페이지 렌더 루프가 `SaveUiFrame`과 같은 코드를 반복한다. | `App.xaml.cs` `RunUiSelfTest` | `SaveUiFrame` 호출로 교체(출력 파일명 동일). |
| D1 | 구현 설계 12장의 테이블 목록에 `project_captures`가 빠졌다. `sessions.title`·`contents.updated_at` 열 추가도 적혀 있지 않다. | `docs/windows-implementation-v0.1.md` 12장, `Data/ContentCatalog.cs` `InitializeCatalog` | 목록과 열 추가 방식을 실제 코드에 맞췄다. |
| D2 | MCP 설계가 "이 프로젝트 폴더도 Git 저장소가 아니므로"라고 적는다. 2026-11-28에 저장소가 초기화되어 이 문구는 지난 정보다. | `docs/integrations/mcp-design-v0.1.md` 2·6장 | Git 사실만 정정했다. 볼트 `sessions.json` 등록·자동 배분 상태는 볼트·조율자 소유라 판단하지 않는다고 적었다. |
| D3 | 실행 안내와 M1 시험 시나리오가 `out/win-x64/…exe`를 링크한다. 그런데 `out/`은 `.gitignore` 대상이라 새로 받은 저장소에서는 링크가 깨진다. 게시 명령도 없다. | `docs/implementation-status-2026-11-28.md` 실행, `docs/reviews/m1-value-test-scenario.md` 준비 1, `.gitignore` | 검증한 `dotnet publish` 명령과 자체 점검 플래그·결과 파일 위치를 적었다. 시나리오는 실행 안내로 연결했다. |
| D4 | 추적표 머리말이 "2026-11-28 반영"이지만 행에는 11-29 증거가 있다. | `docs/sdd/traceability.md` | 머리말 날짜 정정. |
| D5 | README에 빌드·실행 진입점과 이 보고서가 없다. | `README.md`, `docs/README.md` | 링크 추가. |

검증: Debug 빌드 경고 0·오류 0. `--self-test-store`, `--self-test-ui` 종료 코드 0(변경 전·후 모두). Release `dotnet publish … -o <임시 폴더>` 성공 뒤 해당 실행 파일의 `--self-test-store`도 0이었다. `--self-test-capture`는 이번 변경이 캡처 코드를 건드리지 않아 실행하지 않았다. 두 번째 인스턴스 시나리오(F1)는 사용자의 실제 LocalAppData 자료로 앱을 띄워야 재현되므로 실행하지 않았다. 근거는 .NET `Mutex.ReleaseMutex` 계약(소유하지 않은 스레드에서 호출하면 `ApplicationException`)이다.

## 2. 제안: 사람 결정이 필요한 항목

### P1 — 개인정보·보관 정책에 영향

| # | 문제 | 근거 | 제안 | 왜 결정이 필요한가 |
|---|---|---|---|---|
| P1-1 | **세션 일괄 연결이 자동 정리를 사실상 끈다.** 기록 종료 대화상자의 `AssignSessionToProjects`는 세션의 모든 장면을 `project_captures`(직접 보관)에 넣는다. `CleanupExpired`는 직접 보관 관계가 하나라도 있으면 그 원본을 영구 보호한다. 그래서 프로젝트에 연결한 세션의 장면은 콘텐츠로 발행된 뒤에도 자동 삭제 후보가 되지 않는다. | `Data/ContentCatalog.cs` `AssignSessionToProjects`, `Data/AppStore.cs` `CleanupExpired`의 `EXISTS (SELECT 1 FROM project_captures …)` | (a) 세션 일괄 연결을 직접 보관과 다른 관계(예: `session_projects`)로 저장해 보호 대상에서 빼거나, (b) 발행 콘텐츠에 들어간 장면은 직접 보관이어도 만료 후보로 보는 규칙을 명세에 추가한다. | 명세 6장 "프로젝트에만 보관한 장면은 미발행 자료"와 M1-05 "세션 장면 전체를 한꺼번에 보관"이 이 상황에서 충돌한다. 어느 쪽을 우선할지는 제품 결정이다. |
| P1-2 | **창 제목 제외가 완전 일치뿐이다.** 브라우저·IDE 제목은 탭·파일마다 바뀌므로 실제로는 거의 제외되지 않는다(`"a.cs - VS Code"` ≠ `"b.cs - VS Code"`). | `MainWindow.xaml.cs` `Tick`·`CaptureAsync`의 `ExcludedWindowTitles.Contains(window.Title, …)` | 부분 일치(포함) 또는 와일드카드 규칙을 두고, 설정 화면에 규칙 의미를 표시한다. | 명세 8장이 "수동 제외 대상의 세부 단위와 기본값"을 M1 전 미정으로 둔다. |
| P1-3 | **저장 직전 재확인이 캡처 시작 시의 제목을 쓴다.** `CaptureAsync`는 캡처 뒤 최신 설정을 다시 읽는다. 하지만 비교하는 제목은 캡처 전에 읽은 `window.Title`이다. 캡처 중 창 제목이 제외 대상으로 바뀌면 저장될 수 있다. | `MainWindow.xaml.cs` `CaptureAsync` 재확인 블록 | 재확인 때 같은 `HWND`의 현재 제목·프로세스를 다시 읽어 함께 비교한다. 저장되는 `window_title`도 그 값으로 맞춘다. | 구현 상태 기록이 "저장 직전 재확인"을 완료로 적고 있다. 제외 규칙 해석(P1-2)과 함께 정해야 한다. |
| P1-4 | 내보내기 manifest의 `pixelHash` 필드가 실제로는 `"{W}x{H}-{hash}"` 저장 키다. manifest에 실행 파일 이름(`appName`)이 들어간다. 이는 명세 M1-06의 필드 목록(순서·캡션·시각·트리거·세션 참조)에 없다. | `Data/ContentExporter.cs` | 필드 이름을 `payloadKey`로 바꾸거나 해시만 넣는다. `appName`의 포함 여부는 명세에 명시한다. 형식 변경 시 `format` 버전을 올린다. | 내보낸 사본은 앱 밖에 남는 자료라 포함 필드는 개인정보 범위 결정이다. 구현 설계 7장은 창 제목만 기본 제외로 적었다. |

### P2 — 실제 세션에서 드러날 성능·안정성 위험

| # | 문제 | 근거 | 제안 |
|---|---|---|---|
| P2-1 | 전역 저수준 마우스 훅(`WH_MOUSE_LL`)이 UI 스레드에 걸려 있다. 그런데 `RefreshAll`은 UI 스레드에서 SQLite 조회 10여 회, 프로젝트별 N+1 조회, 디렉터리 전체 순회를 동기로 한다. 훅 콜백이 `LowLevelHooksTimeout`을 넘기면 **시스템 전체 마우스가 끊기고**, Windows가 훅을 조용히 제거할 수 있다. | `MainWindow.xaml.cs` `RefreshStatus`(`SetWindowsHookEx(14, …)`), `RefreshAll` | 훅을 전용 스레드(메시지 루프 포함)로 옮기거나, 구현 설계의 원안대로 Raw Input으로 바꾼다. M0-G02 측정 항목에 "기록 중 마우스 지연"을 추가한다. |
| P2-2 | `UsedBytes()`가 호출될 때마다 데이터 폴더 전체를 순회한다. `CleanupExpired`는 후보마다 다시 순회하므로 O(후보×파일)이다. 캡처 1회에도 2–4회 호출된다. | `Data/AppStore.cs` `UsedBytes`·`CleanupExpired`, `MainWindow.xaml.cs` `CaptureAsync` | `payloads.bytes` 합 + DB·WAL 파일 크기로 계산하고, 정리 루프에서는 지운 바이트를 빼 가며 판단한다. 이 방식은 사용량 정의(구현 설계 8장)를 바꾸지 않는다. |
| P2-3 | 캡처마다 D3D11 장치와 WGC 세션을 새로 만든다. 겹친 후보는 기록 없이 버린다. | `Capture/WgcCapture.cs` `CapturePngAsync`, `MainWindow.xaml.cs` `CaptureAsync`의 `_capturing` 검사 | 이미 문서화된 후속 과제(구현 설계 12장)다. 장치 재사용과 건너뜀 카운터부터 넣으면 M0 측정의 해석이 쉬워진다. |
| P2-4 | 세션 장면 조회에 상한이 없다. 썸네일 변환기는 UI 스레드에서 파일을 동기로 읽어 디코드하고, `RefreshAll`마다 `ItemsSource`를 갈아 끼워 전부 다시 디코드한다. | `Data/AppStore.cs` `QueryCaptures`(세션 조회에 `LIMIT` 없음), `PathToImageConverter.cs` | 썸네일 캐시(구현 설계 5장의 "재생성 가능한 캐시")와 목록 가상화·페이지 조회. |
| P2-5 | `SaveCapture`는 같은 해시를 동시에 저장하면 경합할 수 있다. 실패 롤백 시 다른 저장이 방금 등록한 공유 파일을 지울 수 있다. 현재는 `_capturing` 직렬화 덕분에 발생하지 않는다. | `Data/AppStore.cs` `SaveCapture` catch 블록 | 캡처 큐를 도입할 때 해시 단위 잠금 또는 "INSERT 성공 시에만 파일 확정" 순서로 바꾼다. |

### P3 — 정리·일관성

| # | 문제 | 근거 | 제안 |
|---|---|---|---|
| P3-1 | `MainWindow.xaml.cs`(약 1,000줄)에 캡처 스케줄러·정책·UI가 섞여 있다. | 구현 설계 12장도 후속 리팩터링으로 적음 | 캡처 결정(트리거·제외·용량)을 UI 없는 클래스로 떼면 자체 점검으로 트리거 로직을 시험할 수 있다. |
| P3-2 | 스키마 변경이 `PRAGMA user_version=1` 고정 + 열 존재 검사로 흩어져 있다. | `Data/AppStore.cs` 생성자, `Data/ContentCatalog.cs` `InitializeCatalog` | `user_version` 기반 순차 마이그레이션으로 정리한다. 다음 스키마 변경 때 같이 하면 된다. |
| P3-3 | 발행된 콘텐츠에 대한 no-op 호출도 `updated_at`을 갱신해 "최근 콘텐츠" 순서를 바꾼다. | `Data/ContentCatalog.cs` `RemoveCaptureFromContent`·`SetContentCaption`·`ReorderContent`의 `TouchContent` | 영향받은 행이 있을 때만 갱신한다. 현재 UI는 발행 콘텐츠의 편집 버튼을 막아 체감 영향은 작다. |
| P3-4 | `AddProject`가 같은 이름이면 조용히 기존 프로젝트를 돌려준다. | `Data/ContentCatalog.cs` `AddProject`(`INSERT OR IGNORE`) | 이 동작이 의도라면 UI에 "기존 프로젝트를 열었습니다"라고 알린다. |
| P3-5 | `PauseClicked`에서 재개하며 새 세션을 만들 때 `_selectedSessionId`를 갱신하지 않는다. 그래서 타임라인이 이전 세션을 계속 보여준다. | `MainWindow.xaml.cs` `PauseClicked` | `StartClicked`와 같이 선택 세션을 맞춘다. 이 경로는 일시정지 상태로 앱을 다시 연 뒤 재개할 때 생긴다(`OnLoaded`는 일시정지면 세션을 만들지 않음). 의도된 세션 모델 확인 뒤 고친다. |
| P3-6 | `--self-test-store` 실패 시 `App`이 예외를 삼킨다. 결과 JSON은 `StoreSelfTest`가 남기지만 그 전에 실패하면 원인이 없다. | `App.xaml.cs` `catch { Shutdown(1); }` | 예외를 `%TEMP%`에 기록한다. |
| P3-7 | SDD 절차가 "이슈 트래커와 PR 운영은 아직 없다"고 적는다. 그런데 GitHub 원격과 PR 기반 워커 흐름(ADR-010)이 쓰이기 시작했다. | `docs/sdd/workflow.md` 마지막 문단 | 개발 운영 방식의 결정이므로 사람이 정해 갱신한다. |

## 3. 문서 전반 관찰

- 소유권 구분(명세/설계/상태/추적표)이 잘 지켜진다. "구현됨"과 "검증됨"을 구분해 과장된 완료 표시가 없다.
- 구현 상태 기록은 날짜별로 덧붙이는 형식이라, 현재 상태를 한눈에 보기 어렵다. 파일명의 날짜(11-28)와 내용(11-29)도 어긋난다. 상단 "구현된 흐름"을 최신 요약으로 유지하고 날짜별 기록은 아래 변경 이력으로 내리는 구성을 제안한다(문서 구조 변경이라 이번에는 하지 않음).
- AGENTS.md 4장은 "별도 재개 요청 전에는 `vault_request_ingest`를 하지 않는다"고 적는다. 이번 과제는 사용자가 전달한 디스패치가 ingest 요청까지 명시해, 최신 직접 지시 우선 원칙에 따라 요청했다. 재개 여부를 AGENTS.md에 반영할지는 사용자가 정한다.
