using MeetingWeb.Services;
using MeetingWeb.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace MeetingWeb.Tests.Features
{
    public class MeetingDeletionServiceTests : IAsyncLifetime
    {
        private readonly BriefynFactory _app = new();
        public Task InitializeAsync() => _app.InitializeAsync();
        public Task DisposeAsync() { _app.Dispose(); return Task.CompletedTask; }

        [Fact]
        public async Task Owner_deletes_meeting_and_recording()
        {
            var path = Path.Combine(_app.AudioRoot, "test.m4a");
            await File.WriteAllBytesAsync(path, new byte[] { 1, 2, 3 });
            using var scope = _app.Services.CreateScope();
            var service = scope.ServiceProvider.GetRequiredService<IMeetingDeletionService>();

            var result = await service.DeleteAsync(_app.Seed.AliceId, _app.Seed.WorkspaceA, _app.Seed.MeetingA);

            Assert.Equal(MeetingDeleteStatus.Deleted, result);
            Assert.False(_app.WithDb(db => db.Meetings.Any(m => m.Id == _app.Seed.MeetingA)));
            Assert.False(File.Exists(path));
        }

        [Fact]
        public async Task Member_cannot_delete_meeting()
        {
            using var scope = _app.Services.CreateScope();
            var service = scope.ServiceProvider.GetRequiredService<IMeetingDeletionService>();

            var result = await service.DeleteAsync(_app.Seed.CarolId, _app.Seed.WorkspaceA, _app.Seed.MeetingA);

            Assert.Equal(MeetingDeleteStatus.NotOwner, result);
            Assert.True(_app.WithDb(db => db.Meetings.Any(m => m.Id == _app.Seed.MeetingA)));
        }

        [Fact]
        public async Task Other_workspaces_meeting_is_not_found()
        {
            using var scope = _app.Services.CreateScope();
            var service = scope.ServiceProvider.GetRequiredService<IMeetingDeletionService>();

            var result = await service.DeleteAsync(_app.Seed.AliceId, _app.Seed.WorkspaceA, _app.Seed.MeetingB);

            Assert.Equal(MeetingDeleteStatus.NotFound, result);
            Assert.True(_app.WithDb(db => db.Meetings.Any(m => m.Id == _app.Seed.MeetingB)));
        }
    }
}
