using MeetingWeb.Models;
using MeetingWeb.Services;
using MeetingWeb.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace MeetingWeb.Tests.Features;

public class MeetingServicesTests : IAsyncLifetime
{
    private readonly BriefynFactory _app = new();

    public Task InitializeAsync() => _app.InitializeAsync();
    public Task DisposeAsync() { _app.Dispose(); return Task.CompletedTask; }

    [Fact]
    public async Task Point_over_500_characters_is_not_saved()
    {
        var before = _app.WithDb(db => db.MeetingPoints.Count(p => p.MeetingId == _app.Seed.MeetingA));
        using var scope = _app.Services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<IMeetingLinesService>();

        var result = await service.AddPointAsync(_app.Seed.AliceId, _app.Seed.MeetingA, MeetingPointKind.Topic, new string('a', 501));

        Assert.Equal(LineStatus.TooLong, result);
        Assert.Equal(before, _app.WithDb(db => db.MeetingPoints.Count(p => p.MeetingId == _app.Seed.MeetingA)));
    }

    [Fact]
    public async Task Comment_cannot_be_deleted_by_another_user()
    {
        using var scope = _app.Services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<IMeetingCommentService>();

        var result = await service.DeleteAsync(_app.Seed.CarolId, _app.Seed.CommentA);

        Assert.Equal(CommentStatus.NotOwner, result.Status);
        Assert.True(_app.WithDb(db => db.Comments.Any(c => c.Id == _app.Seed.CommentA)));
    }

    [Fact]
    public async Task Completed_meeting_without_audio_or_transcript_has_nothing_to_retry()
    {
        var meetingId = _app.WithDb(db =>
        {
            var meeting = new Meeting { WorkspaceId = _app.Seed.WorkspaceA, Status = MeetingStatus.Completed };
            db.Meetings.Add(meeting);
            db.SaveChanges();
            return meeting.Id;
        });
        using var scope = _app.Services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<IMeetingRetryService>();

        var result = await service.RetryAsync(meetingId);

        Assert.Equal(RetryStatus.NothingToRetry, result);
        Assert.Empty(_app.Jobs.Created);
    }
}
