using MeetingWeb.Models;
using MeetingWeb.Services;
using MeetingWeb.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MeetingWeb.Tests.Features
{
    public class WorkspaceCreationServiceTests : IAsyncLifetime
    {
        private readonly BriefynFactory _app = new();
        public Task InitializeAsync() => _app.InitializeAsync();
        public Task DisposeAsync() { _app.Dispose(); return Task.CompletedTask; }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        public async Task Empty_name_creates_nothing(string? name)
        {
            var count = _app.WithDb(db => db.Workspaces.Count());
            using var scope = _app.Services.CreateScope();
            var service = scope.ServiceProvider.GetRequiredService<IWorkspaceCreationService>();
            var result = await service.CreateTeamAsync(_app.Seed.AliceId, name);
            Assert.Equal("Ekip adı boş olamaz.", result.Error);
            Assert.Null(result.WorkspaceId);
            Assert.Equal(count, _app.WithDb(db => db.Workspaces.Count()));
        }

        [Fact]
        public async Task Too_long_name_creates_nothing()
        {
            var count = _app.WithDb(db => db.Workspaces.Count());
            using var scope = _app.Services.CreateScope();
            var service = scope.ServiceProvider.GetRequiredService<IWorkspaceCreationService>();
            var result = await service.CreateTeamAsync(_app.Seed.AliceId, new string('a', Workspace.NameMaxLength + 1));
            Assert.Equal($"Ekip adı en fazla {Workspace.NameMaxLength} karakter olabilir.", result.Error);
            Assert.Null(result.WorkspaceId);
            Assert.Equal(count, _app.WithDb(db => db.Workspaces.Count()));
        }

        [Fact]
        public async Task Team_name_is_trimmed_and_creator_is_owner()
        {
            var count = _app.WithDb(db => db.Workspaces.Count());
            using var scope = _app.Services.CreateScope();
            var service = scope.ServiceProvider.GetRequiredService<IWorkspaceCreationService>();
            var result = await service.CreateTeamAsync(_app.Seed.AliceId, "  Yeni ekip  ");
            Assert.Null(result.Error);
            Assert.Equal("Yeni ekip", result.Name);
            Assert.Equal(count + 1, _app.WithDb(db => db.Workspaces.Count()));
            var workspace = _app.WithDb(db => db.Workspaces.Include(w => w.Members).Single(w => w.Id == result.WorkspaceId));
            Assert.Equal("Yeni ekip", workspace.Name);
            Assert.False(workspace.IsPersonal);
            Assert.Equal(_app.Seed.AliceId, workspace.CreatedByUserId);
            var owner = Assert.Single(workspace.Members);
            Assert.Equal(_app.Seed.AliceId, owner.UserId);
            Assert.Equal(WorkspaceRole.Owner, owner.Role);
        }

        [Fact]
        public async Task Personal_workspace_is_named_and_owned_by_creator()
        {
            using var scope = _app.Services.CreateScope();
            var service = scope.ServiceProvider.GetRequiredService<IWorkspaceCreationService>();
            var id = await service.CreatePersonalAsync(_app.Seed.CarolId);
            var workspace = _app.WithDb(db => db.Workspaces.Include(w => w.Members).Single(w => w.Id == id));
            Assert.Equal("Kişisel Alanım", workspace.Name);
            Assert.True(workspace.IsPersonal);
            Assert.Equal(_app.Seed.CarolId, workspace.CreatedByUserId);
            var owner = Assert.Single(workspace.Members);
            Assert.Equal(_app.Seed.CarolId, owner.UserId);
            Assert.Equal(WorkspaceRole.Owner, owner.Role);
        }
    }
}
