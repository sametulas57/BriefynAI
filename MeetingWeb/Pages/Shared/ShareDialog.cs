using MeetingWeb.Models;

namespace MeetingWeb.Pages.Shared;

// What the e-mail dialog (_ShareDialog) shows on the meeting page and the series page. The form posts to Handler on
// the current page; MeetingId, when given, is sent as the meetingId field.
public sealed record ShareDialog(string Title, string Intro, string Handler, IReadOnlyList<WorkspaceMember> Members, int? MeetingId = null);
