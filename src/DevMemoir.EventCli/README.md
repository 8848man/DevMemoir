# devmemoir-event (M4 내부 실험)

`.NET 10`에서 `dotnet run --project src/DevMemoir.EventCli -- <command> ...`로 실행한다. 게시된 실행 파일 이름은 `devmemoir-event`다. 실행 중인 DevMemoir 앱의 현재 사용자 전용 명명 파이프에만 보낸다. 앱이 꺼져 있으면 종료 코드 3, 앱이 기록을 멈추거나 일시정지했거나 요청을 거부하면 1, 인수가 잘못되면 2다. 로컬 큐와 DB 직접 쓰기는 없다.

```text
devmemoir-event open --title "Synthetic issue" --kind problem --author agent:codex
devmemoir-event entry --event <id> --type hypothesis --assertion hypothesis --body "Cache may be stale" --author agent:codex
devmemoir-event result --event <id> --kind test --label "Synthetic test" --outcome pass --started-at 2026-12-02T00:00:00Z --ended-at 2026-12-02T00:00:02Z --passed 1 --failed 0 --author agent:codex
devmemoir-event link --event <id> --evidence-kind capture --evidence-id 1 --role repro --author agent:codex
```

`kind`: 사건에는 `problem|performance|change|other`, 결과에는 `build|test|run`. 항목 `type`: `observation|hypothesis|attempt|action|verification|note|evidence_missing`. `assertion`: `observed|hypothesis`(에이전트는 `user_confirmed`를 쓸 수 없음). 결과 `outcome`: `pass|fail|error|cancelled`. 증거 종류: `capture|capture_gap|run_result|vcs_ref`. 역할: `before|after|error|repro|attempt|verification|context`. `vcs_ref`는 커밋 해시만 받는다.

결과 보고는 관측 항목과 `confirmed` 자기 증거 링크를 함께 만든다. 일반 링크 제안은 `suggested`로만 저장한다. 사건과 장면을 읽는 CLI 명령은 없다. 인수의 글은 프로세스 명령줄에 잠시 노출될 수 있으므로 비밀값이나 화면 내용을 넣지 않는다. 저장 전 기본 가림은 보조 수단이며 완전하지 않다.
