using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Authorization;
using Hangfire;
using MeetingWeb.Data;
using MeetingWeb.Models;
using MeetingWeb.Services;

namespace MeetingWeb.Pages
{
    // SECURITY GATEWAY: Restrict access to authenticated users only.
    [Authorize]
    public class DetailsModel : PageModel
    {
        private readonly ApplicationDbContext _context;
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly IBackgroundJobClient _backgroundJobClient;
        private readonly IMeetingAccessService _access;
        private readonly IMeetingSeriesService _series;
        private readonly ISpeakerNamingService _speakerNaming;
        private readonly IMeetingCommentService _comments;
        private readonly IMeetingLinesService _lines;
        private readonly IMeetingRetryService _retry;

        // Constructor injection for required services.
        public DetailsModel(
            ApplicationDbContext context,
            UserManager<ApplicationUser> userManager,
            IBackgroundJobClient backgroundJobClient,
            IMeetingAccessService access, IMeetingSeriesService series, ISpeakerNamingService speakerNaming,
            IMeetingCommentService comments, IMeetingLinesService lines, IMeetingRetryService retry)
        {
            _comments = comments;
            _lines = lines;
            _retry = retry;
            _speakerNaming = speakerNaming;
            _series = series;
            _context = context;
            _userManager = userManager;
            _backgroundJobClient = backgroundJobClient;
            _access = access;
        }

        // AUTHORIZATION: every handler resolves access through the meeting's workspace, never the session.
        // Unauthorized requests get 404 so outsiders cannot even confirm that a meeting id exists.
        private Task<bool> CanAccessAsync(int meetingId) => _access.CanAccessMeetingAsync(_userManager.GetUserId(User), meetingId);

        // For page visits a dead-end 404 is unfriendly: send the user to the history list with an explanation.
        // The message is identical for "no access" and "does not exist", so outsiders still learn nothing.
        private IActionResult MeetingUnavailable()
        {
            TempData["ErrorMessage"] = "Bu özet seçili ekipte bulunamadı. Ekibinizin geçmiş özetlerini görüyorsunuz.";
            return RedirectToPage("/History");
        }

        public Meeting Meeting { get; set; } = default!;
        public List<SeriesSummary> AvailableSeries { get; private set; } = new();
        public MeetingSeries? CurrentSeries { get; private set; }
        public List<WorkspaceMember> WorkspaceMembers { get; set; } = new();
        public IReadOnlyList<SpeakerNamingService.SpeakerRow> SpeakerRows { get; private set; } = Array.Empty<SpeakerNamingService.SpeakerRow>();
        public List<Comment> Comments { get; set; } = new();

        // Data Transfer Object (DTO) to hold cached user metadata for UI rendering.
        public class UserProfileData
        {
            public string FullName { get; set; } = "";
            public string Initials { get; set; } = "";
            public string AvatarUrl { get; set; } = "";
        }

        // O(1) Lookup dictionary to prevent N+1 Database Query problems in the View.
        public Dictionary<string, UserProfileData> UserProfiles { get; set; } = new();

        // HTTP GET: Resolves the meeting data, state, and associated user contexts.
        public async Task<IActionResult> OnGetAsync(int? id)
        {
            if (id == null || !await CanAccessAsync(id.Value)) return MeetingUnavailable();

            // Eager load the core meeting entity, its summary lines, tasks and transcript.
            var meeting = await _context.Meetings
                .Include(m => m.Points)
                .Include(m => m.ActionItems)
                .Include(m => m.Transcript)
                .AsSplitQuery()
                .FirstOrDefaultAsync(m => m.Id == id);

            if (meeting == null) return MeetingUnavailable();
            Meeting = meeting;
            SpeakerRows = SpeakerNamingService.Rows(meeting.Transcript);
            AvailableSeries = await _series.ListAsync(_userManager.GetUserId(User), meeting.WorkspaceId);
            if (meeting.SeriesId != null) CurrentSeries = await _series.FindAsync(_userManager.GetUserId(User), meeting.SeriesId.Value);

            // Fetch the members of the meeting's own workspace for the sharing/collaboration module.
            WorkspaceMembers = await _context.WorkspaceMembers
                .Include(wu => wu.User)
                .Include(wu => wu.Title)
                .Where(wu => wu.WorkspaceId == meeting.WorkspaceId)
                .ToListAsync();

            // Eager load root comments, nested replies, and associated user reactions.
            Comments = await _context.Comments
                .Include(c => c.Reactions)
                .Include(c => c.Replies).ThenInclude(r => r.Reactions)
                .Where(c => c.MeetingId == id && c.ParentCommentId == null)
                .OrderByDescending(c => c.CreatedAtUtc)
                .AsSplitQuery()
                .ToListAsync();

            // --- BULK METADATA RESOLUTION PIPELINE ---
            // Everyone shown on the page: members, comment authors, authors of manual lines, assignees and completers
            // (who may have left the team since; their names are still shown).
            var allRelevantUserIds = WorkspaceMembers.Select(w => w.UserId)
                .Concat(Comments.Select(c => c.UserId))
                .Concat(Comments.SelectMany(c => c.Replies).Select(r => r.UserId))
                .Concat(Meeting.Points.Select(p => p.CreatedByUserId).OfType<string>())
                .Concat(Meeting.ActionItems.SelectMany(a => new[] { a.CreatedByUserId, a.AssigneeUserId, a.CompletedByUserId }).OfType<string>())
                .Distinct()
                .ToList();

            // A single batched query for names and photos.
            var users = await _context.Users
                .Where(u => allRelevantUserIds.Contains(u.Id))
                .Select(u => new { u.Id, u.FullName, u.AvatarFileName })
                .ToListAsync();

            foreach (var u in users)
            {
                var fullName = string.IsNullOrWhiteSpace(u.FullName) ? UserDisplay.UnknownName : u.FullName;
                UserProfiles[u.Id] = new UserProfileData { FullName = fullName, Initials = UserDisplay.Initials(fullName), AvatarUrl = UserDisplay.AvatarUrl(u.AvatarFileName) };
            }

            return Page();
        }

        public const int NewSeriesChoice = -1;

        public async Task<IActionResult> OnPostSetSeriesAsync(int meetingId, int? seriesId, string? newSeriesName)
        {
            if (!await CanAccessAsync(meetingId)) return MeetingUnavailable();
            var userId = _userManager.GetUserId(User);
            // "Yeni seri…" is its own choice, so a blank name is refused instead of reading as "Seri yok".
            if (seriesId == NewSeriesChoice)
            {
                var workspaceId = await _context.Meetings.Where(m => m.Id == meetingId).Select(m => m.WorkspaceId).SingleAsync();
                var created = await _series.CreateAsync(userId, workspaceId, newSeriesName);
                if (created == null)
                {
                    TempData["ErrorMessage"] = "Seri adı boş olamaz ve en çok 100 karakter olabilir.";
                    return RedirectToPage(new { id = meetingId });
                }
                seriesId = created.Id;
            }

            var result = await _series.SetMeetingSeriesAsync(userId, meetingId, seriesId);
            if (result == SeriesResult.NotFound) return MeetingUnavailable();
            return RedirectToPage(new { id = meetingId });
        }

        public async Task<IActionResult> OnPostNameSpeakersAsync(int meetingId, List<string> labels, List<string> names)
        {
            var result = await _speakerNaming.RenameAsync(_userManager.GetUserId(User), meetingId, labels, names);
            switch (result)
            {
                case SpeakerNamingResult.NotFound:
                    return MeetingUnavailable();
                case SpeakerNamingResult.Renamed:
                    TempData["StatusMessage"] = "Adlar kaydedildi.";
                    break;
                case SpeakerNamingResult.RenamedAndResummarizing:
                    TempData["StatusMessage"] = "Adlar kaydedildi. Özet bu adlarla yeniden hazırlanıyor; bittiğinde bu sayfa kendiliğinden yenilenir.";
                    break;
                case SpeakerNamingResult.NothingToRename:
                    TempData["ErrorMessage"] = "En az bir konuşmacıya ad yazın.";
                    break;
                case SpeakerNamingResult.InvalidName:
                    TempData["ErrorMessage"] = "Ad en çok 60 karakter olabilir ve iki nokta (:) içeremez.";
                    break;
                case SpeakerNamingResult.Busy:
                    TempData["StatusMessage"] = "Bu toplantı şu anda işleniyor. Bittikten sonra adları yeniden kaydedin.";
                    break;
            }
            return RedirectToPage(new { id = meetingId });
        }

        // --- FAULT TOLERANCE: RETRY MECHANISM ---
        public async Task<IActionResult> OnPostRetryProcessingAsync(int id)
        {
            if (!await CanAccessAsync(id)) return MeetingUnavailable();
            var result = await _retry.RetryAsync(id);
            switch (result)
            {
                case RetryStatus.NotFound:
                    return NotFound();
                case RetryStatus.Reprocessing:
                    TempData["StatusMessage"] = "Kayıt yeniden analiz ediliyor. Bittiğinde bu sayfa kendiliğinden yenilenir.";
                    break;
                case RetryStatus.Resummarizing:
                    TempData["StatusMessage"] = "Özet, kayıtlı dökümden yeniden hazırlanıyor. Bittiğinde bu sayfa kendiliğinden yenilenir.";
                    break;
                case RetryStatus.AlreadyRunning:
                    TempData["StatusMessage"] = "Bu toplantı zaten yeniden işleniyor. Bittiğinde bu sayfa kendiliğinden yenilenir.";
                    break;
                case RetryStatus.NothingToRetry:
                    TempData["ErrorMessage"] = "Sistemde ses dosyası bulunamadığı için işlem başlatılamadı.";
                    break;
            }
            return RedirectToPage(new { id });
        }

        // --- COLLABORATION & INTERACTION HANDLERS ---

        public async Task<IActionResult> OnPostAddCommentAsync(int meetingId, string content, int? parentCommentId)
        {
            var userId = _userManager.GetUserId(User);
            if (!await CanAccessAsync(meetingId)) return MeetingUnavailable();
            if (userId == null) return RedirectToPage(new { id = meetingId });

            var result = await _comments.AddAsync(userId, meetingId, content, parentCommentId);
            switch (result.Status)
            {
                case CommentStatus.Ignored:
                    return RedirectToPage(new { id = meetingId });
                case CommentStatus.TooLong:
                    TempData["ErrorMessage"] = $"Yorum en fazla {Comment.MaxContentLength} karakter olabilir.";
                    return RedirectToPage(new { id = meetingId });
                case CommentStatus.NotFound:
                    return MeetingUnavailable();
                case CommentStatus.Added:
                    // Track the newly created comment ID for UI highlighting.
                    TempData["NewCommentId"] = result.CommentId;
                    return Redirect($"{Url.Page("", new { id = meetingId })}#comment-{result.CommentId}");
                default:
                    throw new InvalidOperationException("Unexpected comment status.");
            }
        }

        public async Task<IActionResult> OnPostDeleteCommentAsync(int commentId, int meetingId)
        {
            var currentUserId = _userManager.GetUserId(User);
            if (!await _access.CanAccessCommentAsync(currentUserId, commentId)) return MeetingUnavailable();

            var result = await _comments.DeleteAsync(currentUserId, commentId);
            switch (result.Status)
            {
                case CommentStatus.NotFound:
                    return NotFound();
                case CommentStatus.NotOwner:
                    TempData["ErrorMessage"] = "Sadece kendi yorumlarınızı silebilirsiniz.";
                    return RedirectToPage(new { id = meetingId });
                case CommentStatus.Deleted:
                    TempData["StatusMessage"] = "Yorum başarıyla silindi.";
                    return Redirect($"{Url.Page("", new { id = meetingId })}#comments-section");
                default:
                    throw new InvalidOperationException("Unexpected comment status.");
            }
        }

        // AJAX Handler: Toggles Like/Dislike state asynchronously.
        public async Task<IActionResult> OnPostToggleReactionAsync(int commentId, bool isLike)
        {
            var userId = _userManager.GetUserId(User);
            if (userId == null) return new JsonResult(new { success = false });
            if (!await _access.CanAccessCommentAsync(userId, commentId)) return NotFound();

            var counts = await _comments.ToggleReactionAsync(userId, commentId, isLike);
            return new JsonResult(new { success = true, likes = counts.Likes, dislikes = counts.Dislikes });
        }

        // --- MANUAL METADATA INJECTION HANDLERS ---

        public Task<IActionResult> OnPostAddTopicAsync(int meetingId, string topic) => AddPointAsync(meetingId, MeetingPointKind.Topic, topic);

        public Task<IActionResult> OnPostAddDecisionAsync(int meetingId, string decision) => AddPointAsync(meetingId, MeetingPointKind.Decision, decision);

        public Task<IActionResult> OnPostAddPendingAsync(int meetingId, string pending) => AddPointAsync(meetingId, MeetingPointKind.Pending, pending);

        private async Task<IActionResult> AddPointAsync(int meetingId, MeetingPointKind kind, string text)
        {
            if (!await CanAccessAsync(meetingId)) return MeetingUnavailable();
            var userId = _userManager.GetUserId(User);
            if (userId == null) return RedirectToPage(new { id = meetingId });
            var result = await _lines.AddPointAsync(userId, meetingId, kind, text);
            if (result == LineStatus.TooLong)
                TempData["ErrorMessage"] = $"Bir satır en fazla {MeetingPoint.ManualTextMaxLength} karakter olabilir. Kaydedilmedi.";
            return RedirectToPage(new { id = meetingId });
        }

        public async Task<IActionResult> OnPostAddActionItemAsync(int meetingId, string actionText)
        {
            if (!await CanAccessAsync(meetingId)) return MeetingUnavailable();
            var userId = _userManager.GetUserId(User);
            if (userId == null) return RedirectToPage(new { id = meetingId });
            var result = await _lines.AddActionItemAsync(userId, meetingId, actionText);
            if (result == LineStatus.TooLong)
                TempData["ErrorMessage"] = $"Bir satır en fazla {ActionItem.ManualTextMaxLength} karakter olabilir. Kaydedilmedi.";
            return RedirectToPage(new { id = meetingId });
        }

        // AJAX Handler: Updates the completion status of a task without page reload.
        // done: the state the user asked for (the agenda only ever closes tasks); without it the task flips.
        public async Task<IActionResult> OnPostToggleTaskAsync(int taskId, bool? done)
        {
            if (!await _access.CanAccessActionItemAsync(_userManager.GetUserId(User), taskId)) return NotFound();
            var userId = _userManager.GetUserId(User);
            var result = await _lines.ToggleTaskAsync(userId, taskId, done);
            switch (result.Status)
            {
                case LineStatus.NotFound:
                    return new JsonResult(new { success = false });
                case LineStatus.Unchanged:
                    return new JsonResult(new { success = true, isDone = result.IsDone, completedBy = (string?)null });
                case LineStatus.Changed:
                    return new JsonResult(new { success = false, reload = true });
                case LineStatus.Saved:
                    return new JsonResult(new { success = true, isDone = result.IsDone, completedBy = result.CompletedBy });
                default:
                    throw new InvalidOperationException("Unexpected task status.");
            }
        }

        // Assigns a task to a member of the meeting's team, with an optional due date.
        // An empty assignee clears the assignment.
        public async Task<IActionResult> OnPostAssignActionAsync(int taskId, string? assigneeUserId, DateOnly? dueDate)
        {
            if (!await _access.CanAccessActionItemAsync(_userManager.GetUserId(User), taskId)) return MeetingUnavailable();

            var result = await _lines.AssignAsync(taskId, assigneeUserId, dueDate);
            var meetingId = result.MeetingId;
            switch (result.Status)
            {
                case LineStatus.Saved:
                    return string.IsNullOrEmpty(assigneeUserId)
                        ? AssignDone(meetingId, "Görevin ataması kaldırıldı.", null, null)
                        : AssignDone(meetingId, $"Görev atandı: {result.AssigneeName}.", result.AssigneeName, dueDate);
                case LineStatus.NotTeammate:
                    return AssignFailed(meetingId, "Görev yalnız bu toplantının ekibindeki birine atanabilir.");
                case LineStatus.Changed:
                    TempData["ErrorMessage"] = "Bu görev siz düzenlerken başka biri tarafından değiştirildi. Güncel hâli aşağıda; isterseniz tekrar deneyin.";
                    return AssignFailed(meetingId, null);
                default:
                    throw new InvalidOperationException("Unexpected assignment status.");
            }
        }

        // The page's script asks for a short answer, so saving one task leaves the choices made in other rows as they are;
        // a plain form post (no script) still reloads the page with the message on top.
        private bool WantsJson => Request.GetTypedHeaders().Accept.Any(a => a.MediaType == "application/json");

        private IActionResult AssignDone(int meetingId, string message, string? assignee, DateOnly? dueDate)
        {
            if (WantsJson)
                return new JsonResult(new { success = true, message, assignee, dueDate = dueDate?.ToString("d MMMM yyyy", DisplayTime.Culture) });
            TempData["StatusMessage"] = message;
            return RedirectToPage(new { id = meetingId });
        }

        // No message: someone else changed the task meanwhile (the handler left the explanation); the page reloads.
        private IActionResult AssignFailed(int meetingId, string? message)
        {
            if (WantsJson) return new JsonResult(new { success = false, message, reload = message == null });
            if (message != null) TempData["ErrorMessage"] = message;
            return RedirectToPage(new { id = meetingId });
        }

        // Hangfire Integration: Dispatches background jobs to transmit reports via email.
        public const int MaxExtraRecipients = ShareRecipients.MaxExtraRecipients;

        public async Task<IActionResult> OnPostShareAsync(int meetingId, List<string> selectedEmails, string? extraEmails)
        {
            if (!await CanAccessAsync(meetingId)) return MeetingUnavailable();

            // Validate extras before querying team addresses, preserving the early exits on invalid input.
            var result = ShareRecipients.Resolve([], extraEmails, []);
            if (result.Error is ShareRecipientsError.None or ShareRecipientsError.NoRecipients)
            {
                var memberEmails = await _context.WorkspaceMembers
                    .Where(wu => wu.Workspace.Meetings.Any(m => m.Id == meetingId))
                    .Select(wu => wu.User.Email)
                    .ToListAsync();
                result = ShareRecipients.Resolve(selectedEmails, extraEmails, memberEmails);
            }
            switch (result.Error)
            {
                case ShareRecipientsError.TooManyExtras:
                    TempData["ErrorMessage"] = $"Ekip dışından en fazla {MaxExtraRecipients} adres ekleyebilirsiniz. Rapor gönderilmedi.";
                    return RedirectToPage(new { id = meetingId });
                case ShareRecipientsError.InvalidExtras:
                    TempData["ErrorMessage"] = $"{string.Join(", ", result.InvalidExtras)} geçerli bir e-posta adresi değil. Düzeltip tekrar deneyin; rapor gönderilmedi.";
                    return RedirectToPage(new { id = meetingId });
                case ShareRecipientsError.NoRecipients:
                    TempData["ErrorMessage"] = "Raporu göndermek için en az bir kişi seçin ya da bir e-posta adresi yazın.";
                    return RedirectToPage(new { id = meetingId });
            }

            foreach (var email in result.Recipients)
            {
                var recipient = EmailService.ProtectRecipient(email);
                _backgroundJobClient.Enqueue<IEmailService>(x => x.SendMeetingSummaryAsync(meetingId, recipient));
            }
            TempData["StatusMessage"] = "Rapor e-postayla gönderiliyor. Birkaç dakika içinde seçtiğiniz kişilerin gelen kutusunda olur.";
            return RedirectToPage(new { id = meetingId });
        }
    }
}
