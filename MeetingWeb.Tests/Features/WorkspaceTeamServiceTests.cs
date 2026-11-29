using MeetingWeb.Models;
using MeetingWeb.Services;
using MeetingWeb.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace MeetingWeb.Tests.Features
{
    public class WorkspaceTeamServiceTests : IAsyncLifetime
    {
        private readonly BriefynFactory _app = new();

        public Task InitializeAsync() => _app.InitializeAsync();
        public Task DisposeAsync() { _app.Dispose(); return Task.CompletedTask; }

        [Fact]
        public async Task Member_cannot_remove_another_member()
        {
            _app.WithDb(db =>
            {
                db.WorkspaceMembers.Add(new WorkspaceMember
                {
                    WorkspaceId = _app.Seed.WorkspaceA,
                    UserId = _app.Seed.BobId,
                    Role = WorkspaceRole.Member
                });
                return db.SaveChanges();
            });
            using var scope = _app.Services.CreateScope();
            var service = scope.ServiceProvider.GetRequiredService<IWorkspaceTeamService>();

            var result = await service.RemoveMemberAsync(_app.Seed.CarolId, _app.Seed.WorkspaceA, _app.Seed.BobId);

            Assert.Equal(TeamStatus.Unauthorized, result.Status);
            Assert.True(_app.WithDb(db => db.WorkspaceMembers.Any(m =>
                m.WorkspaceId == _app.Seed.WorkspaceA && m.UserId == _app.Seed.BobId && m.Role == WorkspaceRole.Member)));
        }

        [Fact]
        public async Task Roles_cannot_change_in_a_personal_workspace()
        {
            var workspaceId = _app.WithDb(db =>
            {
                var workspace = new Workspace { Name = "Kişisel alan", IsPersonal = true, CreatedByUserId = _app.Seed.AliceId };
                workspace.Members.Add(new WorkspaceMember { UserId = _app.Seed.AliceId, Role = WorkspaceRole.Owner });
                workspace.Members.Add(new WorkspaceMember { UserId = _app.Seed.CarolId, Role = WorkspaceRole.Member });
                db.Workspaces.Add(workspace);
                db.SaveChanges();
                return workspace.Id;
            });
            using var scope = _app.Services.CreateScope();
            var service = scope.ServiceProvider.GetRequiredService<IWorkspaceTeamService>();

            var result = await service.SetRoleAsync(_app.Seed.AliceId, workspaceId, _app.Seed.CarolId, true);

            Assert.Equal(TeamStatus.Unauthorized, result.Status);
        }

        [Fact]
        public async Task Empty_title_name_is_refused()
        {
            using var scope = _app.Services.CreateScope();
            var service = scope.ServiceProvider.GetRequiredService<IWorkspaceTeamService>();

            var result = await service.CreateTitleAsync(_app.Seed.AliceId, _app.Seed.WorkspaceA, "", null);

            Assert.Equal(TeamStatus.Refused, result.Status);
            Assert.StartsWith("Unvan adı boş olamaz", result.Message);
        }

        [Fact]
        public async Task Owner_cannot_leave_the_team()
        {
            using var scope = _app.Services.CreateScope();
            var service = scope.ServiceProvider.GetRequiredService<IWorkspaceTeamService>();

            var result = await service.LeaveAsync(_app.Seed.AliceId, _app.Seed.WorkspaceA);

            Assert.Equal(TeamStatus.Refused, result.Status);
            Assert.Equal("Ekip kurucusu ekipten ayrılamaz; isterseniz ekibi silebilirsiniz.", result.Message);
        }
    }
}
