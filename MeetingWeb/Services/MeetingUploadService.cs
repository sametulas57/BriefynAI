using Hangfire;
using MeetingWeb.Data;
using MeetingWeb.Models;

namespace MeetingWeb.Services
{
    public record UploadStart(int? MeetingId, bool SeriesNotFound = false);

    public interface IMeetingUploadService
    {
        Task<UploadStart> StartAsync(string? userId, int workspaceId, int? seriesId, IFormFile file);
    }

    public class MeetingUploadService : IMeetingUploadService
    {
        private readonly ApplicationDbContext _context;
        private readonly IAudioStorage _audioStorage;
        private readonly IBackgroundJobClient _backgroundJobClient;
        private readonly IMeetingSeriesService _series;

        public MeetingUploadService(ApplicationDbContext context, IAudioStorage audioStorage,
            IBackgroundJobClient backgroundJobClient, IMeetingSeriesService series)
        {
            _context = context;
            _audioStorage = audioStorage;
            _backgroundJobClient = backgroundJobClient;
            _series = series;
        }

        public async Task<UploadStart> StartAsync(string? userId, int workspaceId, int? seriesId, IFormFile file)
        {
            if (seriesId != null && !await _series.BelongsToWorkspaceAsync(seriesId.Value, workspaceId))
                return new UploadStart(null, SeriesNotFound: true);

            // 3. PRIVATE STORAGE: the recording goes to a folder outside wwwroot and is deleted after analysis (S2).
            var storedName = await _audioStorage.SaveAsync(file);
            var draftMeeting = new Meeting
            {
                Title = file.FileName,
                WorkspaceId = workspaceId,
                Status = MeetingStatus.Processing,
                Source = MeetingSource.Upload,
                SeriesId = seriesId,
                AudioFileName = storedName,
                CreatedByUserId = userId
            };
            _context.Meetings.Add(draftMeeting);
            await _context.SaveChangesAsync();

            _backgroundJobClient.Enqueue<IMeetingProcessor>(processor => processor.ProcessMeetingJob(draftMeeting.Id));
            return new UploadStart(draftMeeting.Id);
        }
    }
}
