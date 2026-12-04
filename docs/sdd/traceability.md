# DevMemoir 요구사항 추적표

상태: 2026-11-29까지의 첫 구현 후보와 자체 점검 반영, 2026-12-02 M4 개발 사건 기록 요구사항(M4-01–M4-07) 행 추가, 2026-12-03 개인정보 정책 결정 ①·②·④ 반영(M1-07 프리셋 방식, M1-12·M4-08 행 추가), 2026-12-04 이미지 정제 설계안 채택(M3-02–M3-04·M4-09 행 추가) · 요구사항의 원본은 [제품 명세 v0.3](../product-spec-v0.3.md)이다. [구현·검증 기록](../implementation-status-2026-11-28.md)은 자체 테스트와 남은 실제 사용 시험을 구분한다.

| ID | 단계 | 설계 위치 | 검증 증거로 남길 것 | 상태 |
|---|---|---|---|---|
| M0-G01 | M0 | [구현 설계 3장](../windows-implementation-v0.1.md#3-m0의-최우선-기술-게이트), [실험 절차·차단 기록](../reviews/m0-capture-experiment-2026-12-01.md) | 과거 자체 테스트 창 WGC 성공 기록은 있으나 2026-12-01 사용성 점검에서 `0x80070424`로 실패. 일반 앱·제외·OS 철회·잠금·다중 모니터·DPI 실측 필요 | 부분 구현 |
| M0-G02 | M0 | [구현 설계 3·8장](../windows-implementation-v0.1.md), [클릭 훅 스레드](../../src/DevMemoir.App/Capture/MouseClickHook.cs), [실험 절차·차단 기록](../reviews/m0-capture-experiment-2026-12-01.md) | 촬영·해시·저장 작업을 UI 밖으로 이동하고 클릭 훅을 전용 메시지 스레드로 분리. 겹친 후보의 사유·시각 기록과 페이지 조회 자체 점검은 [구현 상태 기록](../implementation-status-2026-11-28.md)에 기록. 2026-12-01 이 worktree의 NuGet 복원 실패로 실측 불가. 실제 개발 세션의 저장량·CPU·후보 누락·마우스 지연 측정 필요 | 부분 구현 |
| M0-G03 | M0 | [공개 기준 조사](../research/screenpipe-baseline-2026-11-28.md) | 기준 App v2.7.175·태그 커밋 `22cd331`·기준 시점 라이선스(2026-12-01 `gh`로 재확인). 공개 기능군 25행의 구분·단계·검증 방법·완료 기준과 M1/M2 ID 연결. 보류 항목 범위는 2026-12-03 사용자 결정 반영(대조표 2.1절: P2·P4 M4–M5 후보, A5 M4 재검토, A2·A6 범위 밖). 후보 항목의 요구사항 ID·추적 행은 착수 시 추가 | 검증됨 |
| M1-01 | M1 | [구현 설계 2·4장](../windows-implementation-v0.1.md) | 세션 시작·일시정지·재개·종료 후 상태·타임라인 현장 확인 | 구현됨 |
| M1-02 | M1 | [구현 설계 4·5장](../windows-implementation-v0.1.md) | 겹친 후보는 `capture_busy` 공백으로 기록하도록 구현. 전환·클릭 변화·입력 정지·유휴 캡처의 트리거·시각 현장 기록 필요 | 부분 구현 |
| M1-03 | M1 | [구현 설계 5·6장](../windows-implementation-v0.1.md) | 합성 이미지 3발생/1페이로드·재시작 유지 통과, 실제 화면 반복 확인 필요 | 구현됨 |
| M1-04 | M1 | [구현 설계 3·7장](../windows-implementation-v0.1.md), [제외 판정](../../src/DevMemoir.App/Capture/CaptureExclusion.cs) | 세션 삭제 자체 점검 통과. 2026-11-29 제목 부분 일치·대소문자 무시, 후보/현재 값의 제외, 전경 창 변경 폐기를 `--self-test-exclusion`로 점검. 실제 UI·캡처·내보내기 확인 필요 | 구현됨 |
| M1-05 | M1 | [관계 흐름](../ux/project-content-relations-v0.1.md) · [콘텐츠 계층 구현](../../src/DevMemoir.App/Data/ContentCatalog.cs) | 세션 카드→장면 갤러리, 프로젝트→콘텐츠 전용 상세→프로젝트 왕복, 장면 관계·캡션 자체 UI 점검 통과. 세션 갤러리 100장 페이지 조회는 저장 자체 점검 통과. 종료 대화상자와 실제 사용 UI·대량 자료 성능 확인 필요 | 구현됨 |
| M1-06 | M1 | [구현 설계 9장](../windows-implementation-v0.1.md) | `devmemoir-v2`·`payloadKey`·`appName` 기본 제외/선택 포함 저장 자체 점검 통과(2026-11-29). 실제 편집기 붙여넣기·콘텐츠 한 편 제작 필요 | 구현됨 |
| M1-07 | M1 | [구현 설계 8장](../windows-implementation-v0.1.md) | T 초과 정리 합성 검증. H 도달 현장 확인·기본값 실측 필요. 기본 프리셋 방식은 기록 시간 기반 프리셋 + 디스크 상한으로 결정(2026-12-03, 명세 6장): 프리셋 3종 계산·여유 공간 초과 시 낮은 프리셋 제안·"약 N시간 분량" 표시는 미구현이며, 수치는 M0 `r` 측정 뒤 결정. 그 전에는 5/10 GiB 임시값 유지 | 구현됨 |
| M1-08 | M1 | [구현 설계 7장](../windows-implementation-v0.1.md) | 기본 Off, M1 앱에서 원격 AI 전송 없음 확인 | 구현됨 |
| M1-09 | M1 | [구현 설계 3·4장](../windows-implementation-v0.1.md) | 앱 설정 유지 합성 검증. OS 철회·재허용 동작 확인 필요 | 부분 구현 |
| M1-10 | M1 | [구현 설계 6·8장](../windows-implementation-v0.1.md), `AppStore.CleanupExpired` | 공유 미발행 참조 보호·만료 정리 합성 검증. 2026-11-29 직접 보관한 발행 콘텐츠 장면의 만료, 삭제 시작 용량 이하 보존, 콘텐츠 밖 직접 보관 장면 보호를 `--self-test-store`로 확인. 실제 자료 확인 필요 | 구현됨 |
| M1-11 | M1 | [구현 설계 6·8장](../windows-implementation-v0.1.md) | 원본 삭제 후 발행 참조 2건 유지 합성 검증, UI 검색 확인 필요 | 구현됨 |
| M1-12 | M1 | [구현 설계 7장](../windows-implementation-v0.1.md#7-수동-제외와-데이터-보호), `PrivacyNotice`, `MainWindow`, `AppSettings` | 2026-12-03: 전용 고지 창·설정 상시 요약이 같은 문구를 읽고 수락 버전을 설정에 저장한다. 첫 기록·재개·재시작 자동 재개 전에 버전 0 또는 동의 없음이면 기록을 막는다. 2026-12-04: NuGet 복원 성공, Debug 빌드 경고·오류 0, `--self-test-store` 종료 코드 0으로 버전 기본값·재시작 유지를 합성 검증([기록](../implementation-status-2026-11-28.md#2026-12-04-nuget-접근-환경에서의-후속-검증)). 2026-12-04: `--self-test-privacy-ui`에서 격리된 임시 저장소와 실제 WPF 버튼·고지 창을 사용해 거절 뒤 세션·캡처 0건, 수락 버전의 재시작 유지, 이전 수락 버전(0)에서 확대 버전(1) 재동의 거절·수락, 설정 요약과 고지 문구 일치를 확인했다. 점검 중 캡처 타이머를 시작하지 않았다. Debug 빌드와 자체 점검 통과. 실제 개발 세션 사용 검증은 별도 남음 | 합성 UI 검증 완료·현장 검증 대기 |
| M2-01 | M2 | [구현 설계 6장](../windows-implementation-v0.1.md) | 한 발생이 여러 가상 갤러리에 나타나고 파일 복제 없음 | 계획 |
| M2-02 | M2 | [구현 설계 6장](../windows-implementation-v0.1.md) | 관계 추가·제거 후 갤러리와 내보내기 일치 | 계획 |
| M2-03 | M2 | [구현 설계 5·6장](../windows-implementation-v0.1.md), [M2 묶음·알림 설계안](../ux/m2-similar-groups-repeat-alert-v0.1.md) 3·5.1·8장 | 2026-12-04: PR #32 지문 계산 뒤 유사 묶음 저장·백필·사용자 편집 보존·세션 갤러리 접기/펼치기 첫 구현. 합성 `--self-test-store`에서 유사/동일 원본, 경계, 대표 변경·분할·해제의 재계산 보존, `--self-test-ui`에서 묶음 펼침 렌더 확인. Debug 빌드 경고·오류 0. S9 실제 세션 판정과 임계값 최종값은 사람 측정 대기 | 부분 구현 |
| M2-04 | M2 | [구현 설계 4장](../windows-implementation-v0.1.md), [M2 묶음·알림 설계안](../ux/m2-similar-groups-repeat-alert-v0.1.md) 4·5.2장 | 2026-12-04: 같은 유사 묶음의 n회 도달 판정, 앱 안 배너·작업 표시줄 깜빡임, 계속/일시정지·세션 다시 묻지 않기·설정 첫 구현. 합성 `--self-test-store`에서 n−1/n회, 구간당 1회·다음 구간·끄기·세션 억제 판정 확인. Debug 빌드 경고·오류 0. 실제 세션의 배너 확인(R8), 일시정지/재시작 UI 현장 검증과 n 최종값은 남음 | 부분 구현 |
| M3-01 | M3 | [구현 설계 9장](../windows-implementation-v0.1.md) | 순서·길이·비율·자막·효과가 반영된 MP4 재생, 정지 장면 출처 안내 | 계획 |
| M3-02 | M3 | [정제 설계안](../ux/image-refine-commands-v0.1.md) 3.3·4–6장, [구현 설계 6장·7.2·9장](../windows-implementation-v0.1.md), `Data/RefineStore.cs`, `RefinePanel.xaml.cs` | 2026-12-04 첫 구현 후보: 세션·선택 장면·콘텐츠 입력의 정제 패널, 읽기 전용 미리보기, 확정 시 새 콘텐츠·기록 원자 저장, 기록·재실행·삭제 연동. 합성 `--self-test-refine`의 C1–C6·7.2 결과 `success: true`, `--self-test-ui` 정제 패널 렌더. 실제 세션 조작과 성능·기본 수치 검증 전 | 부분 구현 |
| M3-03 | M3 | [정제 설계안](../ux/image-refine-commands-v0.1.md) 3.1절, [구현 설계 6장](../windows-implementation-v0.1.md), `Data/RefineStore.cs` | 2026-12-04 합성 `--self-test-refine` P1–P3: 사용자 지정 대표·입력 밖 대표, 유휴 연속·마지막 장 값, 앱 전환과 공백 구간 확인. 실제 세션의 묶음·공백 자료는 미검증 | 부분 구현 |
| M3-04 | M3 | [정제 설계안](../ux/image-refine-commands-v0.1.md) 3.2절, [구현 설계 6장](../windows-implementation-v0.1.md), `Data/RefineStore.cs` | 2026-12-04 합성 `--self-test-refine` G1–G2: N장·첫/마지막 고정·시간 균등, 키별 콘텐츠·`기타`·최대 묶음 확인. N 10·최소 장수 2·최대 묶음 12와 1,000장/1초 목표는 실제 M3 사용 자료로 재평가 | 부분 구현 |
| M4-01 | M4 | [구현 설계 6.1절](../windows-implementation-v0.1.md), [설계안](../integrations/dev-event-contract-design-2026-12-02.md) 4장 | 장면 1개를 사건 2개·콘텐츠 1개에 연결해도 발생 1건·이미지 1건, 확정 증거 없는 재검증으로 `resolved_verified` 불가, 재개 뒤 항목 유지. 사건 화면 UI는 미설계. 내부 실험 1단계 대상. 2026-12-02 첫 구현 후보: 세션 소유 `dev_events`·덧붙이기 전용 항목 저장(`DevEventStore`). 사용자의 사건 열기·닫기·재개, 상태 전이, 사건 화면은 미구현([구현 설계 6.1.5](../windows-implementation-v0.1.md)) | 부분 구현 |
| M4-02 | M4 | [구현 설계 6.1.1·6.1.3](../windows-implementation-v0.1.md) | 에이전트 쓰기의 `user_confirmed` 거부, 사실·가설·작성자 구분 표시. 내부 실험 1단계 대상. 2026-12-02 합성 `--self-test-store`에서 에이전트의 `user_confirmed` 쓰기 거부 확인. 사실·가설·작성자 구분 표시 UI는 미구현 | 부분 구현 |
| M4-03 | M4 | [설계안](../integrations/dev-event-contract-design-2026-12-02.md) 3.1·3.2장, [구현 설계 6.1.2](../windows-implementation-v0.1.md), [입력 판정](../../src/DevMemoir.App/DevEventInputGate.cs), [파이프 자체 점검](../../src/DevMemoir.App/DevEventPipeSelfTest.cs) | 앱 종료 시 `devmemoir-event` 실패 코드·DB 변화 0건·대기열 파일 0건, 일시정지 중 거부·`event_input_paused` 공백 1건, 명령줄·출력 전문 미저장, 읽기 명령 없음. 내부 실험 1단계 대상. 2026-12-02 `DevMemoir.EventCli`·`DevEventPipeServer`(현재 사용자 전용 파이프) 구현, 앱 종료 때 CLI 종료 3. 합성 `--self-test-store`에서 일시정지 입력 2회 거부·사건 0건·공백 1건 확인. 합성 `--self-test-event-pipe`에서 실제 파이프와 앱 명령 처리기로 정상 입력 1회, 일시정지 거부 2회·사건 수 유지·공백 1건 확인(종료 0). 실제 개발 세션은 미검증 | 부분 구현 |
| M4-04 | M4 | [설계안](../integrations/dev-event-contract-design-2026-12-02.md) 4장 | 규칙·에이전트 링크의 `suggested` 표시와 사용자 확정, 사건 기간의 공백·일시정지·삭제 증거 표시(`capture_gaps` 끝 시각 없음 — 구현 설계 6.1.2). 내부 실험 1단계 대상. 2026-12-02 에이전트 링크 `suggested`, 자기 결과 링크만 `confirmed` 저장. 사용자 확정·삭제 UI, 시간 창 규칙 링크, 사건 화면의 공백 표시는 미구현 | 부분 구현 |
| M4-05 | M4 | [구현 설계 7.1절](../windows-implementation-v0.1.md) | 7.1.3 `--self-test-store` 합성 점검(장면 삭제·사건 삭제·세션 삭제(D2 함께 삭제)·`missing_payload` 링크 유지·일시정지 거부·앱 종료 시 CLI 실패), 세션 삭제 확인 창 건수. 2026-12-02 합성 `--self-test-store`에 장면 삭제(두 사건 `evidence_missing`)·세션 삭제(소유 사건·결과 삭제, 다른 세션 장면 유지)·`CleanupExpired` 뒤 링크 유지·일시정지 입력 거부/공백 1건 추가, 확인 창 사건 건수 표시. 로그 구간은 미구현이라 그 삭제는 해당 없음 | 부분 구현 |
| M4-06 | M4 | [설계안](../integrations/dev-event-contract-design-2026-12-02.md) 3.2·3.3장, [구현 설계 6.1.2](../windows-implementation-v0.1.md) | 기본 설정에서 로그 구간 0건(D3), 합성 비밀값 가림(`r1`), 제외 문구 구간 폐기와 `evidence_missing` 표시. 내부 실험 2단계에서 가림 누락 수 기록 | 설계됨 |
| M4-07 | M4 | [설계안](../integrations/dev-event-contract-design-2026-12-02.md) 4장 규칙 4·5, [구현 설계 6.1.2](../windows-implementation-v0.1.md) | 다섯 조건이 같을 때만 비교 표시, `devmemoir_self`와 `target_app` 분리. 내부 실험 2단계 대상 | 계획 |
| M4-08 | M4 | [구현 설계 8장](../windows-implementation-v0.1.md#8-용량과-보관), `Data/CleanupCandidates.cs`, `MainWindow` 설정·타임라인 | 기본 90일·사용자 조정 기준으로 종료된 무관계 세션 조회, 표시만으로 삭제 0건, `T` 초과 시 타임라인·설정 안내, 확인 뒤 선택 세션을 기존 `DeleteSession`으로 삭제. 2026-12-03 합성 `--self-test-store`에서 관계 제외·기준 변경·조회 무삭제·공유 원본 보존·소유 사건 삭제를 검증. 실제 장기 사용 자료와 수동 UI·용량 경고 경로 검증 및 90일 재평가 필요 | 부분 구현 |
| M4-09 | M4 | [정제 설계안](../ux/image-refine-commands-v0.1.md) 3.2절·7장 Q6, [구현 설계 7.1.4](../windows-implementation-v0.1.md) | 설계안 8.2 G3 합성 자체 점검: 확정 링크만 역할 순서, 캡션 초안 `[역할]`·`가설:`·`에이전트:`, 제안 링크 값 켜면 `(미확정)`, 사건·링크 상태 변화 0건. M4-01·M4-04 구현 뒤 착수. 코드 없음 | 설계됨 |

## 증거 기록 규칙

2026-12-01 [사용성 점검](../reviews/usability-2026-12-01.md)은 M1-01·M1-05·M1-06과 M0-G01의 합성 UI·저장·실패 경로 증거를 구분해 기록한다. 빈 상태 안내는 합성 UI에서 확인했지만 WGC 자체 점검은 실패했으며, 실제 개발 세션과 편집기 사용은 아직 검증하지 않았다. 위 상태를 `검증됨`으로 올리지 않는다.

- 구현이 생기면 각 행에 코드 경로와 검증 기록 경로·날짜를 추가한다. 임의의 성공 표시를 하지 않는다.
- 수동 사용자 검증에는 사용한 앱 버전, Windows 버전, 세션 길이, 기대·실제 결과를 남긴다. 민감한 원본 화면을 추적표에 첨부하지 않는다.
- 기술 게이트가 실패하면 대체 경로와 사용자 영향까지 기록하고 제품 명세의 범위를 갱신한다.
- M2 이후 요구사항은 각 단계에 들어가기 전에 ID와 수용 조건을 제품 명세에 추가한다.
