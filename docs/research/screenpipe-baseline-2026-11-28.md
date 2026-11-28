# Screenpipe 공개 기능 대조 기준 · 2026-11-28

이 문서는 공개 제품 기능을 비교하기 위한 목록이다. Screenpipe 소스나 문서를 DevMemoir 구현에 복사하지 않는다. 기능 대조와 라이선스 사실은 출시 전 다시 확인한다.

## 확인한 기준

- [공식 릴리스 목록](https://github.com/screenpipe/screenpipe/releases)의 최신 표시는 **Screenpipe App v2.7.175**, 2026-11-27 릴리스다. 앱과 CLI/MCP는 별도 버전을 가진다.
- 현재 [공식 라이선스](https://github.com/screenpipe/screenpipe/blob/main/LICENSE.md)는 Screenpipe Commercial License다. 저장소는 공개되어 있으나 현재 버전을 일반적인 MIT 오픈소스로 취급하면 안 된다. 라이선스 문구는 경쟁 제품에 해당 라이선스의 소프트웨어를 사용하는 행위를 별도 상업 라이선스 없이 금지하고, 과거 MIT로 배포된 버전은 그 당시 MIT 상태로 남는다고 밝힌다. DevMemoir는 어떤 버전의 코드도 가져오지 않는 독립 구현 경로를 유지한다.
- [공식 화면 검색 문서](https://docs.screenpipe.com/search-screen-history)는 이벤트 기반 캡처와 유휴 보완 캡처, 접근성 텍스트·OCR, 로컬 SQLite, 검색 API를 설명한다.

## 기능군별 DevMemoir 계획

| 공개 기능군 | DevMemoir 상태 | 계획 단계 |
|---|---|---|
| 화면 장면 이벤트/유휴 캡처 | 활성 창 WGC 엔진 구현, 실제 사용 환경 검증 필요 | M0–M1 |
| 타임라인·수동 제외·로컬 보관 | Windows MVP 앱에 기본 흐름 구현, 사용자 검증 필요 | M1 |
| 접근성 텍스트·OCR·검색 API | 미구현 | M6 이후 상세 분할 |
| 오디오/회의 기록·전사 | 미구현 | M6 이후 상세 분할 |
| AI 채팅·도구 연동/MCP | 미구현, DevMemoir의 콘텐츠 맥락 방향에 맞춰 별도 설계 | M6 이후 |
| 영상 MP4 내보내기 | 정지 장면 기반 영상 구성은 M3 목표, 실제 조작 영상은 별도 검토 | M3 이후 |

M0-G03의 기능군 목록과 독립 구현 경계는 이 문서로 시작한다. 최신 릴리스의 모든 세부 기능을 완전 대조했다는 의미는 아니다.
