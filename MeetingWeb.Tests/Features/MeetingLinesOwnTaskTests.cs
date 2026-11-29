using MeetingWeb.Services;
using MeetingWeb.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace MeetingWeb.Tests.Features
{
    public class MeetingLinesOwnTaskTests : IAsyncLifetime
    {
        private readonly BriefynFactory _app = new();
        public Task InitializeAsync() => _app.InitializeAsync();
        public Task DisposeAsync() { _app.Dispose(); return Task.CompletedTask; }

        private void AssignTask() => _app.WithDb(db =>
        {
            db.ActionItems.Single(a => a.Id == _app.Seed.TaskA).AssigneeUserId = _app.Seed.CarolId;
            return db.SaveChanges();
        });

        [Fact]
        public async Task Own_task_can_be_completed_and_reopened()
        {
            AssignTask();
            using var scope = _app.Services.CreateScope();
            var service = scope.ServiceProvider.GetRequiredService<IMeetingLinesService>();
            var completed = await service.SetOwnTaskDoneAsync(_app.Seed.CarolId, _app.Seed.TaskA, true);
            Assert.Equal(LineStatus.Saved, completed.Status);
            Assert.True(completed.IsDone);
            Assert.Equal(_app.Seed.CarolId, _app.WithDb(db => db.ActionItems.Single(a => a.Id == _app.Seed.TaskA).CompletedByUserId));

            var reopened = await service.SetOwnTaskDoneAsync(_app.Seed.CarolId, _app.Seed.TaskA, false);
            Assert.Equal(LineStatus.Saved, reopened.Status);
            Assert.False(reopened.IsDone);
            Assert.Null(_app.WithDb(db => db.ActionItems.Single(a => a.Id == _app.Seed.TaskA).CompletedByUserId));
        }

        [Fact]
        public async Task Someone_elses_task_is_not_found_and_unchanged()
        {
            AssignTask();
            using var scope = _app.Services.CreateScope();
            var service = scope.ServiceProvider.GetRequiredService<IMeetingLinesService>();
            var result = await service.SetOwnTaskDoneAsync(_app.Seed.AliceId, _app.Seed.TaskA, true);
            Assert.Equal(LineStatus.NotFound, result.Status);
            Assert.Null(_app.WithDb(db => db.ActionItems.Single(a => a.Id == _app.Seed.TaskA).CompletedAtUtc));
        }

        [Fact]
        public async Task Former_members_task_is_not_found()
        {
            AssignTask();
            _app.WithDb(db =>
            {
                db.WorkspaceMembers.Remove(db.WorkspaceMembers.Single(m => m.WorkspaceId == _app.Seed.WorkspaceA && m.UserId == _app.Seed.CarolId));
                return db.SaveChanges();
            });
            using var scope = _app.Services.CreateScope();
            var service = scope.ServiceProvider.GetRequiredService<IMeetingLinesService>();
            var result = await service.SetOwnTaskDoneAsync(_app.Seed.CarolId, _app.Seed.TaskA, true);
            Assert.Equal(LineStatus.NotFound, result.Status);
            Assert.Null(_app.WithDb(db => db.ActionItems.Single(a => a.Id == _app.Seed.TaskA).CompletedAtUtc));
        }

        [Fact]
        public async Task Completed_task_keeps_original_completion_time_and_author()
        {
            AssignTask();
            var original = DateTime.UtcNow.AddDays(-1);
            _app.WithDb(db =>
            {
                var task = db.ActionItems.Single(a => a.Id == _app.Seed.TaskA);
                task.CompletedAtUtc = original;
                task.CompletedByUserId = _app.Seed.AliceId;
                return db.SaveChanges();
            });
            using var scope = _app.Services.CreateScope();
            var service = scope.ServiceProvider.GetRequiredService<IMeetingLinesService>();
            var result = await service.SetOwnTaskDoneAsync(_app.Seed.CarolId, _app.Seed.TaskA, true);
            Assert.Equal(LineStatus.Unchanged, result.Status);
            Assert.Equal(original, _app.WithDb(db => db.ActionItems.Single(a => a.Id == _app.Seed.TaskA).CompletedAtUtc));
            Assert.Equal(_app.Seed.AliceId, _app.WithDb(db => db.ActionItems.Single(a => a.Id == _app.Seed.TaskA).CompletedByUserId));
        }
    }
}
