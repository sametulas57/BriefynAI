using Hangfire;
using MeetingWeb.Data;
using MeetingWeb.Models;
using Microsoft.EntityFrameworkCore;

namespace MeetingWeb.Services
{
    public enum MeetingDeleteStatus { Deleted, NotOwner, NotFound }

    public interface IMeetingDeletionService
    {
        Task<MeetingDeleteStatus> DeleteAsync(string? userId, int? workspaceId, int meetingId);
    }

    public class MeetingDeletionService : IMeetingDeletionService
    {
        private readonly ApplicationDbContext _context;
        private readonly IAudioStorage _audioStorage;
        private readonly ICalendarSyncService _calendar;
        private readonly IBackgroundJobClient _backgroundJobClient;
        private readonly ILogger<MeetingDeletionService> _logger;

        public MeetingDeletionService(ApplicationDbContext context, IAudioStorage audioStorage,
            ICalendarSyncService calendar, IBackgroundJobClient backgroundJobClient, ILogger<MeetingDeletionService> logger)
        {
            _context = context;
            _audioStorage = audioStorage;
            _calendar = calendar;
            _backgroundJobClient = backgroundJobClient;
            _logger = logger;
        }

        public async Task<MeetingDeleteStatus> DeleteAsync(string? userId, int? workspaceId, int meetingId)
        {
            var isOwner = await _context.WorkspaceMembers
                .AnyAsync(wu => wu.UserId == userId && wu.WorkspaceId == workspaceId && wu.Role == WorkspaceRole.Owner);
            if (!isOwner) return MeetingDeleteStatus.NotOwner;

            var meeting = await _context.Meetings
                .FirstOrDefaultAsync(m => m.Id == meetingId && m.WorkspaceId == workspaceId);
            if (meeting == null) return MeetingDeleteStatus.NotFound;

            var invitedTaskIds = await _calendar.InvitedTaskIdsForMeetingAsync(meeting.Id);
            _context.Meetings.Remove(meeting);
            await _context.SaveChangesAsync();
            foreach (var taskId in invitedTaskIds) _backgroundJobClient.QueueCalendarSync(taskId, _logger);
            _audioStorage.Delete(meeting.AudioFileName);
            return MeetingDeleteStatus.Deleted;
        }
    }
}
