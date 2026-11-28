using System.Net;
using MeetingWeb.Models;
using MeetingWeb.Tests.Infrastructure;

namespace MeetingWeb.Tests.Features;

public class HistorySearchTests : IAsyncLifetime
{
    private readonly BriefynFactory _app = new();

    public Task InitializeAsync() => _app.InitializeAsync();
    public Task DisposeAsync() { _app.Dispose(); return Task.CompletedTask; }

    [Theory]
    [InlineData("İstanbul toplantısı", "istanbul")]
    [InlineData("IŞIK projesi", "ışık")]
    [InlineData("ihale planı", "İHALE")]
    [InlineData("İstanbul toplantısı", "  istanbul  ")]
    public async Task History_search_matches_Turkish_letters(string title, string query)
    {
        var meetingTitle = $"{title} {Guid.NewGuid():N}";
        _app.WithDb(db =>
        {
            db.Meetings.Add(new Meeting
            {
                WorkspaceId = _app.Seed.WorkspaceA,
                Title = meetingTitle,
                Status = MeetingStatus.Failed
            });
            return db.SaveChanges();
        });
        using var alice = _app.ClientFor(_app.Seed.AliceId);

        using var response = await alice.GetAsync($"/History?SearchString={Uri.EscapeDataString(query)}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains(meetingTitle, WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync()));
    }

    [Fact]
    public async Task History_search_finds_topic_matches_and_excludes_unmatched_titles()
    {
        var unmatchedTitle = $"Ankara toplantısı {Guid.NewGuid():N}";
        var topicMatchTitle = $"Şube toplantısı {Guid.NewGuid():N}";
        _app.WithDb(db =>
        {
            db.Meetings.AddRange(
                new Meeting { WorkspaceId = _app.Seed.WorkspaceA, Title = unmatchedTitle, Status = MeetingStatus.Failed },
                new Meeting
                {
                    WorkspaceId = _app.Seed.WorkspaceA,
                    Title = topicMatchTitle,
                    Status = MeetingStatus.Failed,
                    Points = new() { new() { Kind = MeetingPointKind.Topic, Text = "İzmir şubesi" } }
                });
            return db.SaveChanges();
        });
        using var alice = _app.ClientFor(_app.Seed.AliceId);

        using var response = await alice.GetAsync($"/History?SearchString={Uri.EscapeDataString("izmir")}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        Assert.DoesNotContain(unmatchedTitle, html);
        Assert.Contains(topicMatchTitle, html);
    }
}
