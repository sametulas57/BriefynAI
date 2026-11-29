using Hangfire;
using MeetingWeb.Data;
using MeetingWeb.Models;
using Microsoft.EntityFrameworkCore;

namespace MeetingWeb.Services
{
    public enum RetryStatus { NotFound, Reprocessing, Resummarizing, AlreadyRunning, NothingToRetry }

    // Caller has already passed IMeetingAccessService for the meeting.
    public interface IMeetingRetryService
    {
        Task<RetryStatus> RetryAsync(int meetingId);
    }

    public class MeetingRetryService : IMeetingRetryService
    {
        private readonly ApplicationDbContext _context;
        private readonly IAudioStorage _audioStorage;
        private readonly IBackgroundJobClient _backgroundJobClient;

        public MeetingRetryService(ApplicationDbContext context, IAudioStorage audioStorage, IBackgroundJobClient backgroundJobClient)
        {
            _context = context;
            _audioStorage = audioStorage;
            _backgroundJobClient = backgroundJobClient;
        }

        // --- FAULT TOLERANCE: RETRY MECHANISM ---
        public async Task<RetryStatus> RetryAsync(int meetingId)
        {
            var meeting = await _context.Meetings.Include(m => m.Transcript).FirstOrDefaultAsync(m => m.Id == meetingId);
            if (meeting == null) return RetryStatus.NotFound;

            // Recordings are deleted after a successful analysis and after the failed-retry window,
            // so only flip the state machine when there is actually something to re-process.
            string? absolutePath = string.IsNullOrEmpty(meeting.AudioFileName) ? null : _audioStorage.GetPath(meeting.AudioFileName);

            if (absolutePath != null && System.IO.File.Exists(absolutePath))
            {
                if (!await TryMarkProcessingAsync(meeting.Id)) return RetryStatus.AlreadyRunning;

                // Re-enqueue the AI pipeline job.
                _backgroundJobClient.Enqueue<IMeetingProcessor>(x => x.ProcessMeetingJob(meeting.Id));
                return RetryStatus.Reprocessing;
            }
            else if (!string.IsNullOrWhiteSpace(meeting.Transcript?.Text))
            {
                // Phase 2: the transcript is stored, so only the summary is generated again.
                if (!await TryMarkProcessingAsync(meeting.Id)) return RetryStatus.AlreadyRunning;

                _backgroundJobClient.Enqueue<IMeetingProcessor>(x => x.ResummarizeMeetingJob(meeting.Id));
                return RetryStatus.Resummarizing;
            }
            else
            {
                return RetryStatus.NothingToRetry;
            }
        }

        // Only a failed meeting can be retried, switched with one conditional update: when two retries arrive (double
        // click, two members), the first starts the job and the second is told it is already running.
        private async Task<bool> TryMarkProcessingAsync(int meetingId)
        {
            var started = await _context.Meetings
                .Where(m => m.Id == meetingId && m.Status == MeetingStatus.Failed)
                .ExecuteUpdateAsync(s => s.SetProperty(m => m.Status, MeetingStatus.Processing)
                    .SetProperty(m => m.FailureReason, (MeetingFailureReason?)null));
            if (started == 1) return true;

            return false;
        }
    }
}
