## 요구사항 ID

M1-10 (P1-1 B안, 2026-11-29 사람 결정)

## 사용자 문제와 범위

세션을 프로젝트에 일괄 연결하면 장면에 직접 보관 관계가 생겨, 발행 콘텐츠에 사용한 원본도 자동 정리 후보에서 영구 제외됐다.

## 확정 결정 / 설계 제안 / 미정

발행 콘텐츠에 들어간 장면은 프로젝트 직접 보관 관계가 있어도 그 관계만으로 원본을 보호하지 않는다. 콘텐츠 밖 직접 보관 장면과 미발행·미만료 콘텐츠 참조는 보호한다. 삭제 시작 용량과 발행 후 1개월 조건은 유지한다.

## 영향 문서·모듈

- `src/DevMemoir.App/Data/AppStore.cs`: `CleanupExpired` 후보 조건
- `src/DevMemoir.App/Data/StoreSelfTest.cs`: 저장 자체 점검
- `docs/product-spec-v0.3.md`: M1-10, 6장
- `docs/windows-implementation-v0.1.md`: 8장
- `docs/sdd/traceability.md`, `docs/implementation-status-2026-11-28.md`: 검증 기록

## 수용 조건과 검증 절차·결과

- 직접 보관 관계가 남은 발행 콘텐츠 장면은 발행 후 한 달이 지나고 사용량이 T를 초과하면 정리된다.
- 사용량이 T 이하이면 정리되지 않는다.
- 다른 미발행 콘텐츠가 공유하는 원본과 콘텐츠 밖 직접 보관 장면은 보존된다.
- 원본이 정리되어도 콘텐츠 및 직접 보관 관계는 남는다.
- `dotnet build DevMemoir.sln`: 통과, 경고 0·오류 0.
- Debug 실행 파일 `--self-test-store`: 통과 (`%TEMP%/devmemoir-store-check.json`의 `success: true`).
- `git diff --check`: 통과.

## 데이터·개인정보 영향

후보 판정만 변경한다. 정리 대상 원본은 기존 절차대로 삭제되며 장면·발행 참조는 유지된다. 원격 전송이나 스키마 변경은 없다.

## 미해결 결정

없음. 실제 개발 세션 자료와 UI 조작 검증은 M1 수용 시험에 남아 있다.
