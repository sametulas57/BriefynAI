using MeetingWeb.Models;
using MeetingWeb.Services;
using MeetingWeb.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace MeetingWeb.Tests.Features;

public class AccountRegistrationServiceTests : IAsyncLifetime
{
    private readonly BriefynFactory _app = new();

    public Task InitializeAsync() => _app.InitializeAsync();
    public Task DisposeAsync() { _app.Dispose(); return Task.CompletedTask; }

    [Fact]
    public async Task Taken_phone_is_refused_without_creating_an_account()
    {
        _app.WithDb(db =>
        {
            db.Users.Single(u => u.Id == _app.Seed.BobId).PhoneNumber = "5551234567";
            return db.SaveChanges();
        });
        var usersBefore = _app.WithDb(db => db.Users.Count());
        var workspacesBefore = _app.WithDb(db => db.Workspaces.Count());
        using var scope = _app.Services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<IAccountRegistrationService>();

        var result = await service.RegisterAsync("Yeni Kullanıcı", "new@example.test", "5551234567", "Guclu-Parola-123");

        Assert.True(result.PhoneTaken);
        Assert.Null(result.User);
        Assert.Empty(result.Errors);
        Assert.Equal(usersBefore, _app.WithDb(db => db.Users.Count()));
        Assert.Equal(workspacesBefore, _app.WithDb(db => db.Workspaces.Count()));
        Assert.False(_app.WithDb(db => db.Users.Any(u => u.Email == "new@example.test")));
    }

    [Fact]
    public async Task Invalid_password_returns_errors_without_creating_a_user_or_workspace()
    {
        var usersBefore = _app.WithDb(db => db.Users.Count());
        var workspacesBefore = _app.WithDb(db => db.Workspaces.Count());
        using var scope = _app.Services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<IAccountRegistrationService>();

        var result = await service.RegisterAsync("Yeni Kullanıcı", "new@example.test", null, "abcdef");

        Assert.False(result.PhoneTaken);
        Assert.Null(result.User);
        Assert.NotEmpty(result.Errors);
        Assert.Equal(usersBefore, _app.WithDb(db => db.Users.Count()));
        Assert.Equal(workspacesBefore, _app.WithDb(db => db.Workspaces.Count()));
        Assert.False(_app.WithDb(db => db.Users.Any(u => u.Email == "new@example.test")));
    }

    [Fact]
    public async Task Registration_creates_a_user_and_one_personal_workspace_owned_by_them()
    {
        using var scope = _app.Services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<IAccountRegistrationService>();

        var result = await service.RegisterAsync("Yeni Kullanıcı", "new@example.test", "5551234567", "Guclu-Parola-123");

        Assert.False(result.PhoneTaken);
        Assert.Empty(result.Errors);
        Assert.NotNull(result.User);
        var user = _app.WithDb(db => db.Users.Single(u => u.Email == "new@example.test"));
        Assert.Equal(result.User.Id, user.Id);
        Assert.Equal("Yeni Kullanıcı", user.FullName);
        Assert.Equal("new@example.test", user.UserName);
        Assert.Equal("5551234567", user.PhoneNumber);
        var workspace = Assert.Single(_app.WithDb(db => db.Workspaces.Where(w => w.CreatedByUserId == user.Id).ToList()));
        Assert.True(workspace.IsPersonal);
        Assert.Equal(workspace.Id, result.WorkspaceId);
        var membership = Assert.Single(_app.WithDb(db => db.WorkspaceMembers.Where(m => m.UserId == user.Id).ToList()));
        Assert.Equal(workspace.Id, membership.WorkspaceId);
        Assert.Equal(WorkspaceRole.Owner, membership.Role);
    }
}
