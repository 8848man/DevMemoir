namespace DevMemoir.App;

// M4-10 wording shared by the enable confirmation and the always-visible privacy summary.
internal static class SessionIndexNotice
{
    internal const string Contents = "종료된 세션의 세션 id, 시작·끝 시각, 장면 수, 프로젝트(id와 선택 시 이름)";
    internal const string Excluded = "이미지·썸네일·이미지 키, 창 제목, 앱 이름, 촬영 트리거, 세션 제목, 캡션, 콘텐츠 제목, 사용 기록, 개발 사건, 기록 중인 세션";

    internal static string EnableConfirmation(string path, bool includeProjectNames) => $"""
        외부 도구용 세션 색인을 켤까요?

        DevMemoir가 아래 파일에 세션 목록을 쓰고, 세션이 끝나거나 관계·삭제가 바뀔 때마다 다시 씁니다. 이미 종료된 세션도 바로 담깁니다.
        파일: {path}

        담는 항목: {Contents}
        프로젝트 이름: {(includeProjectNames ? "포함" : "포함하지 않음(id만)")}
        담지 않는 항목: {Excluded}

        DevMemoir는 이 파일을 원격으로 보내지 않습니다. 다만 이 파일을 읽는 도구(예: AI 에이전트)에 작업 시각·장면 수·프로젝트 이름이 전달될 수 있습니다. 끄면 파일을 지웁니다.
        """;

    internal static string Summary(bool enabled, bool includeProjectNames, string path) => enabled
        ? $"외부 도구용 세션 색인: 켜짐 · {path} · 담는 항목: {Contents} · 프로젝트 이름 {(includeProjectNames ? "포함" : "제외")}"
        : "외부 도구용 세션 색인: 꺼짐 · 파일을 쓰지 않습니다.";
}
