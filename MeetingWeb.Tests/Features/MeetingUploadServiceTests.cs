using MeetingWeb.Models;
using MeetingWeb.Services;
using MeetingWeb.Tests.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace MeetingWeb.Tests.Features
{
    public class MeetingUploadServiceTests : IAsyncLifetime
    {
        private readonly BriefynFactory _app = new();
        public Task InitializeAsync() => _app.InitializeAsync();
        public Task DisposeAsync() { _app.Dispose(); return Task.CompletedTask; }

        private int CreateSeries(int workspaceId) => _app.WithDb(db =>
        {
            var series = new MeetingSeries { WorkspaceId = workspaceId, Name = "Haftalık toplantı" };
            db.MeetingSeries.Add(series);
            db.SaveChanges();
            return series.Id;
        });

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task Upload_creates_processing_meeting_and_enqueues_its_id(bool withSeries)
        {
            int? seriesId = withSeries ? CreateSeries(_app.Seed.WorkspaceA) : null;
            var count = _app.WithDb(db => db.Meetings.Count());
            using var stream = new MemoryStream(new byte[] { 1, 2, 3 });
            var file = new FormFile(stream, 0, stream.Length, "UploadFile", "toplanti.m4a");
            using var scope = _app.Services.CreateScope();
            var service = scope.ServiceProvider.GetRequiredService<IMeetingUploadService>();

            var result = await service.StartAsync(_app.Seed.CarolId, _app.Seed.WorkspaceA, seriesId, file);

            Assert.False(result.SeriesNotFound);
            Assert.NotNull(result.MeetingId);
            Assert.Equal(count + 1, _app.WithDb(db => db.Meetings.Count()));
            var meeting = _app.WithDb(db => db.Meetings.Single(m => m.Id == result.MeetingId));
            Assert.Equal("toplanti.m4a", meeting.Title);
            Assert.Equal(MeetingStatus.Processing, meeting.Status);
            Assert.Equal(MeetingSource.Upload, meeting.Source);
            Assert.Equal(seriesId, meeting.SeriesId);
            Assert.Equal(_app.Seed.WorkspaceA, meeting.WorkspaceId);
            Assert.Equal(_app.Seed.CarolId, meeting.CreatedByUserId);
            Assert.NotNull(meeting.AudioFileName);
            Assert.Equal(new byte[] { 1, 2, 3 }, await File.ReadAllBytesAsync(Path.Combine(_app.AudioRoot, meeting.AudioFileName)));
            Assert.Single(_app.Jobs.Created);
            Assert.Equal(1, _app.Jobs.CountFor("ProcessMeetingJob", args => args.Count == 1 && Equals(args[0], meeting.Id)));
        }

        [Fact]
        public async Task Other_workspaces_series_stores_nothing_and_enqueues_nothing()
        {
            var seriesId = CreateSeries(_app.Seed.WorkspaceB);
            var count = _app.WithDb(db => db.Meetings.Count());
            using var stream = new MemoryStream(new byte[] { 1, 2, 3 });
            var file = new FormFile(stream, 0, stream.Length, "UploadFile", "toplanti.m4a");
            using var scope = _app.Services.CreateScope();
            var service = scope.ServiceProvider.GetRequiredService<IMeetingUploadService>();

            var result = await service.StartAsync(_app.Seed.CarolId, _app.Seed.WorkspaceA, seriesId, file);

            Assert.True(result.SeriesNotFound);
            Assert.Null(result.MeetingId);
            Assert.Equal(count, _app.WithDb(db => db.Meetings.Count()));
            Assert.Empty(Directory.GetFiles(_app.AudioRoot));
            Assert.Empty(_app.Jobs.Created);
        }
    }
}
