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
```

- 활성 창 변경: [`EVENT_SYSTEM_FOREGROUND`](https://learn.microsoft.com/en-us/windows/win32/winauto/event-constants)을 [`SetWinEventHook`](https://learn.microsoft.com/en-us/windows/win32/winauto/registering-a-hook-function)으로 받는다. 변경한 창이 제외 대상이면 프레임 취득·저장을 멈춘다.
- 클릭·스크롤·입력 활동: [Raw Input](https://learn.microsoft.com/en-us/windows/win32/inputdev/about-raw-input)으로 종류와 마지막 시각만 메모리에서 집계한다. 키 코드, 문자, 마우스 좌표, 클립보드는 저장하지 않는다. 화면 변화 판정 후에만 클릭 후보를 저장한다.
- 유휴 확인: [GetLastInputInfo](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-getlastinputinfo)로 입력 유휴 상태를 판단하고 주기적으로 최신 프레임을 후보로 보낸다. 화면이 같아도 발생 레코드를 만든다. 주기는 M0 계측값으로 결정한다.
- 이벤트가 짧게 몰리면 시간 창으로 묶어 후보를 만든다. 이 경우에도 실제 촬영의 트리거 집합은 레코드에 남긴다. 타이밍 수치는 아직 확정하지 않는다.
- M1에서는 유사 이미지 판정과 n회 반복 알림을 구현하지 않는다. **정확히 같은 픽셀 데이터의 저장 파일 공유**는 M1에 필요하다.
- 사용자의 지속 기록 선택은 앱 설정에 남긴다. 앱이 다시 열릴 때 이전 상태가 Recording이고 Windows가 허용하면 캡처를 재개한다. 사용자가 Off 또는 Paused로 바꿨다면 그 선택을 유지한다. OS 접근이 거부되면 재허용 안내와 `CaptureGap`을 남기고 기록하지 않는다. 앱은 OS 권한을 자체 설정만으로 보장한다고 표시하지 않는다.

## 5. 캡처 처리 순서

1. 세션 상태, 활성 창의 제외 규칙, 남은 용량을 확인한다. 제외 상태에서는 프레임을 저장하거나 캡처 이미지 해시를 계산하지 않는다.
2. Windows.Graphics.Capture의 최신 프레임에서 유효 콘텐츠 영역을 추출한다. 크기 변경·장치 손실 시 프레임 풀을 재생성한다. 프레임 처리·인코딩은 UI 스레드 밖에서 한다. [공식 캡처 가이드](https://learn.microsoft.com/en-us/windows/apps/develop/media-authoring-processing/screen-capture) 참고.
3. 픽셀 형식·크기·색 공간을 정규화하고 SHA-256을 계산한다. 동일 해시가 있으면 픽셀 동등성을 재확인하고 기존 `ImagePayload`를 참조한다. 같은 장면이어도 모든 캡처 시각에 별도 `CaptureOccurrence`를 만든다.
4. 새 이미지라면 같은 볼륨의 임시 파일에 인코딩하고 디스크 flush 후 콘텐츠 주소 경로로 이동한다. 그 뒤 DB 트랜잭션에서 payload와 occurrence를 함께 기록한다. DB 커밋이 실패하면 최종 경로의 파일이 고아 파일이 될 수 있다. 즉시 정리 가능하면 정리하고, 그렇지 않으면 앱 시작 시 DB 복구 후 고아 파일을 찾아 정리한다.
5. 썸네일은 재생성 가능한 캐시다. 원본 파일·발생 기록이 데이터 원본이다.

픽셀 해시와 압축 파일 해시는 다르다. 동일성은 원본 픽셀 기준으로 정의하고, 압축 포맷 선택이 바뀌어도 발생 기록이 합쳐지지 않도록 한다. M2의 유사도 그룹은 이 동일성 저장 로직과 별개다. 지문·묶음 규칙·반복 알림의 상세 제안은 [M2 유사 이미지 묶음·반복 알림 설계안](ux/m2-similar-groups-repeat-alert-v0.1.md)에 있다(미결정).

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

- 모든 시간은 UTC로 저장하고 UI에서 현지 시간대로 표시한다. 원본 캡처 시각과 사용자가 입력한 발행 날짜는 구분한다.
- `ImagePayload.pixel_hash`와 픽셀 규격에 유니크 제약을 둔다. `CaptureOccurrence`는 중복 화면이라도 유니크하게 남는다. 삭제 시 참조 카운트가 0인 페이로드만 제거한다.
- 사용자가 묶음의 발행일·링크·제목 키워드를 기록한다. 이미지 파일을 삭제한 뒤에도 발행 참조와 발생 시각은 조회할 수 있게 남긴다. 원본이 없는 occurrence는 상태를 `image_deleted`로 표시하고 파일을 찾는 UI 동작을 막는다.
- `Settings`는 앱의 지속 기록 의사(`recording_enabled`), 일시정지 상태, 자료 삭제 시작 용량(`cleanup_start_bytes`), 최대 자료 용량(`hard_cap_bytes`)을 보관한다. OS 접근 상태는 별도로 확인하며 저장된 설정을 실제 권한으로 간주하지 않는다.
- M1에서 `Project`와 프로젝트 하위 `Content`, `ContentCapture(content_id, occurrence_id, sort_order, caption)`를 추가한다. 하나의 발생을 여러 콘텐츠에서 참조하되 파일은 복제하지 않는다. M2에서는 `Task`, 관계 보정, `SimilarityGroup`·`SimilarityMember`, 날짜별 갤러리를 추가한다.
- 캡처 파일과 DB를 함께 다루므로 트랜잭션과 시작 시 복구 절차가 필요하다. [Microsoft.Data.Sqlite 트랜잭션](https://learn.microsoft.com/en-us/dotnet/standard/data/sqlite/transactions)과 [SQLite WAL](https://www.sqlite.org/wal.html)을 참고하되 실제 모드는 로컬 저장소 성능 테스트로 선택한다.

### M4 개발 사건 기록 내부 실험

`dev_events`는 세션 하나가 소유하고, `dev_event_entries`는 사건이 소유하는 덧붙이기 전용 타임라인이다. 각 항목에 `assertion`(`observed`·`user_confirmed`·`hypothesis`)과 `author`를 분리한다. `dev_event_evidence`는 장면·공백·실행 결과·커밋 해시를 복사하지 않고 참조한다. 에이전트 링크는 `suggested`, 직접 보고한 실행 결과의 자기 링크만 `confirmed`다. `run_results`는 사건이 소유한다. 로그 구간·지표·AI 요약은 이 실험에 포함하지 않는다.

앱의 현재 사용자 전용 명명 파이프에만 `devmemoir-event`가 연결한다. 쓰기 명령은 사건 열기·항목 추가·결과 보고·링크 제안 네 가지다. 앱이 꺼져 있거나 기록이 멈춤·일시정지이면 실패 코드로 종료하고 큐나 DB 직접 쓰기는 없다. 저장은 UI 스레드 밖에서 기존 WAL·`synchronous=FULL` 연결을 이용한다. 장면 또는 세션 삭제 시 다른 사건의 증거 링크를 끊고 `evidence_missing` 항목을 남긴다. 세션 소유 사건은 같은 삭제 트랜잭션에서 지운다. `capture_gaps`의 끝 시각이 아직 없으므로 구간 자동 링크 제안은 후속 작업이다.

## 7. 수동 제외와 데이터 보호

- M1 수동 제외는 실행 파일 이름의 대소문자 무시 완전 일치와 창 제목 문구의 대소문자 무시 부분 일치를 사용한다. 캡처 후보와 저장 직전에 규칙을 적용한다. 저장 직전 같은 전경 창 핸들의 현재 제목·프로세스를 다시 읽고, 후보 시점 또는 저장 시점 중 하나라도 제외되면 프레임을 버린다. 저장할 때는 현재 제목·프로세스를 메타데이터에 쓴다. 창 제목 규칙은 로컬에만 두고 오류 로그·내보내기에는 기본 포함하지 않는다.
- 녹화 중 상태와 제외/일시정지 상태를 UI에서 항상 표시한다. 시스템 캡처 표시를 숨기려는 권한 요청은 MVP에 넣지 않는다.
- 키 내용, 클립보드, 파일 전문, 브라우저 URL, 네트워크 응답은 수집하지 않는다. 입력 활동은 타이밍 신호로만 사용한다.
- AI API는 M1/M2에 없으며 기본 Off다. 도입 시 전송 필드 미리보기, 명시 허용, 철회, 기록을 별도 설계한다.
- 사용자가 캡처를 직접 삭제하면 발생 기록을 제거하거나 기록만 남기도록 선택한 삭제 범위를 적용하고, 다른 발생이 참조하지 않는 이미지 파일만 지운다. 내보낸 파일은 앱 저장소 밖의 별도 사본이므로 삭제 화면에 그 사실을 알린다.

## 8. 용량과 보관

- 사용량 계산은 이미지 원본과 DB·썸네일·임시 파일을 대상으로 한다. 두 사용자 설정은 `0 < cleanup_start_bytes < hard_cap_bytes`를 만족해야 한다. 기본 프리셋 수치는 M0 샘플 세션의 시간당 데이터량으로 정하고 사용자가 확장할 수 있게 한다.
- 미발행 원본은 수동 삭제 전까지 자동 삭제하지 않는다. 발행일이 기록된 묶음의 원본은 발행일에서 달력상 1개월이 지나야 자동 삭제 후보가 된다. 여러 묶음이 한 발생/이미지를 공유하면 모든 참조가 발행·만료되어야 후보가 된다. 미발행 참조가 하나라도 있으면 후보에서 제외한다.
- `CleanupExpired`는 발행 콘텐츠에 속한 장면의 `project_captures` 직접 보관 관계를 만료 차단 사유로 보지 않는다. 콘텐츠 밖에서 직접 보관한 장면은 계속 보호한다. 같은 페이로드를 공유하는 다른 발생의 미발행·미만료 참조는 여전히 원본을 보호한다.
- 사용량이 삭제 시작 용량 `T`를 **초과할 때만** 만료된 발행 원본부터 자동 삭제 절차를 실행한다. `T` 이하가 되거나 후보가 떨어질 때 멈춘다. 만료만으로 삭제하지 않는다. 사용자의 직접 삭제는 용량과 관계없이 별도 요청으로 처리한다.
- 후보가 부족해 최대 용량 `H`에 도달하면 캡처를 일시정지하고 상한 확장·직접 삭제를 안내한다. 삭제를 위해 미발행 원본을 자동으로 지우지 않는다. 사용량이 `T`와 `H` 사이면 후보가 없어도 경고를 표시하며 계속 기록할 수 있다.
- 자동 원본 삭제는 먼저 DB 트랜잭션에서 해당 occurrence의 이미지 참조를 해제하고 발행 참조·시각을 유지한다. 참조가 0이 된 payload 파일을 이후 삭제한다. 중단 시 남은 파일은 다음 시작의 고아 파일 정리에서 처리한다. 발행 링크 또는 제목 키워드로 콘텐츠를 조회하는 UI는 남긴다.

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

다른 도구(PostGen 등)로 넘기는 묶음 형식은 이 manifest를 넓힌 [`capture-bundle` 계약 v0.1](integrations/capture-bundle-contract-v0.1.md)에서 정한다(결정 D1–D7 확정 2026-11-30: 저장소 정보 `source`는 기본 제외·옵션 선택 시 포함, 구현은 PostGen 가져오기 설계와 함께). 미구현이며 현재 내보내기는 `devmemoir-v2` 그대로다.

Windows 이미지 클립보드는 [Microsoft의 클립보드 형식 문서](https://learn.microsoft.com/en-us/windows/win32/dataxchg/clipboard-formats)를 기준으로 구현하고, 블로그 편집기에서 실제 붙여넣기 결과를 M1 수용 시험에 포함한다. 영상 렌더러의 라이선스·배포 방식과 출력 품질은 M3 착수 전에 결정한다.

## 10. 구현 순서와 검증

| 순서 | 구현 묶음 | 검증 증거 |
|---|---|---|
| 0 | M0 캡처·권한 스파이크와 실제 세션 샘플 | 캡처 성공/실패 목록, 저장량·CPU, 제외 테스트 |
| 1 | 도메인·DB·파일 저장과 앱 시작 복구 | 동일 화면 3회 → occurrence 3건/payload 1건, 파일 이동·DB 커밋 경계의 강제 종료 뒤 복구 |
| 2 | 세션 상태·입력 활동·캡처 스케줄러 | 전환/클릭 변화/입력 정지/유휴 각각의 기록, 제외 중 0건 |
| 3 | 타임라인·상세·삭제·용량·권한 상태 | 허용 유지와 OS 철회, T 초과 시 만료 자료만 삭제, H 도달 시 경고와 일시정지 |
| 4 | 콘텐츠 묶음·이미지 클립보드·보조 내보내기 | 실제 편집기에 이미지 붙여넣기, 이미지와 manifest로도 콘텐츠 한 편 제작 |
| 5 | M2 관계·가상 갤러리·유사 그룹·반복 알림 | 다대다 원본 공유, 유사 원본 보존, 반복 발생 시각 보존 |

첫 구현은 자체 테스트 창의 WGC 캡처와 합성 저장 자료로 기술 가능성을 확인했다. 일반 개발 세션의 API·프레임 비용·프라이버시 전제는 여전히 M0 검증 대상이다. 수치 목표는 실제 측정 뒤 설정한다.

## 11. 이 설계에서 남은 결정

1. 활성 창 캡처의 실제 OS 접근 유지·전환 동작과 선택한 창 대체 흐름의 사용성.
2. 사용자가 제외할 수 있는 단위와 기본 제외값. 자동 민감 정보 판정은 후속 AI 단계로 남긴다.
3. 발행일·링크·제목 키워드 입력 UI와 원본 삭제 뒤 발행 콘텐츠 조회 방식.
4. M0 측정에 근거한 기본 용량 프리셋, 캡처 주기·화면 변화 임계값, 이미지 포맷.
5. M1 내보내기에서 같은 이미지의 여러 발생을 어떤 이름·개수의 파일로 표현할지.

## 12. 첫 구현과 초기 제안의 차이

- 현재 코드의 저장 테이블은 sessions(`title` 열 추가), payloads, captures, projects, contents(`updated_at` 열 추가), content_captures, project_captures, publications, publication_captures, capture_gaps, settings다. M1의 콘텐츠별 순서와 캡션은 content_captures에, 콘텐츠 없이 프로젝트에 직접 보관한 장면은 project_captures에 저장한다. 열 추가는 시작 시 `PRAGMA table_info` 확인 뒤 `ALTER TABLE`로 처리하며 `user_version` 기반 마이그레이션 번호는 아직 쓰지 않는다. 이전 전역 선택 항목은 첫 시작 시 미분류 프로젝트의 `이전 콘텐츠 묶음` 초안으로 이전한다. 독립 ExclusionRule은 아직 없고 제외 규칙은 settings JSON에 둔다.
- 타임라인은 세션의 기록 시작·끝 시각으로 조회하고, 일시정지·재개는 같은 세션에 둔다. 정상 앱 종료 시 세션을 닫고, 비정상 종료 뒤 열린 세션은 다음 시작 때 마지막 캡처 시각으로 닫는다. 프로젝트와 콘텐츠는 촬영 전에 지정하지 않아도 된다.
- UI는 WPF이고 세션·캡처 후보 판단은 MainWindow 코드 비하인드에 있다. 도메인과 UI의 분리는 후속 리팩터링 대상이다.
- 캡처마다 WGC 세션을 새로 만들며 겹친 후보는 현재 조용히 건너뛴다. WGC 획득·픽셀 해시·용량 확인·파일/DB 저장은 UI 스레드 밖으로 이동했고, 앱이 뒤에 있는 동안 갤러리 전체 재바인딩을 미룬다. 캡처·저장·용량 실패의 갭은 기록하지만 바쁜 동안의 후보 누락은 기록하지 못한다. 유한 큐·썸네일 캐시는 아직 구현되지 않았다. 대량 자료와 실제 세션의 누락·성능을 계측한 뒤 보완한다.
- 픽셀 식별은 BGRA32 픽셀 SHA-256과 이미지 크기로 수행한다. 동일 해시의 전 바이트 재검사는 아직 없고, 시작 시 복구는 누락 파일과 고아 파일을 확인한다. 파일 내용 전체 검사는 후속 과제다.
- 현재 파일 내보내기는 순번별 PNG를 각각 복사하고 창 제목은 manifest에 넣지 않는다. 사용자 조작으로 생성한 별도 사본은 앱에서 원본을 삭제해도 유지된다.
