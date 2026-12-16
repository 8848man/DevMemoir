# DevMemoir Windows 구현 설계 초안 v0.1

상태: 초기 제안과 M1 첫 구현 후보의 차이를 기록 중 · 작성: 2026-11-28 · 대상: 구현 담당자

M1의 목표는 기록부터 콘텐츠 자료 사용까지의 완결된 흐름이다. 아래 표와 모듈 그림은 구현 전 제안이며, 실제 코드의 선택과 검증 결과는 [구현 상태 기록](implementation-status-2026-11-28.md)이 우선한다. 현재 첫 구현은 WPF/.NET 10, 활성 창 폴링·마우스 클릭 훅·유휴 확인, 일회성 Windows Graphics Capture 프레임 풀, SQLite로 구성된다. WinUI 3·WinEvent·Raw Input·유한 캡처 큐는 아직 구현되지 않았다.

## 1. 기술 선택안

| 계층 | 첫 구현 선택 / 이전 제안 | 이유·검증 조건 |
|---|---|---|
| UI | **현재 WPF/.NET 10** / 이전 제안 WinUI 3 | Windows 캡처와 M1 가치 흐름의 첫 구현. 대량 갤러리 스크롤·이미지 메모리 사용 검증 필요 |
| 캡처 | Windows.Graphics.Capture + Win32 창 interop | 창별 프레임을 받을 수 있음. 활성 창 전환 때 재생성·권한·시스템 캡처 표시·보안 화면 동작 시험 필수 |
| 입력 활동 | **현재 활성 창 500ms 폴링 + 마우스 클릭 훅 + 유휴 시간** / 이전 제안 WinEvent·Raw Input | 키 내용·입력 문자열·클립보드는 수집하지 않는다. 누락·오탐 계측 뒤 변경 여부 결정 |
| 메타데이터 | SQLite + Microsoft.Data.Sqlite | 한 기기 로컬 데이터, 트랜잭션, 갤러리·관계 조회. 앱 전용 저장소에 보관 |
| 이미지 | 콘텐츠 주소 기반 파일 저장 + Windows 이미지 인코더 | DB에 큰 바이너리를 넣지 않고 정확히 동일한 픽셀 데이터의 파일을 공유. 포맷·압축 설정은 실측으로 선택 |
| 게시물 작성 | Windows 이미지 클립보드 + 캡션 텍스트 복사 | 장면 하나를 바로 붙여넣는 M1 기본 흐름. 대상 편집기별 이미지 붙여넣기를 검증 |
| 보조 내보내기 | 폴더 + 순번 이미지 + UTF-8 JSON manifest | 자료 백업·다른 편집 도구 연동용. JSON을 게시물에 직접 붙여넣지 않음 |

WinUI 3은 이전 제안이며 실제 코드는 빠른 Windows 검증을 위해 WPF로 시작했다. 향후 macOS 확장에는 UI와 캡처 계층을 더 분리해야 한다.

## 2. 모듈과 의존성

```text
DevMemoir.App (WinUI 화면, 설정, 상태 표시)
  ├─ Application (세션, 캡처 결정, 갤러리, 내보내기, 보관)
  ├─ Domain (Session, Occurrence, Payload, Relation, Bundle, 정책)
  └─ Infrastructure.Windows
       ├─ Capture (Windows.Graphics.Capture)
       ├─ Activity (WinEvent, Raw Input, idle)
       ├─ Persistence (SQLite, 이미지 파일)
       └─ Export (manifest, 이미지 복사)
```

UI는 캡처 프레임을 직접 인코딩하거나 DB에 쓰지 않는다. 캡처 파이프라인은 유한 길이 큐를 쓰고 UI와 별도 스레드에서 처리한다. 큐가 밀리면 후보 프레임을 버릴 수 있지만 **기록 누락 사유와 시간 구간**을 상태 로그에 남긴다. 이미 저장 대상으로 결정된 발생 레코드는 조용히 버리지 않는다.

## 3. M0의 최우선 기술 게이트

1. 사용자에게 기록 범위를 고지하고 활성 창의 `HWND`로 캡처 세션을 만들 수 있는지 확인한다. [Graphics Capture interop](https://learn.microsoft.com/en-us/windows/win32/api/windows.graphics.capture.interop/nn-windows-graphics-capture-interop-igraphicscaptureiteminterop)은 `CreateForWindow`를 제공한다. 이를 자동 전환·지속 기록에 쓰는 제품 경험과 OS 표시 정책은 실험으로 확인한다.
2. 일반 앱, 브라우저, 터미널, 관리자 권한 앱, 최소화/닫힌 창, 화면 잠금, 두 모니터에서 실제 캡처와 실패 신호를 조사한다. 캡처가 금지된 화면을 우회하지 않는다.
3. 수동 제외 앱이 활성화된 때 캡처가 시작되지 않고 이미 열린 캡처 세션도 멈추는지 확인한다. 포함 창을 캡처할 때 다른 창의 픽셀이 섞이지 않는지도 확인한다.
4. 전환·입력 정지·유휴 확인이 한 개발 세션에서 어떤 저장량과 CPU 부하를 만드는지 계측한다. 기록을 끈 상태와 켠 상태에서 같은 작업을 반복하여 마우스 반응 지연과 프레임 누락도 기록한다. 클릭 감지는 현재 UI와 분리한 메시지 스레드의 저수준 훅으로 구현했으며, Raw Input 전환 여부는 M0 계측 후 판단한다.
5. 앱에서 사용자가 지속 기록을 허용한 뒤 앱 재시작·Windows 접근 철회·대상 창 종료 시 동작을 시험한다. 로컬 설정의 허용 의사와 OS의 실제 접근 상태를 별도로 읽는다. OS가 허용하는 동안 불필요한 반복 선택기를 띄우지 않는다.
6. 자동 활성 창 캡처가 실패하면 전체 모니터로 조용히 전환하지 않는다. 기록 중단을 알리고 시스템 선택기로 특정 창을 선택하는 제한적 대체 흐름을 시험한다. 실패한 가정을 구현 코드로 굳히지 않는다.

## 4. 캡처 상태 기계와 이벤트 정책

```text
Stopped → Recording → Paused → Recording → Stopped
                    ↘ Error → Paused/Stopped
Recording + ExcludedForeground → Suppressed → Recording
Recording + QuotaReached → Paused
Recording + AccessRevoked → Paused (OS 접근 재허용 안내)
Recording + RepeatPaused → Paused (M2-04, 사용자 재개만)
```

- 활성 창 변경: [`EVENT_SYSTEM_FOREGROUND`](https://learn.microsoft.com/en-us/windows/win32/winauto/event-constants)을 [`SetWinEventHook`](https://learn.microsoft.com/en-us/windows/win32/winauto/registering-a-hook-function)으로 받는다. 변경한 창이 제외 대상이면 프레임 취득·저장을 멈춘다.
- 클릭·스크롤·입력 활동: [Raw Input](https://learn.microsoft.com/en-us/windows/win32/inputdev/about-raw-input)으로 종류와 마지막 시각만 메모리에서 집계한다. 키 코드, 문자, 마우스 좌표, 클립보드는 저장하지 않는다. 화면 변화 판정 후에만 클릭 후보를 저장한다.
- 유휴 확인: [GetLastInputInfo](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-getlastinputinfo)로 입력 유휴 상태를 판단하고 주기적으로 최신 프레임을 후보로 보낸다. 화면이 같아도 발생 레코드를 만든다. 주기는 M0 계측값으로 결정한다.
- 이벤트가 짧게 몰리면 시간 창으로 묶어 후보를 만든다. 이 경우에도 실제 촬영의 트리거 집합은 레코드에 남긴다. 타이밍 수치는 아직 확정하지 않는다.
- M1에서는 유사 이미지 판정과 n회 반복 알림을 구현하지 않는다. **정확히 같은 픽셀 데이터의 저장 파일 공유**는 M1에 필요하다.
- **반복 알림(M2-04, 2026-12-03 결정, 2026-12-04 첫 구현 후보):** 저장된 발생을 반복 구간 판정기에 넣는다. "같은 화면"은 같은 원본이거나 5장의 유사 묶음 기준을 만족하는 화면이며(D4) 묶음 판정 코드를 그대로 쓴다. 구간은 다른 화면·앱 전환·일시정지·재개·제외·캡처 실패 공백·세션 종료에서 끊긴다. 구간 길이가 n에 닿은 순간 앱 안 배너와 작업 표시줄 깜빡임을 한 번 낸다(D6, 토스트는 M5 설치 방식 뒤). 같은 구간에서는 다시 알리지 않고 세션별 "다시 묻지 않기"를 둔다(D7). 무응답은 계속 기록과 같다. "일시정지"는 기존 `Paused`로 바꾸고 `capture_gaps`에 `repeat_paused`를 남기며, 입력이 돌아와도 자동 재개하지 않는다(D8, M1-09). 구간 카운터와 "다시 묻지 않기"는 메모리에만 두고 재시작 때 0부터 센다. 설정은 `settings` JSON의 `RepeatAlertEnabled`(기본 켜짐)·`RepeatAlertCount`(잠정 10, 범위 3–120)이며(D5), 최종 n은 설계안 5.3 측정 뒤 정한다. 알림은 어떤 발생도 지우거나 합치거나 건너뛰지 않는다.
- 사용자의 지속 기록 선택은 앱 설정에 남긴다. 앱이 다시 열릴 때 이전 상태가 Recording이고 Windows가 허용하면 캡처를 재개한다. 사용자가 Off 또는 Paused로 바꿨다면 그 선택을 유지한다. OS 접근이 거부되면 재허용 안내와 `CaptureGap`을 남기고 기록하지 않는다. 앱은 OS 권한을 자체 설정만으로 보장한다고 표시하지 않는다.

## 5. 캡처 처리 순서

1. 세션 상태, 활성 창의 제외 규칙, 남은 용량을 확인한다. 제외 상태에서는 프레임을 저장하거나 캡처 이미지 해시를 계산하지 않는다.
2. Windows.Graphics.Capture의 최신 프레임에서 유효 콘텐츠 영역을 추출한다. 크기 변경·장치 손실 시 프레임 풀을 재생성한다. 프레임 처리·인코딩은 UI 스레드 밖에서 한다. [공식 캡처 가이드](https://learn.microsoft.com/en-us/windows/apps/develop/media-authoring-processing/screen-capture) 참고.
3. 픽셀 형식·크기·색 공간을 정규화하고 SHA-256을 계산한다. 동일 해시가 있으면 픽셀 동등성을 재확인하고 기존 `ImagePayload`를 참조한다. 같은 장면이어도 모든 캡처 시각에 별도 `CaptureOccurrence`를 만든다.
4. 새 이미지라면 같은 볼륨의 임시 파일에 인코딩하고 디스크 flush 후 콘텐츠 주소 경로로 이동한다. 그 뒤 DB 트랜잭션에서 payload와 occurrence를 함께 기록한다. DB 커밋이 실패하면 최종 경로의 파일이 고아 파일이 될 수 있다. 즉시 정리 가능하면 정리하고, 그렇지 않으면 앱 시작 시 DB 복구 후 고아 파일을 찾아 정리한다.
5. 썸네일은 재생성 가능한 캐시다. 원본 파일·발생 기록이 데이터 원본이다.

픽셀 해시와 압축 파일 해시는 다르다. 동일성은 원본 픽셀 기준으로 정의하고, 압축 포맷 선택이 바뀌어도 발생 기록이 합쳐지지 않도록 한다. M2의 유사도 그룹은 이 동일성 저장 로직과 별개다.

**M2 지문과 유사 묶음(M2-03, 2026-12-03 결정, 2026-12-04 첫 구현 후보):** 새 원본을 저장할 때 이미 메모리에 있는 BGRA 픽셀로 화면 비율을 유지한 회색조 축소 격자(64×36 안팎의 셀 평균 밝기)를 계산해 `payload_fingerprints`에 둔다. 파일을 다시 열지 않으며 지문은 원본에서 다시 만들 수 있는 캐시다. 거리는 셀 밝기 차가 셀 임계값을 넘는 셀의 비율(바뀐 셀 비율, D1)이다. 발생 저장 트랜잭션이 끝난 뒤 별도 트랜잭션에서, 같은 세션·같은 앱·같은 이미지 크기의 직전 열린 묶음의 **첫 발생(기준)** 과 비교해 임계값 이하이면 넣고 아니면 새 묶음을 연다(D2, 드리프트 방지). 같은 원본은 거리 0이다. 다른 앱 발생·일시정지·제외·`capture_gaps`가 묶음을 닫고, 발생이 하나뿐이면 묶음 행을 만들지 않는다. 대표 장면 기본값은 마지막 발생이고 사용자 지정이 우선한다(D3). 묶음 갱신이 실패해도 발생 저장은 성공으로 남고 다음 시작 때 다시 계산한다. M1 자료는 M2 첫 시작 때 백그라운드로 일괄 계산하고 중단되면 이어 한다. 지문은 로컬에만 두고 내보내기·`session-index`·로그에 넣지 않는다. 임계값 수치는 [M2 설계안](ux/m2-similar-groups-repeat-alert-v0.1.md) 5.3 측정 뒤 정하며, 그 전에는 `similarity_groups.threshold`에 쓴 값을 잠정값으로 다룬다. 상세 동작·수용 조건은 설계안 3·5장에 있다.

**복구 불변식:** 정상 상태의 `CaptureOccurrence`는 존재하며 검증 가능한 이미지 파일을 참조한다. DB에 없는 파일은 복구 후 고아 파일로 처리한다. 파일이 없는 DB 행은 정상 장면으로 보여주지 않고 `missing_payload`로 표시한다. 다른 발생/묶음이 참조 중인 파일은 삭제하지 않는다. SQLite 트랜잭션은 파일 이동까지 원자화하지 못한다.

**초기 내구성 설정:** 로컬 SQLite는 WAL + `synchronous=FULL`로 시작하고 M0에서 쓰기 지연을 측정한다. 새 파일은 `Flush(true)`에 해당하는 디스크 flush 후 같은 볼륨에서 최종 경로로 이동한다. M0에서 임시 파일 작성 전·후, 최종 경로 이동 전·후, DB 커밋 전·후 강제 종료를 주입해 위 불변식을 확인한다. 저장 지연이 과도할 때만 동기화 방식을 다시 결정한다.

## 6. 최소 데이터 모델

```sql
Session(id, started_at_utc, ended_at_utc, state, label)
ImagePayload(id, pixel_hash, width, height, codec, byte_size, relative_path, created_at_utc)
CaptureOccurrence(id, session_id, payload_id, captured_at_utc, trigger_flags,
                  foreground_app_id, foreground_window_label, status)
CaptureGap(id, session_id, started_at_utc, ended_at_utc, reason)
ExclusionRule(id, kind, match_value, enabled, created_at_utc)
ContentBundle(id, title, created_at_utc, publication_state, published_at_utc,
              publication_url, publication_keywords)
BundleItem(bundle_id, occurrence_id, sort_order, caption)
Settings(key, value)
```

- 모든 시간은 UTC로 저장하고 UI에서 현지 시간대로 표시한다. 원본 캡처 시각과 사용자가 입력한 사용일(사용처 날짜)은 구분한다.
- `ImagePayload.pixel_hash`와 픽셀 규격에 유니크 제약을 둔다. `CaptureOccurrence`는 중복 화면이라도 유니크하게 남는다. 삭제 시 참조 카운트가 0인 페이로드만 제거한다.
- 사용자가 콘텐츠의 사용처(사용일·링크·제목 키워드)를 기록한다. 이미지 파일을 삭제한 뒤에도 사용 기록 참조와 발생 시각은 조회할 수 있게 남긴다. 원본이 없는 occurrence는 상태를 `image_deleted`로 표시하고 파일을 찾는 UI 동작을 막는다.
- `Settings`는 앱의 지속 기록 의사(`recording_enabled`), 일시정지 상태, 자료 삭제 시작 용량(`cleanup_start_bytes`), 최대 자료 용량(`hard_cap_bytes`)을 보관한다. OS 접근 상태는 별도로 확인하며 저장된 설정을 실제 권한으로 간주하지 않는다.
- M1에서 `Project`와 프로젝트 하위 `Content`, `ContentCapture(content_id, occurrence_id, sort_order, caption)`를 추가한다. 하나의 발생을 여러 콘텐츠에서 참조하되 파일은 복제하지 않는다. M2에서는 `Task`, 관계 보정, 유사 묶음, 날짜별 갤러리를 추가한다. 유사 묶음은 현재 테이블 이름 규칙에 맞춰 아래 세 테이블로 둔다(2026-12-03 결정 반영, 첫 구현 후보).

```sql
payload_fingerprints(payload_hash TEXT PRIMARY KEY REFERENCES payloads(hash) ON DELETE CASCADE,
                     algo_version INTEGER NOT NULL, grid_w INTEGER, grid_h INTEGER, cells BLOB NOT NULL)
similarity_groups(id INTEGER PRIMARY KEY, session_id TEXT NOT NULL REFERENCES sessions(id) ON DELETE CASCADE,
                  anchor_capture_id INTEGER NOT NULL, representative_capture_id INTEGER,
                  algo_version INTEGER NOT NULL, threshold REAL NOT NULL,
                  user_edited INTEGER NOT NULL DEFAULT 0, created_at TEXT NOT NULL)
similarity_members(group_id INTEGER NOT NULL REFERENCES similarity_groups(id) ON DELETE CASCADE,
                   capture_id INTEGER NOT NULL UNIQUE REFERENCES captures(id) ON DELETE CASCADE,
                   distance REAL NOT NULL, PRIMARY KEY(group_id, capture_id))
```

2026-12-04 첫 구현 후보는 `similarity_overrides(capture_id)`를 더해 묶음 해제·분할의 사용자 선택을 백그라운드 재계산에서 보호한다. 격자 셀의 밝기 차이 12 이상을 바뀐 셀로 세며, 유사도 비율의 5% 기본값은 **실세션 측정 전 임시값**으로 설정에서 조정할 수 있다. 자동 묶음만 재계산하고 `user_edited=1` 묶음은 유지한다. 반복 알림의 잠정 n=10도 설정에서 바꿀 수 있다. 둘 다 최종 수치 검증을 뜻하지 않는다.

한 발생은 최대 한 묶음에만 속한다. 묶음은 파생 데이터라 `user_edited=0`이면 알고리즘·임계값이 바뀔 때 지우고 다시 만들 수 있고, 묶음 계산은 원본·발생·관계 테이블을 쓰지 않는다. 발생이 삭제되어 남은 발생이 1개 이하가 되면 묶음 행을 지우고, 대표가 사라지거나 이미지가 정리되면 이미지가 남은 가장 늦은 발생을 대표로 보여 준다. 콘텐츠·내보내기·삭제와의 관계는 [M2 설계안](ux/m2-similar-groups-repeat-alert-v0.1.md) 3.4절을 따른다.

- **M3 이미지 정제 기록(M3-02–M3-04·M4-09, 2026-12-04 결정 반영):** M3-02–M3-04 첫 구현 후보가 있다([구현 기록](implementation-status-2026-11-28.md)). 정제 실행 한 번은 새 `contents` 행 하나 이상(`publication_id` 비움, 미발행 초안)과 그 `content_captures` 행, 그리고 아래 정제 기록을 **한 트랜잭션**에서 쓴다. 실패하면 아무것도 남지 않는다. 미리보기 계산은 읽기만 한다. 결과 콘텐츠 행 자체는 기존 콘텐츠 모델 그대로이며(설계안 7장 Q1 A: 작업 화면별 나누기도 묶음마다 콘텐츠 1개) 새 `구획` 개념을 두지 않는다. 상세 규칙은 [이미지 정제 명령 설계안](ux/image-refine-commands-v0.1.md) 3–6장에 있다.

```sql
refine_runs(id TEXT PRIMARY KEY,                 -- GUID
            created_at TEXT NOT NULL,            -- UTC ISO 8601
            input_kind TEXT NOT NULL,            -- session | selection | content | dev_event
            input_ref TEXT NOT NULL,             -- JSON: 세션 id·시각 구간 | 콘텐츠 id | 사건 id
            input_capture_ids TEXT NOT NULL,     -- JSON 배열: 실행 시점 입력 발생 id(시각순)
            steps TEXT NOT NULL,                 -- JSON 배열: [{command, command_version, params}] 1–2개
            similarity_algo_version INTEGER NULL, similarity_threshold REAL NULL, -- 유사 묶음을 쓴 경우
            rerun_of TEXT NULL REFERENCES refine_runs(id) ON DELETE SET NULL)
refine_run_contents(run_id TEXT NOT NULL REFERENCES refine_runs(id) ON DELETE CASCADE,
                    content_id INTEGER NOT NULL UNIQUE REFERENCES contents(id) ON DELETE CASCADE,
                    part_label TEXT NULL,        -- 작업 화면별 나누기의 묶음 이름, 아니면 NULL
                    PRIMARY KEY(run_id, content_id))
```

  - 정제가 쓰지 않는 표: `captures`·`payloads`·`project_captures`·입력 콘텐츠를 포함한 다른 콘텐츠의 `content_captures`·`similarity_*`·`payload_fingerprints`·`dev_event_*`·`publications`.
  - `steps`는 [생략 0–1개] → [묶기 0–1개] 순서로 1–2개다. 저장 전에 허용 조합인지 검사한다. 결과 콘텐츠를 다시 입력으로 쓰는 실행(Q3 A)은 `input_kind=content`와 그 콘텐츠 id를 남기는 새 실행이다.
  - `rerun_of`는 `다시 실행`으로 만든 실행이 원래 실행을 가리킨다. 원래 실행 기록이 지워지면(7.2 규칙 1) 비운다. 설계안 5.2의 표 초안에 이 외래 키 삭제 동작만 더했다.
  - 결정성: 같은 `input_capture_ids`·`steps`·명령 버전·유사 묶음 상태면 결과 순서가 같아야 한다. 기록된 `similarity_algo_version`·`similarity_threshold`가 현재 값과 다르면 다시 실행 미리보기에 알린다.
  - `input_ref`·`part_label`에 창 제목이 들어갈 수 있으므로 정제 기록은 로컬에만 둔다(9장). 콘텐츠 상세의 `정제 결과` 표시·기록 요약·"실행 뒤 편집됨"은 이 두 표와 콘텐츠 `updated_at`로 계산하고 별도 열을 두지 않는다. 삭제는 7.2절.

- 캡처 파일과 DB를 함께 다루므로 트랜잭션과 시작 시 복구 절차가 필요하다. [Microsoft.Data.Sqlite 트랜잭션](https://learn.microsoft.com/en-us/dotnet/standard/data/sqlite/transactions)과 [SQLite WAL](https://www.sqlite.org/wal.html)을 참고하되 실제 모드는 로컬 저장소 성능 테스트로 선택한다.

- **사용 기록(M1-10·M1-11, 2026-12-03 결정, 명세 6장):** DevMemoir는 발행하지 않으며 보관 기간은 장면 단위 **사용 기록**으로 센다. 현재 표 `publications(title, url, keywords, published_on)`·`publication_captures(publication_id, capture_id)`가 그대로 사용 기록이다(표·열 이름은 바꾸지 않는다). 지금 구현된 출처는 수동 하나다: 콘텐츠 상세 `사용처` 영역의 `사용처 추가`가 그 콘텐츠의 장면 전부를 `publication_captures`에 넣는다. 영수증 가져오기는 미구현이며(명세 8장 M6 이후, 볼트 ADR-014 ④단계) 구현 때 아래를 더한다.
  - `publications.source`(`manual` | `publish-receipt`, 기존 행은 `manual`)와 영수증 식별값(영수증 파일의 묶음 id·발행 URL). 영수증 행은 화면에서 읽기 전용이다. 같은 `url`의 수동 행이 이미 있으면 새 행을 만들지 않고 합친 뒤 사용자에게 알린다.
  - `capture-bundle`을 내보낼 때 `bundleId`→내보낸 장면 id 목록을 저장하는 표(9장). 영수증의 장면 id가 그 `bundleId`로 내보낸 목록에 없으면 그 장면은 무시하고 가져오기 확인 창에 보인다.
  - 가져오기는 사용자가 파일을 고르고, 쓰기 전에 "장면 n개가 이 날짜 기준으로 정리 후보가 됨"을 확인받는다. 폴더 감시·파이프 입력은 두지 않는다.

### 6.1 개발 사건 기록 데이터 계약(M4, 2026-12-02 결정 반영)

제품 명세 M4-01–M4-07(개발 사건 기록)의 데이터 계약이다. 2026-12-02 사람 결정(설계안 8장 D1: 제품 편입·M4 자체 사용 알파)에 따라 [개발 사건 기록 계약 설계안](integrations/dev-event-contract-design-2026-12-02.md)(이하 설계안) 2장을 이 절로 옮겼다. 입력원·가림·증거 연결 규칙과 내부 실험 절차는 설계안 3·4·7장에 남는다. 아직 미구현이며 현재 코드에는 사건·로그·지표·결과 표가 없다. 구현은 설계안 7장의 내부 실험 1·2단계로 먼저 확인한다. 표 이름은 현재 코드의 소문자 표(`sessions`·`captures`·`capture_gaps`, 12장)에 맞춘다.

#### 6.1.1 원칙

1. **사건은 참조의 묶음이다.** 원본(발생 기록·공백)을 복사하거나 합치지 않는다. 사건이 원본을 소유하지도 않는다.
2. **소유자는 하나다.** 모든 레코드에는 소유자가 정확히 하나 있다. 삭제는 소유한 것만 지우고, 소유하지 않은 것은 링크만 끊는다(7.1절).
3. **사실과 해석을 칸으로 나눈다.** 모든 기록 항목에 `assertion`(관측 사실 / 사용자 확정 / 가설)과 `author`(사용자 / 에이전트 / 규칙)를 둔다. AI 문장은 절대 관측 사실 칸에 들어가지 않는다.
4. **AI 없이도 완결된다.** 사건·증거·조치·재검증은 사람이나 규칙만으로 기록할 수 있어야 한다. AI 요약은 나중에 덧붙이는 파생물이다.
5. **기록의 한계도 기록이다.** 공백·제외·일시정지·삭제·분석 실패 때문에 증거가 비어 있으면, 그 사실을 사건에서 볼 수 있어야 한다.

#### 6.1.2 표 구성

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
  body TEXT NOT NULL,         -- 짧은 글. 비밀값 가림 규칙 적용(설계안 3.3)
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
- `vcs_ref`는 해시 문자열만 기록한다. 저장소를 스캔하거나 Git을 읽지 않는다(설계안 3장 E).
- `log_excerpts`는 사용자가 출처별로 켠 경우에만 채운다. 기본값은 끔이다(설계안 8장 D3, 2026-12-02 결정).
- 모든 쓰기의 주체는 실행 중인 앱 하나다. 에이전트 기록 CLI(`devmemoir-event`)는 앱의 로컬 명명 파이프로 요청만 보내고 DB에 직접 쓰지 않는다(설계안 8장 D4, 2026-12-02 결정).
- **공백 끝 시각 차이:** 6장 `CaptureGap(started_at_utc, ended_at_utc)`과 달리 현재 코드의 `capture_gaps(id, session_id, at, reason)`에는 끝 시각이 없다. 사건 기간과 겹치는 공백은 지금 구조에서 "그 시각에 공백 1건"으로 계산한다(설계안 4장 규칙 6). 끝 시각 열을 추가할지는 사건 기록 구현의 스키마 작업에서 정한다.
- AI 요약을 도입하면 `dev_event_summaries(id, event_id, created_at, model_label, body, source_refs)`를 추가한다. `source_refs`에는 요약이 읽은 증거·항목 id 목록을 넣는다. AI 단계가 오기 전에는 이 표를 만들지 않는다.

#### 6.1.3 상태 전이

```text
open ──(verification: pass, 근거 증거 1개 이상 confirmed)──► resolved_verified
open ──(사용자가 해결로 표시, 재검증 증거 없음)──────────► resolved_unverified
open ──(사용자가 중단)────────────────────────────────────► abandoned
resolved_* ──(같은 문제 재발: 사용자 또는 규칙)──────────► open   (기존 항목 유지)
```

- `resolved_verified`가 되려면 `entry_type=verification`, `outcome=pass` 항목이 있어야 한다. 그 항목에는 `role=verification`, `link_state=confirmed`인 증거(`run_result`·`metric`·`capture`)가 하나 이상 연결돼야 한다.
- 에이전트(`author=agent:*`)는 `hypothesis`·`attempt`·`action`·`note`를 남길 수 있다. `assertion=user_confirmed`는 쓸 수 없다. 에이전트가 직접 실행한 테스트의 `run_result`는 관측 사실(`observed`)로 남길 수 있다. 그것이 "문제를 고쳤다"는 결론은 사용자 확인 뒤에만 `user_confirmed`가 된다.

#### 6.1.4 예시(합성 데이터)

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

이 형식은 화면 표시와 실험용 내보내기의 예시다. `capture-bundle`이나 `session-index`에 사건을 넣는 것은 제안하지 않는다(7.1.4).

#### 6.1.5 첫 구현 후보(2026-12-02)와 이 계약의 차이

`DevEventStore`·`DevEventPipeServer`·`DevMemoir.EventCli`가 이 계약의 일부를 구현했다. 검증 기록은 [구현 상태와 검증 기록](implementation-status-2026-11-28.md)에 있다. 아래 차이는 후속 구현에서 계약에 맞추거나, 계약을 고칠 때 함께 정한다.

- 구현한 표: `dev_events`·`dev_event_entries`·`run_results`·`dev_event_evidence`. `log_excerpts`·`metric_samples`·`dev_event_summaries`는 만들지 않았다(M4-06·M4-07은 내부 실험 2단계).
- `run_results`는 사건만 소유한다(`owner_event_id NOT NULL`). 6.1.2의 "사건 없이 들어온 결과는 세션이 소유" 경로는 아직 없다.
- 사건은 기록 중인 세션에만 열린다. 세션 밖 사건(`session_id NULL`)을 여는 경로는 없다. `dev_events.session_id`는 `sessions` 삭제에 연쇄 삭제된다.
- 상태는 `open` 기본값만 쓴다. 6.1.3의 닫기·재개 전이와 `resolved_verified` 조건, 사용자 확정 UI는 미구현이다.
- 시간 창 규칙 링크는 `capture_gaps`에 끝 시각이 없어 후속 작업이다.
- 7.1.3 자체 점검 중 일시정지 거부·`event_input_paused` 공백 1건은 코드 경로만 있고 자체 점검 항목은 아직 없다.

## 7. 수동 제외와 데이터 보호

- M1 수동 제외는 실행 파일 이름의 대소문자 무시 완전 일치와 창 제목 문구의 대소문자 무시 부분 일치를 사용한다. 캡처 후보와 저장 직전에 규칙을 적용한다. 저장 직전 같은 전경 창 핸들의 현재 제목·프로세스를 다시 읽고, 후보 시점 또는 저장 시점 중 하나라도 제외되면 프레임을 버린다. 저장할 때는 현재 제목·프로세스를 메타데이터에 쓴다. 창 제목 규칙은 로컬에만 두고 오류 로그·내보내기에는 기본 포함하지 않는다.
- 녹화 중 상태와 제외/일시정지 상태를 UI에서 항상 표시한다. 시스템 캡처 표시를 숨기려는 권한 요청은 MVP에 넣지 않는다.
- 키 내용, 클립보드, 파일 전문, 브라우저 URL, 네트워크 응답은 수집하지 않는다. 입력 활동은 타이밍 신호로만 사용한다.
- AI API는 M1/M2에 없으며 기본 Off다. 도입 시 전송 필드 미리보기, 명시 허용, 철회, 기록을 별도 설계한다.
- **AI API 전송 범위 원칙(2026-12-03 결정, 명세 6장, 미구현):** 요청 단위 최소 전송이다. 요청 하나는 사용자가 고른 장면 id 목록과 기능이 필요로 하는 필드 목록만 담는다(예: 캡션 초안 = 선택 이미지 + 기존 캡션). 창 제목·앱 실행 파일 이름은 기본 제외 필드이고 요청 화면에서 켤 때만 넣는다. 전송 직전에 제외 규칙을 다시 적용하고, 제외 규칙에 걸린 장면과 이미지가 없는(`missing_payload`·삭제된) 발생은 요청에서 뺀다. 보내기 전에 이미지·필드 미리보기와 받는 곳(제공자·모델)을 보여 주고, 허용은 매 요청 또는 기능별로 저장해 언제든 철회한다. 전송마다 로컬 전송 기록(시각·장면 id·필드 이름·받는 곳)을 남기고 이미지·필드 값 자체는 기록에 복사하지 않는다. 세션·프로젝트 단위 일괄 허용 경로는 두지 않는다. 기능별 상세(필드 목록·화면)는 AI 단계에서 설계한다.
- **개인정보 고지(M1-12, 2026-12-03 결정, 미구현):** 첫 기록 전에 전용 고지 창을 띄운다. 현재의 `StartClicked` 메시지 상자를 대체한다. 고지 문구는 코드 상수 하나와 고지 버전 정수 하나로 두고, 설정 화면의 "개인정보 요약"이 같은 상수를 읽어 문구가 갈라지지 않게 한다. `AppSettings`에 `ConsentGranted` 옆으로 수락한 고지 버전(`ConsentNoticeVersion`)을 저장한다. 기존 설정에 이 값이 없으면 0으로 읽어 다음 기록 시작 때 새 고지를 한 번 보여 준다. 고지 버전마다 "수집 범위 확대" 여부를 표시하고, 저장된 버전보다 높은 확대 버전이 있으면 기록 시작(재시작 뒤 자동 재개 포함) 전에 다시 동의를 받는다. 문구만 고친 버전은 재동의 없이 요약에만 반영한다. 고지 항목은 명세 M1-12 목록을 따르며 저장 위치는 실제 데이터 폴더 경로(`%LOCALAPPDATA%\DevMemoir`)를 보여 준다.
- 사용자가 캡처를 직접 삭제하면 발생 기록을 제거하거나 기록만 남기도록 선택한 삭제 범위를 적용하고, 다른 발생이 참조하지 않는 이미지 파일만 지운다. 내보낸 파일은 앱 저장소 밖의 별도 사본이므로 삭제 화면에 그 사실을 알린다.

### 7.1 개발 사건 기록의 삭제 전파(M4, 2026-12-02 결정 반영)

M4-05의 설계다. 설계안 5장을 이 절로 옮겼다. 6.1절의 소유 원칙(소유한 것만 지우고 소유하지 않은 것은 링크만 끊는다)을 기존 삭제·자동 정리에 잇는다. 미구현이다.

#### 7.1.1 소유·참조 표

| 레코드 | 소유자 | 참조하는 곳 |
|---|---|---|
| `captures`, `capture_gaps` | 세션 | 콘텐츠·프로젝트·사용 기록·**사건 증거 링크** |
| `payloads` | 참조 카운트(발생들) | 발생 |
| `dev_events` | 세션(`session_id`) 또는 없음 | — |
| `dev_event_entries` | 사건 | 증거 링크의 `entry_id` |
| `log_excerpts`·`metric_samples`·`run_results` | 사건 또는 세션(하나만) | 사건 증거 링크 |
| `dev_event_summaries`(AI 단계) | 사건 | — |

#### 7.1.2 규칙

1. **사용자가 장면을 삭제**하면(`DeleteCapture`) 그 장면을 가리키는 `dev_event_evidence` 행을 같은 트랜잭션에서 지운다. 사건 타임라인에는 `entry_type=evidence_missing`, `body="연결된 장면이 삭제됨(역할: before)"` 같은 항목 하나를 남긴다. 발생 id·창 제목·앱 이름·캡처 시각은 남기지 않는다. 장면이 지워졌다는 사실과 역할만 남는다.
2. **자동 용량 정리로 이미지가 지워지면**(`CleanupExpired`, `missing_payload`) 발생 행이 남으므로 링크도 남는다. 사건 화면에는 "이미지 정리됨"으로 표시한다. M1-11에서 사용 기록 참조를 유지하는 방식과 같다.
3. **사건을 삭제**하면 그 사건이 소유한 항목·로그 구간·지표·결과·요약·링크를 지운다. 장면·공백·이미지는 **지우지 않는다**(세션 소유).
4. **세션을 삭제**하면(`DeleteSession`) 지금의 동작에 다음을 더한다.
   - 그 세션이 소유한 `log_excerpts`·`metric_samples`·`run_results`를 지운다.
   - 다른 사건이 이 세션의 장면·공백·결과를 가리키던 링크를 지우고, 규칙 1처럼 `evidence_missing` 항목을 남긴다.
   - **이 세션이 소유한 사건**(`dev_events.session_id`)과 그 사건이 소유한 기록을 **함께 삭제**한다(설계안 8장 D2, 2026-12-02 결정). 이유: 세션을 지운 사용자는 그 시간의 기록이 사라지기를 기대할 것이다. 사건 제목·메모에는 화면 내용을 묘사한 글이 들어 있을 수 있다. 확인 대화상자에는 "사건 n건과 로그 구간 m건도 함께 삭제됩니다"를 보여 준다.
5. **세션 밖 사건**(`session_id=NULL`)은 세션 삭제의 영향을 받지 않는다. 링크만 끊긴다(규칙 4).
6. **AI 요약의 근거가 지워지면 요약도 지운다**(AI 단계). `source_refs`에 든 증거·항목이 하나라도 삭제되면 그 요약을 삭제하고, "근거 삭제로 요약 제거됨" 항목을 남긴다. 요약 본문에 지워진 증거의 내용이 남아 있을 수 있어서다. 남은 근거로 다시 요약할지는 사용자가 고른다. 자동 재요약은 하지 않는다.
7. **자동 용량 정리는 사건 기록을 지우지 않는다.** 로그 구간·지표·결과는 용량 계산에 포함한다. 그래도 미발행 원본과 같이 수동 삭제 전까지 보존한다(M1-10과 같은 원칙). 사건 기록이 많아 `H`에 닿는 경우는 실험 측정으로 판단한다.
8. **제외 규칙을 소급 적용하지 않는다.** 대신 새 규칙을 저장할 때 이미 저장된 로그 구간·항목 본문 중 일치하는 건수를 보여 주고, 선택하면 삭제한다(설계안 3.2). 지운 것은 규칙 1처럼 `evidence_missing`으로 남긴다.
9. **밖으로 나간 사본은 추적하지 않는다.** 내보낸 파일·에이전트가 자기 쪽에 남긴 기록은 앱 저장소 밖에 있다. 삭제 화면은 지금처럼 그 사실을 알린다.
10. **파일 시스템 순서**: 지금처럼 DB 트랜잭션에서 행과 링크를 먼저 지우고, 참조가 0인 이미지 파일은 커밋 뒤에 지운다. 로그 구간·지표·결과는 DB 안에만 있으므로 트랜잭션 하나로 끝난다.

#### 7.1.3 삭제 전파 자체 점검(구현 시)

구현할 때 `--self-test-store`에 합성 자료로 다음을 추가한다.

- 장면 하나를 두 사건과 한 콘텐츠에 연결하고 장면을 지운다. 링크 0건, 두 사건의 `evidence_missing` 각 1건, 콘텐츠 관계 0건, 사건 2건이 그대로 남았는지 확인한다.
- 세션 S1이 소유한 사건 E1이 S2의 장면을 가리킨다. S1을 지우면 E1과 E1 소유 로그 구간이 지워지고 S2 장면은 남는다. S2를 지우면 E1이 남고 링크만 끊긴다.
- `CleanupExpired` 뒤 `missing_payload` 장면의 사건 링크가 유지되는지 확인한다.
- 일시정지 중 B 쓰기가 거부되고 `event_input_paused` 공백이 1건만 생기는지 확인한다.
- 앱이 꺼진 상태에서 `devmemoir-event` 명령이 0이 아닌 종료 코드로 끝나고, DB 변화와 CLI 쪽 대기열 파일이 0건인지 확인한다(D4).

#### 7.1.4 다른 계약과의 관계

- [`capture-bundle` 계약](integrations/capture-bundle-contract-v0.1.md)·[`session-index` 설계안](integrations/session-index-design-2026-12-01.md)에는 사건 데이터를 넣지 않는다. 사건 제목·메모·로그는 장면보다 더 민감할 수 있다. 외부 도구로 내보낼지는 D5와 함께 따로 정한다.
- 이 계약은 M2의 유사 이미지 묶음(`SimilarityGroup`)과 독립적이다. 묶음은 장면끼리의 관계이고, 사건은 장면을 이야기 단위로 가리키는 링크다.
- 사건 흐름 정제(M4-09)는 `dev_event_evidence`(`evidence_kind=capture`, 기본 `link_state=confirmed`)와 `dev_event_entries`를 읽기만 한다. 결과는 새 콘텐츠이므로 사건이나 증거 링크를 지워도 이미 만든 결과 콘텐츠는 그대로이고, 캡션에 복사된 항목 본문도 남는다(콘텐츠 캡션은 사용자가 편집·삭제하는 일반 콘텐츠 자료). 결과 콘텐츠를 복사·내보내기 전에 캡션을 확인하는 M1-06 흐름은 그대로다.

### 7.2 이미지 정제 기록의 삭제(M3, 2026-12-04 결정 반영)

정제 기록(6장 `refine_runs`·`refine_run_contents`)은 결과 콘텐츠에 붙는 메타데이터다. 원본·발생을 소유하지 않는다. M3 첫 구현 후보는 합성 자료로 아래 규칙을 점검했으며 실제 세션은 검증 전이다.

1. **결과 콘텐츠를 지우면** `refine_run_contents` 행이 지워지고, 남은 결과 콘텐츠가 없는 `refine_runs` 행도 같은 트랜잭션에서 지운다. 그 실행을 `rerun_of`로 가리키던 기록은 비운다.
2. **입력 장면이 나중에 삭제되면** 기존 규칙대로 결과 콘텐츠의 `content_captures`가 지워진다. `input_capture_ids`는 고치지 않고, 없는 id는 정제 기록 요약에 "삭제된 장면 n개"로 보인다. 이 목록에는 발생 id만 있고 창 제목·시각은 없다.
3. **세션 삭제(M1-04)·정리 후보 일괄 삭제(M4-08)** 는 정제 기록을 따로 다루지 않고 위 1·2를 따른다. `input_ref`가 가리키는 세션·콘텐츠가 지워졌으면 `현재 입력으로` 다시 읽을 입력이 없으므로, 다시 실행은 기록된 입력 목록 중 남은 발생만 쓴다.
4. **자동 용량 정리**는 정제 기록을 지우지 않는다. 결과 묶음은 미발행 콘텐츠이므로 그 장면의 원본은 M1-10에 따라 자동 삭제 후보가 아니다. 결과 콘텐츠가 사용 기록을 얻으면 일반 콘텐츠와 같은 보관 규칙을 따른다.
5. **자체 점검(구현 시, `--self-test-refine` 제안):** 설계안 8.2 C1–C6·P1–P3·G1–G3을 합성 자료로 확인하고, 결과 콘텐츠 삭제 뒤 실행 기록 0건·다른 실행의 `rerun_of` 비움, 입력 장면 삭제 뒤 기록 유지·"삭제된 장면" 건수를 확인한다.

## 8. 용량과 보관

- 사용량 계산은 이미지 원본과 DB·썸네일·임시 파일을 대상으로 한다. 두 사용자 설정은 `0 < cleanup_start_bytes < hard_cap_bytes`를 만족해야 한다. 기본 프리셋 수치는 M0 샘플 세션의 시간당 데이터량으로 정하고 사용자가 확장할 수 있게 한다.
- **기본 프리셋 방식(2026-12-03 결정, 명세 6장):** 기록 시간 기반 프리셋 + 디스크 상한이다. 프리셋 `p`(가벼움·표준·넉넉)마다 기록 시간 `h_p`를 두고 `hard_cap_bytes = r × h_p`, `cleanup_start_bytes = hard_cap_bytes × t_ratio`로 계산한다. `r`은 M0 실측 시간당 저장량이다. 기본은 표준이다. 첫 설정 때 `hard_cap_bytes`가 저장 드라이브 여유 공간 × `free_ratio`를 넘으면 한 단계 낮은 프리셋을 제안한다(자동으로 바꾸지 않음). 설정 화면에는 현재 `H`를 `r`로 나눈 "약 N시간 분량"을 함께 보이고, 작업 종류마다 `r`이 달라서 "약"으로 표시한다. 사용자가 직접 입력한 값은 프리셋 재계산이 덮어쓰지 않는다. `h_p`·`t_ratio`·`free_ratio`는 M0 측정 뒤 사용자가 정한다(제안값 40·120·300시간, 70%, 50%). 그 전에는 `AppStore.cs` 기본 설정의 5/10 GiB 임시값을 유지하고 화면 문구도 "기술 검증 전 임시 프리셋"을 유지한다. `T`와 `H` 사이 구간은 아래 경고 구간이며 M4-08 정리 후보 안내와 함께 쓴다.
- 미발행(사용 기록이 없는) 원본은 수동 삭제 전까지 자동 삭제하지 않는다. 사용 기록에 든 장면의 원본은 사용일(`published_on`)에서 달력상 1개월이 지나야 자동 삭제 후보가 된다. 기준은 장면 단위다(6장 사용 기록, 2026-12-03 결정). 여러 묶음이 한 발생/이미지를 공유하면 모든 참조가 사용 기록에 들고 만료되어야 후보가 된다. 미발행 참조가 하나라도 있으면 후보에서 제외한다.
- `CleanupExpired`는 사용 기록에 든 콘텐츠 장면의 `project_captures` 직접 보관 관계를 만료 차단 사유로 보지 않는다. 콘텐츠 밖에서 직접 보관한 장면은 계속 보호한다. 같은 페이로드를 공유하는 다른 발생의 미발행·미만료 참조는 여전히 원본을 보호한다.
- 사용량이 삭제 시작 용량 `T`를 **초과할 때만** 만료된 사용 기록 원본부터 자동 삭제 절차를 실행한다. `T` 이하가 되거나 후보가 떨어질 때 멈춘다. 만료만으로 삭제하지 않는다. 사용자의 직접 삭제는 용량과 관계없이 별도 요청으로 처리한다.
- 후보가 부족해 최대 용량 `H`에 도달하면 캡처를 일시정지하고 상한 확장·직접 삭제를 안내한다. 삭제를 위해 미발행 원본을 자동으로 지우지 않는다. 사용량이 `T`와 `H` 사이면 후보가 없어도 경고를 표시하며 계속 기록할 수 있다.
- **오래된 미분류 세션 정리 후보(M4-08, 2026-12-03 결정, 미구현):** 조회 조건은 `sessions.ended_at`이 기준일(기본 90일, 사용자 설정)보다 오래됐고, 그 세션의 어떤 발생도 `content_captures`·`project_captures`에 없는 세션이다(세션 종료 뒤 프로젝트 일괄 보관 `AssignSessionToProjects`도 `project_captures` 행으로 남으므로 같은 조건에 걸린다). 목록은 계산 결과일 뿐 별도 표에 저장하지 않으며, 표시만으로 아무것도 지우지 않는다. `CleanupExpired`가 `T` 초과에서 후보 부족으로 멈추면 경고와 함께 이 목록으로 가는 안내를 띄운다. 사용자가 고른 세션의 일괄 삭제는 세션마다 기존 `DeleteSession`(공유 원본 보존, 7.1 사건 삭제 전파)을 부르고, 확인 창에 세션 수·장면 수·함께 지워지는 사건 수를 보인다. 자동 삭제 경로는 두지 않는다.
- 자동 원본 삭제는 먼저 DB 트랜잭션에서 해당 occurrence의 이미지 참조를 해제하고 사용 기록 참조·시각을 유지한다. 참조가 0이 된 payload 파일을 이후 삭제한다. 중단 시 남은 파일은 다음 시작의 고아 파일 정리에서 처리한다. 사용 기록의 링크 또는 제목 키워드로 콘텐츠를 조회하는 UI(`사용 기록` 화면)는 남긴다.

## 9. 게시물 복사와 내보내기 계약 초안

M1의 기본 행동은 묶음의 장면을 선택해 **이미지 복사 → 편집기에 Ctrl+V** 하는 것이다. 캡션은 별도 복사해 텍스트로 붙인다. 여러 장면은 순서대로 하나씩 복사한다. 클립보드에 이미지와 문장을 함께 넣는 풍부한 형식은 편집기 호환성 검증 후 추가한다. 이미지 복사 시 Windows의 `CF_DIBV5` 또는 호환 이미지 형식을 제공하고, 복사가 실패하면 파일로 저장하는 경로를 보여준다. 클립보드 내용은 입력 활동 신호로 수집하지 않으며 사용자가 명시적으로 누른 복사 동작에서만 쓴다.

영상은 별도 제작 흐름이다. M3에서 선택 장면을 스토리보드로 가져와 순서, 화면 비율, 장면 길이, 자막, 확대·이동 효과를 조절하고 MP4를 렌더링한다. 정지 캡처 사이의 실제 UI 조작 영상은 재구성할 수 없으므로 결과물은 정지 장면을 편집한 영상으로 표시한다. 화면 움직임 자체가 필요한 경우 별도 연속 화면 녹화 설계를 검토한다. M1의 이미지 폴더와 manifest는 그 전까지 외부 영상 편집기의 자료로 쓸 수 있다.

```text
DevMemoir-export-<timestamp>/
  manifest.json
  images/
    001.png
    002.png
```

`manifest.json`은 `devmemoir-v2` 형식 버전, 프로젝트·콘텐츠 제목, 내보낸 시각, 각 항목의 순서(`order`)·파일명(`file`)·장면 ID(`id`)·캡션(`caption`)·캡처 시각(`capturedAt`)·트리거(`trigger`)·세션 참조(`sessionId`)·이미지 저장 키(`payloadKey`)를 포함한다. `payloadKey`는 원본 픽셀의 단독 해시가 아니라 `{너비}x{높이}-{픽셀 해시}` 형태의 저장 키다. 앱 실행 파일 이름(`appName`)은 기본 제외하고 내보내기 시 명시적으로 선택한 경우에만 항목에 넣는다. 창 제목은 넣지 않는다. 동일한 이미지 페이로드를 서로 다른 시각에 선택한 경우 manifest에는 두 항목을 남긴다. 현재 순번별 PNG를 각각 복사한다. 내보내기는 임시 디렉터리에서 완성한 뒤 최종 경로로 옮겨 부분 결과를 피한다.

다른 도구(PostGen 등)로 넘기는 묶음 형식은 이 manifest를 넓힌 [`capture-bundle` 계약 v0.1](integrations/capture-bundle-contract-v0.1.md)에서 정한다(결정 D1–D7 확정 2026-11-30: 저장소 정보 `source`는 기본 제외·옵션 선택 시 포함, 구현은 PostGen 가져오기 설계와 함께). 미구현이며 현재 내보내기는 `devmemoir-v2` 그대로다. `capture-bundle` 내보내기를 구현할 때 `bundleId`와 내보낸 장면 id 목록을 로컬에 저장해, 나중에 가져온 `publish-receipt`의 장면 id를 그 목록으로 검증한다(6장 사용 기록, 2026-12-03 결정). 영수증 가져오기 자체는 PostGen의 형식이 정해진 뒤(명세 8장 M6 이후) 구현한다.

이미지 정제 결과 콘텐츠(M3-02)도 일반 콘텐츠와 같은 복사·내보내기 경로를 쓴다. **정제 기록은 manifest에 넣지 않는다**(2026-12-04 결정, 설계안 7장 Q5 A). `input_ref`·`part_label`에 창 제목이 들어갈 수 있고, `capture-bundle` 계약(D1–D7)을 바꾸지 않고 시작하기 위해서다. 결과 콘텐츠 제목에 앱 이름·창 제목 앞부분이 기본값으로 들어갈 수 있으므로(설계안 5.1) 사용자는 확정 전에 제목을 고칠 수 있다. 명령 이름·값을 외부로 넘길 필요가 생기면 `capture-bundle` 계약 개정으로 따로 정한다. `session-index`·로그에도 정제 기록을 넣지 않는다.

Windows 이미지 클립보드는 [Microsoft의 클립보드 형식 문서](https://learn.microsoft.com/en-us/windows/win32/dataxchg/clipboard-formats)를 기준으로 구현하고, 블로그 편집기에서 실제 붙여넣기 결과를 M1 수용 시험에 포함한다. 영상 렌더러의 라이선스·배포 방식과 출력 품질은 M3 착수 전에 결정한다.

### 9.1 외부 도구용 세션 색인(M4-10, 2026-12-03 결정 반영)

[`session-index` 설계안](integrations/session-index-design-2026-12-01.md) 2장 형식과 4장 결정(위치 A·기본 꺼짐·프로젝트 이름 하위 선택 기본 켜짐)을 이 절로 옮긴다. `capture-bundle`과 달리 장면을 내보내지 않고, 외부 도구가 작업 기록과 시간대를 맞출 세션 목록만 쓴다. 2026-12-16 첫 구현 후보(`Data/SessionIndex.cs`)가 이 절을 따르며 합성 자체 점검만 거쳤다.

- **설정:** `AppSettings`에 `SessionIndexEnabled`(기본 `false`)와 `SessionIndexIncludeProjectNames`(기본 `true`)를 둔다. 기존 설정 JSON에 값이 없으면 기본값으로 읽는다. 설정 화면의 스위치를 켤 때 담는 항목·담지 않는 항목·파일 경로·"이 파일을 읽는 도구(예: AI 에이전트)에 시각·장면 수·프로젝트 이름이 전달될 수 있음"을 확인 창으로 보여 주고, 사용자가 확인해야 저장한다. 끄는 데는 확인을 받지 않는다.
- **위치:** `Path.Combine(AppStore.Root, "session-index.json")`. 저장 위치가 바뀌면 같은 폴더 안에서 함께 옮겨진다. 데이터 폴더 밖에는 쓰지 않는다. 설정 화면에 경로와 `경로 복사`를 둔다.
- **형식:** 루트는 `format`(`devmemoir-session-index-v1`)·`generatedAt`(UTC ISO 8601)·`sessions` 배열이다. 항목은 `sessionId`·`startedAt`·`endedAt`(`sessions` 표 문자열 그대로)·`sceneCount`(그 세션의 `captures` 행 수, 세션 카드와 같은 계산)·`projects`(배열, 항목 `{id, name}`; 이름 하위 선택이 꺼져 있으면 `{id}`만)다. `ended_at IS NULL`인 세션은 넣지 않는다. 정렬은 `startedAt` 내림차순, 프로젝트는 `id` 오름차순이다. `projects`는 그 세션의 어떤 발생이 `project_captures`에 있거나 `content_captures`→`contents.project_id`로 이어진 프로젝트의 합집합이다. 비어 있으면 미분류 세션이다.
- **넣지 않는 것:** 이미지·썸네일·`payloadKey`·경로, 창 제목·앱 이름·트리거, 세션 제목·캡션·콘텐츠 제목·사용 기록(`publications`), `capture_gaps`·일시정지, 개발 사건(7.1.4)·정제 기록(7.2)·유사 묶음·지문. 필드를 더하거나 빼면 `format` 버전을 올린다.
- **쓰는 방식:** DB에서 매번 전체를 다시 만드는 파생 파일이다(덧붙이기 로그가 아니므로 삭제가 바로 반영된다). 같은 폴더의 `session-index.json.tmp`에 쓴 뒤 `File.Move(overwrite: true)`로 바꿔 읽는 쪽이 반쯤 쓴 파일을 보지 않게 한다. 한 함수(`AppStore.RefreshSessionIndex()`)가 설정을 읽어 켜져 있으면 쓰고, 꺼져 있으면 파일과 남은 임시 파일을 지운다.
- **다시 쓰는 계기:** 저장소의 쓰기 함수가 끝난 뒤 부른다. 세션 종료(`EndSession`, 창 닫기 경로 포함)·비정상 종료 복구(`EndInterruptedSessions`), 세션 프로젝트 연결(`AssignSessionToProjects`), 장면의 프로젝트·콘텐츠 관계(`SetProjectCapture`·`AddCaptureToContent`·`RemoveCaptureFromContent`), 정제 확정·초안 삭제(`ConfirmRefine`·`DeleteDraftContent`), 장면·세션 삭제(`DeleteCapture`·`DeleteSession`, M4-08 일괄 삭제도 이 경로), 자동 정리(`CleanupExpired`), 앱 시작(`AppStore` 생성), 설정 저장(색인 항목이 바뀌었을 때). 세션 시작·장면 저장은 기록 중 세션만 바꾸므로 부르지 않는다. 현재 쓰기 함수에는 프로젝트 이름 변경·프로젝트 삭제가 없다. 생기면 계기에 더한다.
- **실패:** 쓰기·삭제 실패는 예외로 올리지 않는다. 기록·저장 흐름을 막지 않고 `AppStore.SessionIndexStatus`에 마지막 결과(시각·성공/실패 사유)를 남겨 설정 화면에 보인다. 다음 계기에 다시 쓴다. 실패 사유에 파일 내용은 넣지 않는다.
- **개인정보 요약:** 설정의 개인정보 요약 아래에 "외부 도구용 세션 색인: 켜짐/꺼짐 · 경로 · 담는 항목"을 보인다. 기본 꺼짐이므로 고지 버전(M1-12)은 올리지 않는다(설계안 5장 4행).
- **자체 점검(`--self-test-session-index`):** 격리된 임시 저장소와 합성 PNG로 M4-10 확인 방법을 점검한다. 기본 설정 파일 0개, 켠 뒤 종료 세션만·기록 중 세션 제외, 합성 창 제목·앱 이름·캡션·세션 제목·`payloadKey` 문자열 없음, 프로젝트 연결·콘텐츠 추가 뒤 `projects` 갱신과 이름 하위 선택 끔, 장면 삭제 뒤 `sceneCount` 감소·세션 삭제 뒤 항목 제거, 비정상 종료 복구(`EndInterruptedSessions`) 뒤 항목 생성, 끄면 파일 삭제, 색인 경로를 쓸 수 없게 막아도 세션 종료·장면 저장 성공과 실패 상태 기록.

## 10. 구현 순서와 검증

| 순서 | 구현 묶음 | 검증 증거 |
|---|---|---|
| 0 | M0 캡처·권한 스파이크와 실제 세션 샘플 | 캡처 성공/실패 목록, 저장량·CPU, 제외 테스트 |
| 1 | 도메인·DB·파일 저장과 앱 시작 복구 | 동일 화면 3회 → occurrence 3건/payload 1건, 파일 이동·DB 커밋 경계의 강제 종료 뒤 복구 |
| 2 | 세션 상태·입력 활동·캡처 스케줄러 | 전환/클릭 변화/입력 정지/유휴 각각의 기록, 제외 중 0건 |
| 3 | 타임라인·상세·삭제·용량·권한 상태 | 허용 유지와 OS 철회, T 초과 시 만료 자료만 삭제, H 도달 시 경고와 일시정지 |
| 4 | 콘텐츠 묶음·이미지 클립보드·보조 내보내기 | 실제 편집기에 이미지 붙여넣기, 이미지와 manifest로도 콘텐츠 한 편 제작 |
| 5 | M2 관계·가상 갤러리·유사 그룹·반복 알림 | 다대다 원본 공유, 유사 원본 보존, 반복 발생 시각 보존 |
| 6 | M3 이미지 정제(6장 정제 기록·7.2절): 정제 기록 표·확정 트랜잭션 → 앱 바뀔 때만·N장·작업 화면별 명령과 미리보기 패널 → M2-03 구현 뒤 반복 대표·기다린 화면 | 설계안 8.2 C1–C6·P1–P3·G1–G2 합성 자체 점검, 7.2 삭제 점검, 원격 전송 0건 |
| 7 | M4 개발 사건 기록(6.1·7.1절): 스키마·삭제 전파 → 사용자 입력·링크 제안 → 에이전트 기록 CLI·결과 보고 → 설계안 7장 내부 실험 1·2단계 | 7.1.3 자체 점검 통과, 실제 세션 2회에서 사건별 발견→시도→조치→재검증을 원본 증거와 함께 다시 엶, 원격 전송 0건 |
| 8 | M4-09 사건 흐름 정제(M4-01·M4-04 구현 뒤) | 설계안 8.2 G3 합성 자체 점검, 사건·링크 상태 변화 0건 |
| 9 | M4-10 외부 도구용 세션 색인(9.1절): 설정·파생 파일 쓰기·쓰기 계기 → 설정 화면·개인정보 요약 | `--self-test-session-index` 합성 점검, 실제 볼트 조율자가 파일을 읽어 시간대를 맞추는 실사용 확인(볼트 쪽), 원격 전송 0건 |

첫 구현은 자체 테스트 창의 WGC 캡처와 합성 저장 자료로 기술 가능성을 확인했다. 일반 개발 세션의 API·프레임 비용·프라이버시 전제는 여전히 M0 검증 대상이다. 수치 목표는 실제 측정 뒤 설정한다.

## 11. 이 설계에서 남은 결정

1. 활성 창 캡처의 실제 OS 접근 유지·전환 동작과 선택한 창 대체 흐름의 사용성.
2. 사용자가 제외할 수 있는 단위와 기본 제외값. 자동 민감 정보 판정은 후속 AI 단계로 남긴다.
3. 사용처(사용일·링크·제목 키워드) 입력 UI와 원본 삭제 뒤 `사용 기록` 화면 조회 방식. `publish-receipt` 형식과 가져오기는 PostGen과 함께 정한다(명세 8장 M6 이후).
4. M0 측정에 근거한 기본 용량 프리셋 수치(방식은 8장 기록 시간 기반으로 결정), 캡처 주기·화면 변화 임계값, 이미지 포맷.
5. M1 내보내기에서 같은 이미지의 여러 발생을 어떤 이름·개수의 파일로 표현할지.

## 12. 첫 구현과 초기 제안의 차이

- 현재 코드의 저장 테이블은 sessions(`title` 열 추가), payloads, captures, projects, contents(`updated_at` 열 추가), content_captures, project_captures, publications, publication_captures, capture_gaps, settings다. M1의 콘텐츠별 순서와 캡션은 content_captures에, 콘텐츠 없이 프로젝트에 직접 보관한 장면은 project_captures에 저장한다. 열 추가는 시작 시 `PRAGMA table_info` 확인 뒤 `ALTER TABLE`로 처리하며 `user_version` 기반 마이그레이션 번호는 아직 쓰지 않는다. 이전 전역 선택 항목은 첫 시작 시 미분류 프로젝트의 `이전 콘텐츠 묶음` 초안으로 이전한다. 독립 ExclusionRule은 아직 없고 제외 규칙은 settings JSON에 둔다.
- 타임라인은 세션의 기록 시작·끝 시각으로 조회하고, 일시정지·재개는 같은 세션에 둔다. 정상 앱 종료 시 세션을 닫고, 비정상 종료 뒤 열린 세션은 다음 시작 때 마지막 캡처 시각으로 닫는다. 프로젝트와 콘텐츠는 촬영 전에 지정하지 않아도 된다.
- UI는 WPF이고 세션·캡처 후보 판단은 MainWindow 코드 비하인드에 있다. 도메인과 UI의 분리는 후속 리팩터링 대상이다.
- 캡처마다 WGC 세션을 새로 만들며 겹친 후보는 현재 조용히 건너뛴다. WGC 획득·픽셀 해시·용량 확인·파일/DB 저장은 UI 스레드 밖으로 이동했고, 앱이 뒤에 있는 동안 갤러리 전체 재바인딩을 미룬다. 캡처·저장·용량 실패의 갭은 기록하지만 바쁜 동안의 후보 누락은 기록하지 못한다. 유한 큐·썸네일 캐시는 아직 구현되지 않았다. 대량 자료와 실제 세션의 누락·성능을 계측한 뒤 보완한다.
- 픽셀 식별은 BGRA32 픽셀 SHA-256과 이미지 크기로 수행한다. 동일 해시의 전 바이트 재검사는 아직 없고, 시작 시 복구는 누락 파일과 고아 파일을 확인한다. 파일 내용 전체 검사는 후속 과제다.
- 현재 파일 내보내기는 순번별 PNG를 각각 복사하고 창 제목은 manifest에 넣지 않는다. 사용자 조작으로 생성한 별도 사본은 앱에서 원본을 삭제해도 유지된다.
