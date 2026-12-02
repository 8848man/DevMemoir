# 개발 사건 기록 계약 설계안 · 2026-12-02

상태: 계약 설계안 · D1~D4는 2026-12-02 사람 결정 반영, D5 미정 · 작성: Claude(Orca 워커, 볼트 과제 디스패치) · 기준 커밋 `26beda5`

2026-12-02 결정: D1=M4 자체 사용 알파 편입, D2=세션 소유 사건 함께 삭제, D3=로그 구간 기본 끔, D4=실행 중인 앱의 로컬 명명 파이프로 전달하는 CLI. 이 문서의 아래 과거형 제안 문구와 8장의 대안 표는 결정 전 설계 이력을 보존한다. 구현·검증 현황은 [구현 기록](../implementation-status-2026-11-28.md)을 따른다.

여기서 **개발 사건**은 "문제 발견 → 조사 → 수정 시도 → 재검증"처럼 나중에 다시 찾을 단위를 말한다. 이 문서는 개발 사건을 기록할 때 필요한 네 가지를 제안한다. ① 최소 데이터 계약 ② 이벤트 입력원 ③ 증거 연결 규칙 ④ 삭제 전파 규칙이다. 이 문서는 **제안**이다. 제품 명세의 확정 결정과 요구사항 ID를 바꾸지 않고, 코드도 바꾸지 않는다. **이 기능을 제품에 넣을지와 목표 마일스톤은 아직 정하지 않았다.** 그 결정은 따로 남은 사람 결정이다(8장 D1). 그래서 이 계약은 먼저 **내부 개발용 실험**에 쓸 수 있는 형태로 적는다.

## 0. 배경과 바꾸지 않는 것

- 출처: 볼트 기록 「DevMemoir 개발 기록 자동화 개선안 검토」(Codex, 2026-12-01, 검토 의견)의 남은 과제 "개발 사건의 최소 데이터 계약, 이벤트 입력원, 증거 연결 및 삭제 전파 규칙을 설계한다". 볼트 기록은 이 저장소의 제품 결정이 아니다. 같은 기록에 남은 나머지 과제는 이 문서의 범위가 아니다. 편입 여부·마일스톤, 실제 세션 측정, AI 열람 범위·외부 전송 허용이다. 8장에서는 연결만 적는다.
- 그 검토의 핵심 비평: 캡처·로그·지표를 따로따로 쌓으면 사용자가 맥락을 직접 복원해야 한다. 장면·로그·지표는 사건 아래 참조로 연결해야 한다. 에이전트의 해석은 관측 사실과 섞지 않는다.

| 바꾸지 않는 확정 결정 | 출처 |
|---|---|
| 같은 화면도 발생 시각마다 기록하고, 완전히 같은 픽셀 데이터만 공유한다. 발생 레코드는 합치지 않는다 | M1-03 |
| 수동 제외·일시정지·삭제. 세션 삭제 시 관계와 전용 원본은 지우고 공유 원본은 보존한다 | M1-04 |
| 미발행 원본은 수동 삭제 전까지 자동 삭제하지 않는다. 발행 1개월과 삭제 시작 용량 조건이 맞을 때만 자동 정리한다 | M1-07, M1-10, 명세 6장 |
| 로컬 저장 기본, AI API 전송 기본 Off, 앱에 원격 전송 경로 없음 | M1-08 |
| 입력 문자열·키 값·클립보드·파일 전문·URL·네트워크 응답을 수집하지 않는다 | AGENTS.md 4장, 구현 설계 7장 |
| Orca 내부 신호를 읽는 기능은 MVP 요구사항이 아니다 | 명세 1장 |
| `devmemoir-dev`는 명세·추적 상태 조회용 읽기 전용 서버 제안이다. 제품 데이터 접근은 별도 이름·프로세스·권한으로 둔다 | [MCP 연동 설계](mcp-design-v0.1.md) 3·4장 |
| 로드맵의 AI 기능(로컬 AI·선택적 AI API)은 M6 이후다 | 명세 3장 |

## 1. 현재 코드 상태(판단 근거)

- 발생 기록: `captures(id, session_id, captured_at, trigger, app_name, window_title, payload_hash, caption, selected_order, status)`. 이미지는 `payloads(hash, …)`를 공유한다(`Data/AppStore.cs`).
- 기록 공백: `capture_gaps(id, session_id, at, reason)`. 현재 이유는 `capture_busy: <trigger>`(겹친 후보, `MainWindow.xaml.cs`), 캡처 실패, 접근 철회 등이다. 공백에는 **시작 시각만 있고 끝 시각은 없다.** 구현 설계 6장의 `CaptureGap(started_at_utc, ended_at_utc)`과 다르다.
- 삭제: `DeleteCapture`는 발생을 지우고, 참조가 0이 된 payload를 지운다. `DeleteSession`은 한 트랜잭션에서 세션의 `captures`·`capture_gaps`·`sessions`를 지우고, 다른 발생이 참조하지 않는 payload만 지운다. `content_captures`·`project_captures`·`publication_captures`는 `ON DELETE CASCADE`로 함께 빠진다.
- 자동 정리: `CleanupExpired`는 발생 행을 남긴다. `payload_hash=NULL`, `status='missing_payload'`로 바꾸고 파일만 지운다.
- 사건·로그·지표·빌드/테스트 결과를 담는 표는 **없다.** 앱에 원격 전송 경로도 없다.

## 2. 최소 데이터 계약(제안)

### 2.1 원칙

1. **사건은 참조의 묶음이다.** 원본(발생 기록·공백)을 복사하거나 합치지 않는다. 사건이 원본을 소유하지도 않는다.
2. **소유자는 하나다.** 모든 레코드에는 소유자가 정확히 하나 있다. 삭제는 소유한 것만 지우고, 소유하지 않은 것은 링크만 끊는다(5장).
3. **사실과 해석을 칸으로 나눈다.** 모든 기록 항목에 `assertion`(관측 사실 / 사용자 확정 / 가설)과 `author`(사용자 / 에이전트 / 규칙)를 둔다. AI 문장은 절대 관측 사실 칸에 들어가지 않는다.
4. **AI 없이도 완결된다.** 사건·증거·조치·재검증은 사람이나 규칙만으로 기록할 수 있어야 한다. AI 요약은 나중에 덧붙이는 파생물이다.
5. **기록의 한계도 기록이다.** 공백·제외·일시정지·삭제·분석 실패 때문에 증거가 비어 있으면, 그 사실을 사건에서 볼 수 있어야 한다.

### 2.2 표 구성

```sql
-- 사건: 다시 찾을 이야기 단위
dev_events(
  id TEXT PRIMARY KEY,              -- GUID 32자, 세션 id와 같은 형식
  session_id TEXT NULL REFERENCES sessions(id),  -- 시작된 세션(소유 세션). 세션 밖 사건은 NULL
  title TEXT NOT NULL,              -- 사용자 또는 에이전트가 쓴 짧은 제목(민감할 수 있음)
  kind TEXT NOT NULL,               -- problem | performance | change | other
  state TEXT NOT NULL,              -- open | resolved_verified | resolved_unverified | abandoned
  opened_at TEXT NOT NULL, closed_at TEXT NULL,  -- UTC ISO 8601("O")
  opened_by TEXT NOT NULL           -- user | agent:<도구 이름> | rule:<규칙 이름>
)

-- 사건 타임라인: 덧붙이기만 하는 항목(수정은 새 항목으로)
dev_event_entries(
  id INTEGER PRIMARY KEY, event_id TEXT NOT NULL REFERENCES dev_events(id) ON DELETE CASCADE,
  at TEXT NOT NULL,
  entry_type TEXT NOT NULL,   -- observation | hypothesis | attempt | action | verification | note | evidence_missing
  assertion TEXT NOT NULL,    -- observed | user_confirmed | hypothesis
  author TEXT NOT NULL,       -- user | agent:<도구> | rule:<규칙>
  body TEXT NOT NULL,         -- 짧은 글. 비밀값 가림 규칙 적용(3.3)
  outcome TEXT NULL,          -- attempt·verification에만: pass | fail | inconclusive
  supersedes INTEGER NULL     -- 고쳐 쓴 이전 항목
)

-- 증거 연결: 소유하지 않는 참조
dev_event_evidence(
  event_id TEXT NOT NULL REFERENCES dev_events(id) ON DELETE CASCADE,
  evidence_kind TEXT NOT NULL,  -- capture | capture_gap | log_excerpt | metric | run_result | vcs_ref
  evidence_id TEXT NOT NULL,    -- 해당 표의 id. vcs_ref는 커밋 해시 문자열
  role TEXT NOT NULL,           -- before | after | error | repro | attempt | verification | context
  entry_id INTEGER NULL,        -- 이 증거를 근거로 든 타임라인 항목
  linked_by TEXT NOT NULL,      -- user | agent:<도구> | rule:<규칙>
  link_state TEXT NOT NULL,     -- suggested | confirmed
  linked_at TEXT NOT NULL,
  PRIMARY KEY(event_id, evidence_kind, evidence_id, role)
)

-- 로그 구간: 필요한 구간만, 가린 뒤 저장
log_excerpts(
  id INTEGER PRIMARY KEY, owner_event_id TEXT NULL, owner_session_id TEXT NULL,
  source_label TEXT NOT NULL,     -- 사용자가 정한 이름(예: "앱 디버그 출력"). 파일 경로를 저장하지 않음
  window_start TEXT NOT NULL, window_end TEXT NOT NULL,
  text TEXT NOT NULL,             -- 가림 적용 후 본문. 줄·바이트 상한
  redaction_version TEXT NOT NULL, line_count INTEGER NOT NULL, bytes INTEGER NOT NULL
)

-- 지표: 무엇을 어떤 조건에서 쟀는지와 함께
metric_samples(
  id INTEGER PRIMARY KEY, owner_event_id TEXT NULL, owner_session_id TEXT NULL,
  subject TEXT NOT NULL,          -- devmemoir_self | target_app
  name TEXT NOT NULL, value REAL NOT NULL, unit TEXT NOT NULL,
  window_start TEXT NOT NULL, window_end TEXT NOT NULL,  -- 측정 구간
  method TEXT NOT NULL,           -- 측정 방법 이름(예: "typeperf cpu 1s 평균")
  environment TEXT NOT NULL       -- 환경 이름(예: "노트북-전원연결-Release")
)

-- 빌드·테스트 결과
run_results(
  id INTEGER PRIMARY KEY, owner_event_id TEXT NULL, owner_session_id TEXT NULL,
  kind TEXT NOT NULL,             -- build | test | run
  label TEXT NOT NULL,            -- 사용자가 정한 이름. 원 명령줄·인자는 저장하지 않음
  started_at TEXT NOT NULL, ended_at TEXT NOT NULL,
  outcome TEXT NOT NULL,          -- pass | fail | error | cancelled
  passed INTEGER NULL, failed INTEGER NULL, skipped INTEGER NULL,
  vcs_ref TEXT NULL               -- 커밋 해시(선택). 브랜치 이름·원격 URL은 저장하지 않음
)
```

- `log_excerpts`·`metric_samples`·`run_results`는 사건 **또는** 세션 중 정확히 하나가 소유한다(`owner_event_id`와 `owner_session_id` 중 하나만 값이 있음). 사건 없이 들어온 결과는 세션이 소유한다. 나중에 사건에 연결해도 소유자는 바뀌지 않고 링크만 생긴다.
- `capture`·`capture_gap`는 지금처럼 세션이 소유한다. 사건은 `dev_event_evidence`로 가리키기만 한다.
- `vcs_ref`는 해시 문자열만 기록한다. 저장소를 스캔하거나 Git을 읽지 않는다(3장 E).
- AI 요약을 도입하면 `dev_event_summaries(id, event_id, created_at, model_label, body, source_refs)`를 추가한다. `source_refs`에는 요약이 읽은 증거·항목 id 목록을 넣는다. AI 단계가 오기 전에는 이 표를 만들지 않는다.

### 2.3 상태 전이

```text
open ──(verification: pass, 근거 증거 1개 이상 confirmed)──► resolved_verified
open ──(사용자가 해결로 표시, 재검증 증거 없음)──────────► resolved_unverified
open ──(사용자가 중단)────────────────────────────────────► abandoned
resolved_* ──(같은 문제 재발: 사용자 또는 규칙)──────────► open   (기존 항목 유지)
```

- `resolved_verified`가 되려면 `entry_type=verification`, `outcome=pass` 항목이 있어야 한다. 그 항목에는 `role=verification`, `link_state=confirmed`인 증거(`run_result`·`metric`·`capture`)가 하나 이상 연결돼야 한다.
- 에이전트(`author=agent:*`)는 `hypothesis`·`attempt`·`action`·`note`를 남길 수 있다. `assertion=user_confirmed`는 쓸 수 없다. 에이전트가 직접 실행한 테스트의 `run_result`는 관측 사실(`observed`)로 남길 수 있다. 그것이 "문제를 고쳤다"는 결론은 사용자 확인 뒤에만 `user_confirmed`가 된다.

### 2.4 예시(합성 데이터)

```json
{
  "id": "6f1c0d2a9b7e4c11a0d5e3f2b8c9d001",
  "sessionId": "3b2a1c0d9e8f47a6b5c4d3e2f1a0b9c8",
  "title": "갤러리 스크롤 중 썸네일 깜박임",
  "kind": "problem",
  "state": "resolved_verified",
  "openedAt": "2026-12-02T03:10:04.0000000+00:00",
  "closedAt": "2026-12-02T03:52:40.0000000+00:00",
  "entries": [
    { "type": "observation", "assertion": "observed", "author": "user", "body": "100장 넘는 세션에서 스크롤하면 썸네일이 깜박임" },
    { "type": "hypothesis", "assertion": "hypothesis", "author": "agent:claude-code", "body": "페이지 경계에서 썸네일 캐시가 비워질 가능성" },
    { "type": "attempt", "assertion": "observed", "author": "agent:claude-code", "outcome": "fail", "body": "캐시 크기 증가 — 깜박임 유지" },
    { "type": "action", "assertion": "observed", "author": "agent:claude-code", "body": "페이지 교체 시 기존 항목 재사용" },
    { "type": "verification", "assertion": "user_confirmed", "author": "user", "outcome": "pass", "body": "같은 세션에서 깜박임 없음" }
  ],
  "evidence": [
    { "kind": "capture", "id": "812", "role": "before", "linkState": "confirmed" },
    { "kind": "capture_gap", "id": "44", "role": "context", "linkState": "suggested" },
    { "kind": "run_result", "id": "17", "role": "verification", "linkState": "confirmed" },
    { "kind": "capture", "id": "851", "role": "after", "linkState": "confirmed" }
  ]
}
```

이 형식은 화면 표시와 실험용 내보내기의 예시다. `capture-bundle`이나 `session-index`에 사건을 넣는 것은 제안하지 않는다(5.4).

## 3. 이벤트 입력원(제안)

### 3.1 입력원 목록

| 입력원 | 들어오는 것 | 저장하는 것 | 저장하지 않는 것 | 제안 시점 |
|---|---|---|---|---|
| A. 사용자(앱 UI) | 사건 시작·종료, 장면을 사건에 연결, 관찰·검증 메모 | `dev_events`, 항목, `confirmed` 링크 | — | 실험 1단계 |
| B. 에이전트 기록 인터페이스 | 사건 시작, 가설·시도·조치, 자기가 실행한 결과 보고 | 항목(`author=agent:*`), `run_results`, `suggested` 링크 | 화면 이미지 읽기, 다른 사건 조회 | 실험 1단계 |
| C. 빌드·테스트 결과 | 종료 코드·소요 시간·통과/실패 수 | `run_results` | 표준 출력 전문, 명령줄 인자, 환경 변수 | 실험 1단계 |
| D. 기존 캡처 흐름 | 이미 있는 `captures`·`capture_gaps` | 새 수집 없음. 시간 창으로 `suggested` 링크만 만듦 | 새 캡처 트리거 | 실험 1단계 |
| E. 변경 식별자 | B·C가 함께 보고한 커밋 해시 | `run_results.vcs_ref` 또는 `vcs_ref` 링크 | 브랜치 이름, 원격 URL, diff, 저장소 스캔 | 실험 1단계 |
| F. 로그 구간 | 실패한 C 직후, 또는 사용자가 지정한 시간 창의 로그 끝부분 | 가림을 거친 `log_excerpts` | 전체 로그, 파일 경로 | 실험 2단계(기본 끔, D3) |
| G. 지표 | 같은 방법·환경으로 잰 수치 | `metric_samples` | 원시 추적 파일 | 실험 2단계 |

- 이 목록 밖은 수집하지 않는다. 키 입력·클립보드·브라우저 URL·IDE 내부 상태·Orca 워크트리/에이전트 신호·네트워크 응답이 그렇다.
- **B는 `devmemoir-dev`와 다른 인터페이스다.** `devmemoir-dev`는 문서를 읽기만 하는 제안이다. B는 제품 기록에 **쓰는** 쪽이다. 그래서 별도 이름·프로세스·허용으로 둔다([MCP 연동 설계](mcp-design-v0.1.md) 4장과 같은 원칙). B의 첫 형태가 로컬 CLI인지, 로컬 MCP 쓰기 도구인지는 D4에서 정한다. 어느 쪽이든 B에는 사건 열기, 항목 추가, 결과 보고, 링크 제안만 둔다. 이미지·로그·다른 사건을 **읽는** 도구는 넣지 않는다. 그 범위는 AI 열람 범위 결정(D5)에서 정한다.
- B와 C의 쓰기는 앱이 실행 중이고 세션이 `Recording`(제외 창 때문에 `Suppressed`인 경우 포함)일 때만 받는다(3.2). 앱이 꺼져 있으면 B는 거부를 받고, 에이전트는 기록하지 못했다는 사실을 자기 쪽에 남긴다. 앱 밖의 대기열에 쌓아 두지 않는다.

### 3.2 일시정지·제외의 확장

| 상태 | A 사용자 | B·C·E | D 링크 제안 | F 로그 | G 지표 |
|---|---|---|---|---|---|
| Recording | 허용 | 허용 | 허용 | 허용(켠 경우) | 허용 |
| Paused·Stopped | 허용(메모만) | 거부, 세션이 있으면 `capture_gaps`에 `event_input_paused` 1건(같은 일시정지 동안 1회) | 해당 없음 | 수집 안 함 | 수집 안 함 |
| Suppressed(제외 창이 전경) | 허용 | 허용(결과 수치만) | 제외 구간의 공백만 연결 | 수집 안 함 | 허용 |

- 수동 제외 규칙(창 제목의 대소문자 무시 부분 일치)을 **로그 구간 본문에도** 적용한다. 본문에 제외 문구가 있으면 그 구간 전체를 버린다. 대신 `evidence_missing` 항목(`body="제외 규칙으로 로그 구간 폐기"`)을 남긴다. 어느 문구에 걸렸는지는 적지 않는다.
- 제외 규칙은 지금처럼 **앞으로만** 적용한다. 이미 저장된 로그 구간을 거슬러 지우지 않는다. 대신 규칙을 추가할 때 "이미 저장된 로그 구간 중 이 문구를 포함한 n건 삭제" 선택을 함께 보여 준다(5장 규칙 8).

### 3.3 가림(redaction)

로그 구간·항목 `body`·`run_results.label`에 저장 직전 같은 가림 규칙을 적용한다. 첫 규칙 묶음(`redaction_version=r1`)은 다음과 같이 제안한다.

- 키·토큰처럼 보이는 문자열을 가린다. `key=`·`token=`·`secret=`·`password=` 뒤의 값, `Bearer` 뒤 값, 길이 32 이상의 base64/hex 연속 문자열이 대상이다.
- 이메일 주소, `C:\Users\<이름>` 형태의 사용자 폴더 이름을 가린다.
- 로그 구간은 최대 200줄·16 KiB로 자른다. 처음이 아닌 **끝부분**을 남긴다.

가림은 완전하지 않다. 그래서 F는 기본 끔(D3)으로 두고, 켤 때 "가림은 완전하지 않음"을 보여 준다. 가림 규칙 묶음을 바꾸면 `redaction_version`을 올린다. 이미 저장된 구간은 다시 처리하지 않는다.

## 4. 증거 연결 규칙(제안)

1. **링크만 만든다.** 사건에 증거를 연결해도 발생 기록·공백·이미지를 복사하거나 합치지 않는다. 한 발생은 여러 사건, 여러 콘텐츠에 동시에 연결될 수 있다.
2. **규칙 링크는 제안이다.** 시간 창 규칙(D)이 만든 링크는 `link_state=suggested`다. 사건 화면에 흐리게 보이고, 사용자가 확정하거나 지운다. 첫 규칙 제안: 사건 시작 시각 ±2분의 발생과 공백, `error` 역할 결과 전후 ±1분의 발생. 이 값은 실험에서 조정한다.
3. **에이전트 링크도 제안이다.** B가 만든 링크는 `suggested`다. 예외로, B가 직접 보고한 `run_result`의 자기 링크는 `confirmed`다(자기가 실행한 결과의 관측 사실이라서).
4. **역할을 붙인다.** `before`/`after`는 같은 화면이나 같은 지표의 전후 비교에만 쓴다. 전후 지표 비교는 `subject`·`name`·`unit`·`method`·`environment`가 모두 같을 때만 화면에 "비교 가능"으로 보인다. 하나라도 다르면 수치를 나란히 보여 주되 비교 표시는 하지 않는다.
5. **DevMemoir 자체 부하와 대상 앱 성능을 섞지 않는다.** `subject=devmemoir_self` 지표(캡처 지연·CPU·메모리)는 M0-G02 측정에도 쓸 수 있다. `target_app` 지표와는 같은 비교 묶음에 넣지 않는다.
6. **빈 증거를 드러낸다.** 사건 화면은 사건 기간(`opened_at`~`closed_at` 또는 지금)과 겹치는 `capture_gaps`를 계산해 보여 준다. 저장된 링크가 아니라 조회 때 계산한다. 공백에 끝 시각이 없는 현재 구조에서는 "그 시각에 공백 1건"으로 표시한다. 일시정지 구간과 삭제된 증거(5장 규칙 2)도 같은 줄에 표시한다.
7. **결론의 근거를 추적한다.** `verification` 항목은 `entry_id`로 근거 증거를 가리킨다. 근거가 모두 삭제되면 그 항목은 남기되 "근거 삭제됨"을 표시한다. 사건 상태는 바꾸지 않는다.
8. **콘텐츠와의 관계.** 사건에 연결된 장면은 지금의 `content_captures`로 콘텐츠에 넣는다. 사건 자체를 콘텐츠로 내보내는 기능은 이 계약에 넣지 않는다.

## 5. 삭제 전파 규칙(제안)

### 5.1 소유·참조 표

| 레코드 | 소유자 | 참조하는 곳 |
|---|---|---|
| `captures`, `capture_gaps` | 세션 | 콘텐츠·프로젝트·발행·**사건 증거 링크** |
| `payloads` | 참조 카운트(발생들) | 발생 |
| `dev_events` | 세션(`session_id`) 또는 없음 | — |
| `dev_event_entries` | 사건 | 증거 링크의 `entry_id` |
| `log_excerpts`·`metric_samples`·`run_results` | 사건 또는 세션(하나만) | 사건 증거 링크 |
| `dev_event_summaries`(AI 단계) | 사건 | — |

### 5.2 규칙

1. **사용자가 장면을 삭제**하면(`DeleteCapture`) 그 장면을 가리키는 `dev_event_evidence` 행을 같은 트랜잭션에서 지운다. 사건 타임라인에는 `entry_type=evidence_missing`, `body="연결된 장면이 삭제됨(역할: before)"` 같은 항목 하나를 남긴다. 발생 id·창 제목·앱 이름·캡처 시각은 남기지 않는다. 장면이 지워졌다는 사실과 역할만 남는다.
2. **자동 용량 정리로 이미지가 지워지면**(`CleanupExpired`, `missing_payload`) 발생 행이 남으므로 링크도 남는다. 사건 화면에는 "이미지 정리됨"으로 표시한다. M1-11에서 발행 참조를 유지하는 방식과 같다.
3. **사건을 삭제**하면 그 사건이 소유한 항목·로그 구간·지표·결과·요약·링크를 지운다. 장면·공백·이미지는 **지우지 않는다**(세션 소유).
4. **세션을 삭제**하면(`DeleteSession`) 지금의 동작에 다음을 더한다.
   - 그 세션이 소유한 `log_excerpts`·`metric_samples`·`run_results`를 지운다.
   - 다른 사건이 이 세션의 장면·공백·결과를 가리키던 링크를 지우고, 규칙 1처럼 `evidence_missing` 항목을 남긴다.
   - **이 세션이 소유한 사건**(`dev_events.session_id`)의 처리는 사람이 정한다(D2). 추천은 **함께 삭제**다. 이유: 세션을 지운 사용자는 그 시간의 기록이 사라지기를 기대할 것이다. 사건 제목·메모에는 화면 내용을 묘사한 글이 들어 있을 수 있다. 확인 대화상자에는 "사건 n건과 로그 구간 m건도 함께 삭제됩니다"를 보여 준다.
5. **세션 밖 사건**(`session_id=NULL`)은 세션 삭제의 영향을 받지 않는다. 링크만 끊긴다(규칙 4).
6. **AI 요약의 근거가 지워지면 요약도 지운다**(AI 단계). `source_refs`에 든 증거·항목이 하나라도 삭제되면 그 요약을 삭제하고, "근거 삭제로 요약 제거됨" 항목을 남긴다. 요약 본문에 지워진 증거의 내용이 남아 있을 수 있어서다. 남은 근거로 다시 요약할지는 사용자가 고른다. 자동 재요약은 하지 않는다.
7. **자동 용량 정리는 사건 기록을 지우지 않는다.** 로그 구간·지표·결과는 용량 계산에 포함한다. 그래도 미발행 원본과 같이 수동 삭제 전까지 보존한다(M1-10과 같은 원칙). 사건 기록이 많아 `H`에 닿는 경우는 실험 측정으로 판단한다.
8. **제외 규칙을 소급 적용하지 않는다.** 대신 새 규칙을 저장할 때 이미 저장된 로그 구간·항목 본문 중 일치하는 건수를 보여 주고, 선택하면 삭제한다(3.2). 지운 것은 규칙 1처럼 `evidence_missing`으로 남긴다.
9. **밖으로 나간 사본은 추적하지 않는다.** 내보낸 파일·에이전트가 자기 쪽에 남긴 기록은 앱 저장소 밖에 있다. 삭제 화면은 지금처럼 그 사실을 알린다.
10. **파일 시스템 순서**: 지금처럼 DB 트랜잭션에서 행과 링크를 먼저 지우고, 참조가 0인 이미지 파일은 커밋 뒤에 지운다. 로그 구간·지표·결과는 DB 안에만 있으므로 트랜잭션 하나로 끝난다.

### 5.3 삭제 전파 자체 점검(구현 시)

구현할 때 `--self-test-store`에 합성 자료로 다음을 추가한다.

- 장면 하나를 두 사건과 한 콘텐츠에 연결하고 장면을 지운다. 링크 0건, 두 사건의 `evidence_missing` 각 1건, 콘텐츠 관계 0건, 사건 2건이 그대로 남았는지 확인한다.
- 세션 S1이 소유한 사건 E1이 S2의 장면을 가리킨다. S1을 지우면 E1과 E1 소유 로그 구간이 지워지고 S2 장면은 남는다. S2를 지우면 E1이 남고 링크만 끊긴다.
- `CleanupExpired` 뒤 `missing_payload` 장면의 사건 링크가 유지되는지 확인한다.
- 일시정지 중 B 쓰기가 거부되고 `event_input_paused` 공백이 1건만 생기는지 확인한다.

### 5.4 다른 계약과의 관계

- [`capture-bundle` 계약](capture-bundle-contract-v0.1.md)·[`session-index` 설계안](session-index-design-2026-12-01.md)에는 사건 데이터를 넣지 않는다. 사건 제목·메모·로그는 장면보다 더 민감할 수 있다. 외부 도구로 내보낼지는 D5와 함께 따로 정한다.
- 이 계약은 M2의 유사 이미지 묶음(`SimilarityGroup`)과 독립적이다. 묶음은 장면끼리의 관계이고, 사건은 장면을 이야기 단위로 가리키는 링크다.

## 6. 처리 순서와 부하(제안)

- 사실과 원본(A–E)은 받는 즉시 로컬에 저장한다. 모든 쓰기는 UI 스레드 밖에서 하고, 캡처 저장과 같은 DB 연결 규칙(WAL·`synchronous=FULL`)을 따른다.
- 규칙 링크(D)는 사건을 열거나 닫을 때, 그리고 `run_result`를 받을 때만 계산한다. 화면 변화마다 계산하지 않는다.
- AI 요약을 도입하면(M6 이후·D5) 사건이 닫힐 때나 세션이 끝날 때 한 번 만든다. 화면 변화마다 만들지 않는다.

## 7. 첫 실험과 완료 기준(제안)

볼트 검토의 단계 제안대로 먼저 **내부 개발용 실험**으로 시작한다. 제품 요구사항 ID는 만들지 않는다.

1. 1단계: A·B·C·D·E만 구현한다. AI도, 로그 구간·지표도 없다. 실제 30–60분 개발 세션 2회에서 사건 몇 개가 기록됐는지와 놓친 사건(회고로 찾은 것)을 센다. 규칙 링크 중 사용자가 확정한 비율, 사건 기록에 들인 사용자 조작 수, DB 증가량을 잰다. 측정은 M0-G02 실측 세션과 같은 날 같은 조건에서 한다.
2. 2단계: F·G를 켜고 같은 측정을 한 번 더 한다. 가림 누락 사례가 있으면 기록하고, 로그 구간 기본값(D3)을 다시 판단한다.
3. 완료 기준(실험): 5.3 자체 점검을 모두 통과해야 한다. 실제 세션 2회에서 사건별로 "발견 → 시도 → 조치 → 재검증" 흐름을 원본 증거와 함께 다시 열 수 있어야 한다. 원격 전송은 0건이어야 한다.

실제 세션 측정은 사용자가 직접 실행하거나 명시적으로 허용한 범위에서만 한다(AGENTS.md 4장). 이 문서를 쓰면서 측정하거나 실행한 것은 없다.

## 8. 남은 결정(사람 결정 대기)

| ID | 결정 | 안 | 추천 |
|---|---|---|---|
| D1 | 내부 실험을 제품 기능으로 넣을지와 목표 마일스톤 | ① 내부 실험만 하고 결과 뒤 결정 ② M2에 편입 ③ M4 자체 사용 알파에 편입 | ① — M1 실사용 검증과 M0-G01·G02 실측이 아직 남아 있어 MVP 범위를 늘리지 않음. 볼트 검토의 별도 과제와 같은 결정 |
| D2 | 세션 삭제 때 그 세션이 소유한 사건 | ① 함께 삭제 ② 링크만 끊고 사건 보존 ③ 매번 묻기 | ① — 삭제 기대와 민감한 메모 때문. 확인 대화상자에 건수 표시 |
| D3 | 로그 구간(F) 기본값 | ① 기본 끔, 사용자가 출처별로 켬 ② 실패한 결과 직후에만 끝 200줄 자동 ③ 항상 켬 | ① — 가림이 완전하지 않음. 2단계 실험 뒤 ②를 다시 검토 |
| D4 | 에이전트 기록 인터페이스(B)의 첫 형태 | ① 로컬 CLI(`devmemoir-event …`, 앱의 로컬 명명 파이프로 전달) ② 로컬 stdio MCP 쓰기 도구 ③ 볼트 MCP 확장 | ① — 도구 수와 권한이 가장 작음. 실험에서 유용하면 ②로 옮김. ③은 볼트 계약을 복제하지 않는 원칙과 충돌 |
| D5 | AI가 볼 수 있는 화면·로그·지표의 범위와 외부 전송 허용 흐름 | 이 문서에서 정하지 않음 | 볼트 검토의 별도 과제와 [개인정보 정책 선택지](../reviews/privacy-policy-options-2026-11-30.md)의 AI 전송 범위 결정과 함께 정함 |

## 9. 결정 뒤 할 일

- D1에서 제품에 넣기로 하면 [제품 명세](../product-spec-v0.3.md)에 요구사항 ID와 수용 조건을 추가한다. 이 문서의 2·5장을 [구현 설계](../windows-implementation-v0.1.md) 6·7장으로 옮기고 [추적표](../sdd/traceability.md)에 행을 추가한다. 같은 작업에서 [문서 지도](../README.md)도 맞춘다([SDD 작업 절차](../sdd/workflow.md)).
- 구현은 별도 브랜치로 나눈다. 순서: 스키마와 삭제 전파·자체 점검(5.3) → 사용자 입력(A)·링크 제안(D) → 에이전트 인터페이스(B·C·E) → 실험 1단계.
- 1장에서 찾은 차이도 정리한다. `capture_gaps`에는 끝 시각이 없고 설계 문서에는 있다. 사건 기간과 겹치는 공백을 계산할 때 영향을 주므로 구현 설계를 고칠 때 함께 정리한다.
