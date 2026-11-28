using System.Net;
using MeetingWeb.Models;
using MeetingWeb.Tests.Infrastructure;
using static MeetingWeb.Tests.Infrastructure.FormHelpers;

namespace MeetingWeb.Tests.Features;

public class ManualLineLimitTests : IAsyncLifetime
{
    private readonly BriefynFactory _app = new();

    public Task InitializeAsync() => _app.InitializeAsync();
    public Task DisposeAsync() { _app.Dispose(); return Task.CompletedTask; }

    [Theory]
    [InlineData("AddTopic", "topic", 501, false)]
    [InlineData("AddDecision", "decision", 501, false)]
    [InlineData("AddPending", "pending", 501, false)]
    [InlineData("AddActionItem", "actionText", 501, false)]
    [InlineData("AddTopic", "topic", 500, true)]
    [InlineData("AddDecision", "decision", 500, true)]
    [InlineData("AddPending", "pending", 500, true)]
    [InlineData("AddActionItem", "actionText", 500, true)]
    public async Task Manual_line_length_limit_is_enforced(string handler, string field, int length, bool shouldSave)
    {
        var meetingId = _app.Seed.MeetingA;
        var text = new string('a', length);
        var before = ManualRowCount();
        using var alice = _app.ClientFor(_app.Seed.AliceId);
        var url = $"/Details?id={meetingId}";
        var token = await GetAntiforgeryTokenAsync(alice, url);

        using var response = await PostFormAsync(alice, $"{url}&handler={handler}", token,
            ("meetingId", $"{meetingId}"), (field, text));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(before + (shouldSave ? 1 : 0), ManualRowCount());
        var savedTexts = _app.WithDb(db => handler == "AddActionItem"
            ? db.ActionItems.Where(a => a.MeetingId == meetingId && a.Source == EntrySource.Manual).Select(a => a.Text).ToList()
            : db.MeetingPoints.Where(p => p.MeetingId == meetingId && p.Source == EntrySource.Manual).Select(p => p.Text).ToList());
        if (shouldSave) Assert.Contains(text, savedTexts);
        else
        {
            Assert.DoesNotContain(text, savedTexts);
            var html = WebUtility.HtmlDecode(await alice.GetStringAsync(url));
            Assert.Contains("Bir satır en fazla 500 karakter olabilir. Kaydedilmedi.", html);
        }
    }

    private int ManualRowCount() => _app.WithDb(db =>
        db.MeetingPoints.Count(p => p.MeetingId == _app.Seed.MeetingA && p.Source == EntrySource.Manual) +
        db.ActionItems.Count(a => a.MeetingId == _app.Seed.MeetingA && a.Source == EntrySource.Manual));
}
