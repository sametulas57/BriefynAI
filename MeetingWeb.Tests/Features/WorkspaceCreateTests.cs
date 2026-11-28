using System.Net;
using MeetingWeb.Models;
using MeetingWeb.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using static MeetingWeb.Tests.Infrastructure.FormHelpers;

namespace MeetingWeb.Tests.Features;

public class WorkspaceCreateTests : IAsyncLifetime
{
    private readonly BriefynFactory _app = new();

    public Task InitializeAsync() => _app.InitializeAsync();
    public Task DisposeAsync() { _app.Dispose(); return Task.CompletedTask; }

    [Fact]
    public async Task Workspace_name_longer_than_100_characters_is_rejected()
    {
        var name = new string('a', 101);
        using var alice = _app.ClientFor(_app.Seed.AliceId);
        var token = await GetAntiforgeryTokenAsync(alice, "/Workspace/Create");

        using var response = await PostFormAsync(alice, "/Workspace/Create", token, ("WorkspaceName", name));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("en fazla 100 karakter", WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync()));
        Assert.False(_app.WithDb(db => db.Workspaces.Any(w => w.Name == name)));
    }

    [Fact]
    public async Task Blank_workspace_name_shows_an_error_without_creating_a_workspace()
    {
        var before = _app.WithDb(db => db.Workspaces.Count());
        using var alice = _app.ClientFor(_app.Seed.AliceId);
        var token = await GetAntiforgeryTokenAsync(alice, "/Workspace/Create");

        using var response = await PostFormAsync(alice, "/Workspace/Create", token, ("WorkspaceName", "   "));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Ekip adı boş olamaz", WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync()));
        Assert.Equal(before, _app.WithDb(db => db.Workspaces.Count()));
    }

    [Fact]
    public async Task Workspace_name_is_trimmed_and_creator_is_owner()
    {
        using var alice = _app.ClientFor(_app.Seed.AliceId);
        var token = await GetAntiforgeryTokenAsync(alice, "/Workspace/Create");

        using var response = await PostFormAsync(alice, "/Workspace/Create", token, ("WorkspaceName", "  Pazarlama Ekibi  "));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var workspace = _app.WithDb(db => db.Workspaces.Include(w => w.Members).AsNoTracking()
            .Single(w => w.Name == "Pazarlama Ekibi"));
        Assert.Contains(workspace.Members, m => m.UserId == _app.Seed.AliceId && m.Role == WorkspaceRole.Owner);
    }

    [Fact]
    public async Task Workspace_name_of_exactly_100_characters_is_saved()
    {
        var name = new string('a', 100);
        using var alice = _app.ClientFor(_app.Seed.AliceId);
        var token = await GetAntiforgeryTokenAsync(alice, "/Workspace/Create");

        using var response = await PostFormAsync(alice, "/Workspace/Create", token, ("WorkspaceName", name));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.True(_app.WithDb(db => db.Workspaces.Any(w => w.Name == name)));
    }
}
