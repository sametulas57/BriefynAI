using Hangfire;
using MeetingWeb.Data;
using MeetingWeb.Models;
using Microsoft.EntityFrameworkCore;

namespace MeetingWeb.Services
{
    public enum LineStatus { Saved, Ignored, TooLong, NotFound, NotTeammate, Changed, Unchanged }
    public record TaskToggleResult(LineStatus Status, bool IsDone = false, string? CompletedBy = null);
    public record TaskAssignResult(LineStatus Status, string? AssigneeName = null, int MeetingId = 0);

    // Hand-written lines and tasks on a meeting. Caller has already passed IMeetingAccessService.
    public interface IMeetingLinesService
    {
        Task<LineStatus> AddPointAsync(string userId, int meetingId, MeetingPointKind kind, string? text);
        Task<LineStatus> AddActionItemAsync(string userId, int meetingId, string? text);
        Task<TaskToggleResult> ToggleTaskAsync(string? userId, int taskId, bool? done);
        Task<TaskToggleResult> SetOwnTaskDoneAsync(string? userId, int taskId, bool done);
        Task<TaskAssignResult> AssignAsync(int taskId, string? assigneeUserId, DateOnly? dueDate);
    }

    public class MeetingLinesService : IMeetingLinesService
    {
        private readonly ApplicationDbContext _context;
        private readonly IBackgroundJobClient _backgroundJobClient;
        private readonly ILogger<MeetingLinesService> _logger;

        public MeetingLinesService(ApplicationDbContext context, IBackgroundJobClient backgroundJobClient, ILogger<MeetingLinesService> logger)
        {
            _context = context;
            _backgroundJobClient = backgroundJobClient;
            _logger = logger;
        }

        // A manual line is its own row, so it never races with a summary being regenerated.
        public async Task<LineStatus> AddPointAsync(string userId, int meetingId, MeetingPointKind kind, string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return LineStatus.Ignored;
            if (text.Length > MeetingPoint.ManualTextMaxLength) return LineStatus.TooLong;

            var nextOrder = await _context.MeetingPoints
                .Where(p => p.MeetingId == meetingId && p.Kind == kind && p.Source == EntrySource.Manual)
                .Select(p => (int?)p.SortOrder).MaxAsync() + 1 ?? 0;
            _context.MeetingPoints.Add(new MeetingPoint
            {
                MeetingId = meetingId,
                Kind = kind,
                Text = text,
                Source = EntrySource.Manual,
                CreatedByUserId = userId,
                SortOrder = nextOrder
            });
            await _context.SaveChangesAsync();
            return LineStatus.Saved;
        }

        public async Task<LineStatus> AddActionItemAsync(string userId, int meetingId, string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return LineStatus.Ignored;
            if (text.Length > ActionItem.ManualTextMaxLength) return LineStatus.TooLong;

            var nextOrder = await _context.ActionItems
                .Where(a => a.MeetingId == meetingId)
                .Select(a => (int?)a.SortOrder).MaxAsync() + 1 ?? 0;
            _context.ActionItems.Add(new ActionItem
            {
                MeetingId = meetingId,
                Text = text,
                Source = EntrySource.Manual,
                CreatedByUserId = userId,
                SortOrder = nextOrder
            });
            await _context.SaveChangesAsync();
            return LineStatus.Saved;
        }

        // AJAX Handler: Updates the completion status of a task without page reload.
        // done: the state the user asked for (the agenda only ever closes tasks); without it the task flips.
        public async Task<TaskToggleResult> ToggleTaskAsync(string? userId, int taskId, bool? done)
        {
            var task = await _context.ActionItems.FindAsync(taskId);
            return task == null
                ? new TaskToggleResult(LineStatus.NotFound)
                : await ApplyDoneAsync(task, userId, done ?? !task.IsDone);
        }

        // Tasks assigned to the user in meetings of teams they are still a member of.
        public static IQueryable<ActionItem> AssignedToMember(ApplicationDbContext context, string? userId) =>
            context.ActionItems.Where(a =>
                userId != null &&
                a.AssigneeUserId == userId &&
                context.WorkspaceMembers.Any(wu => wu.WorkspaceId == a.Meeting!.WorkspaceId && wu.UserId == userId));

        public async Task<TaskToggleResult> SetOwnTaskDoneAsync(string? userId, int taskId, bool done)
        {
            var task = await AssignedToMember(_context, userId).FirstOrDefaultAsync(a => a.Id == taskId);
            return task == null
                ? new TaskToggleResult(LineStatus.NotFound)
                : await ApplyDoneAsync(task, userId, done);
        }

        private async Task<TaskToggleResult> ApplyDoneAsync(ActionItem task, string? userId, bool target)
        {
            if (target == task.IsDone) return new TaskToggleResult(LineStatus.Unchanged, task.IsDone);
            task.SetDone(target, userId);
            try
            {
                await _context.SaveChangesAsync();
                _backgroundJobClient.QueueCalendarSync(task.Id, _logger);
            }
            catch (DbUpdateConcurrencyException)
            {
                // Someone changed the task at the same moment; the page reloads to show their change.
                return new TaskToggleResult(LineStatus.Changed);
            }

            var completedBy = task.IsDone ? await FullNameAsync(userId) : null;
            return new TaskToggleResult(LineStatus.Saved, task.IsDone, completedBy);
        }

        private async Task<string> FullNameAsync(string? userId) =>
            await _context.Users
                .Where(u => u.Id == userId)
                .Select(u => u.FullName)
                .FirstOrDefaultAsync() is { Length: > 0 } name ? name : UserDisplay.UnknownName;

        // Assigns a task to a member of the meeting's team, with an optional due date.
        // An empty assignee clears the assignment.
        public async Task<TaskAssignResult> AssignAsync(int taskId, string? assigneeUserId, DateOnly? dueDate)
        {
            var task = await _context.ActionItems
                .Include(a => a.Meeting)
                .FirstAsync(a => a.Id == taskId);
            var meetingId = task.MeetingId;

            if (string.IsNullOrEmpty(assigneeUserId))
            {
                task.AssigneeUserId = null;
                task.DueDate = null;
                if (!await TrySaveTaskAsync()) return new TaskAssignResult(LineStatus.Changed, MeetingId: meetingId);
                _backgroundJobClient.QueueCalendarSync(taskId, _logger);
                return new TaskAssignResult(LineStatus.Saved, MeetingId: meetingId);
            }

            var isTeammate = await _context.WorkspaceMembers
                .AnyAsync(wu => wu.WorkspaceId == task.Meeting!.WorkspaceId && wu.UserId == assigneeUserId);
            if (!isTeammate) return new TaskAssignResult(LineStatus.NotTeammate, MeetingId: meetingId);

            task.AssigneeUserId = assigneeUserId;
            task.DueDate = dueDate;
            if (!await TrySaveTaskAsync()) return new TaskAssignResult(LineStatus.Changed, MeetingId: meetingId);
            _backgroundJobClient.QueueCalendarSync(taskId, _logger);

            var assignee = await FullNameAsync(assigneeUserId);
            return new TaskAssignResult(LineStatus.Saved, assignee, meetingId);
        }

        // RowVersion: when someone else changed the task meanwhile, nothing is overwritten and the user is told why.
        private async Task<bool> TrySaveTaskAsync()
        {
            try
            {
                await _context.SaveChangesAsync();
                return true;
            }
            catch (DbUpdateConcurrencyException)
            {
                return false;
            }
        }
    }
}
