using MeetingWeb.Models;
using MeetingWeb.Services;
using MeetingWeb.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace MeetingWeb.Tests.Features
{
    public class WorkspaceInvitationServiceTests : IAsyncLifetime
    {
        private readonly BriefynFactory _app = new();
        public Task InitializeAsync() => _app.InitializeAsync();
        public Task DisposeAsync() { _app.Dispose(); return Task.CompletedTask; }

        private string Invite(string kind = "valid")
        {
            var token = WorkspaceInvitation.NewToken();
            _app.WithDb(db =>
            {
                db.WorkspaceInvitations.Add(new WorkspaceInvitation
                {
                    WorkspaceId = _app.Seed.WorkspaceA,
                    TokenHash = WorkspaceInvitation.HashOf(token),
                    CreatedByUserId = _app.Seed.AliceId,
                    ExpiresAtUtc = DateTime.UtcNow.AddDays(kind == "expired" ? -1 : 1),
                    UsedAtUtc = kind == "used" ? DateTime.UtcNow : null
                });
                if (kind == "demoted")
                    db.WorkspaceMembers.Single(m => m.WorkspaceId == _app.Seed.WorkspaceA && m.UserId == _app.Seed.AliceId).Role = WorkspaceRole.Member;
                return db.SaveChanges();
            });
            return token;
        }

        [Theory]
        [InlineData("unknown", InvitationStatus.NotFound)]
        [InlineData("used", InvitationStatus.Expired)]
        [InlineData("expired", InvitationStatus.Expired)]
        [InlineData("demoted", InvitationStatus.CreatorLeft)]
        [InlineData("valid", InvitationStatus.Ok)]
        public async Task Check_validates_token_and_creator(string kind, InvitationStatus expected)
        {
            var token = kind == "unknown" ? WorkspaceInvitation.NewToken() : Invite(kind);
            using var scope = _app.Services.CreateScope();
            var service = scope.ServiceProvider.GetRequiredService<IWorkspaceInvitationService>();
            var result = await service.CheckAsync(token);
            Assert.Equal(expected, result.Status);
            if (expected == InvitationStatus.Ok) Assert.Equal("A Şirketi", result.WorkspaceName);
        }

        [Fact]
        public async Task Accept_adds_member_and_consumes_token_once()
        {
            var token = Invite();
            using var scope = _app.Services.CreateScope();
            var service = scope.ServiceProvider.GetRequiredService<IWorkspaceInvitationService>();
            var result = await service.AcceptAsync(_app.Seed.BobId, token);
            Assert.Equal(InvitationStatus.Ok, result.Status);
            Assert.Equal(_app.Seed.WorkspaceA, result.WorkspaceId);
            Assert.Equal("A Şirketi", result.WorkspaceName);
            Assert.Equal(1, _app.WithDb(db => db.WorkspaceMembers.Count(m => m.WorkspaceId == _app.Seed.WorkspaceA && m.UserId == _app.Seed.BobId && m.Role == WorkspaceRole.Member)));
            var used = _app.WithDb(db => db.WorkspaceInvitations.Single(i => i.TokenHash == WorkspaceInvitation.HashOf(token)));
            Assert.NotNull(used.UsedAtUtc);
            Assert.Equal(_app.Seed.BobId, used.UsedByUserId);
            Assert.Equal(InvitationStatus.Expired, (await service.AcceptAsync(_app.Seed.BobId, token)).Status);
        }

        [Fact]
        public async Task Existing_member_can_accept_without_duplicate_membership()
        {
            var token = Invite();
            using var scope = _app.Services.CreateScope();
            var service = scope.ServiceProvider.GetRequiredService<IWorkspaceInvitationService>();
            Assert.Equal(InvitationStatus.Ok, (await service.AcceptAsync(_app.Seed.CarolId, token)).Status);
            Assert.Equal(1, _app.WithDb(db => db.WorkspaceMembers.Count(m => m.WorkspaceId == _app.Seed.WorkspaceA && m.UserId == _app.Seed.CarolId)));
        }

        [Theory]
        [InlineData("unknown")]
        [InlineData("used")]
        [InlineData("expired")]
        [InlineData("demoted")]
        public async Task Accept_refuses_invalid_tokens_without_joining(string kind)
        {
            var token = kind == "unknown" ? WorkspaceInvitation.NewToken() : Invite(kind);
            using var scope = _app.Services.CreateScope();
            var service = scope.ServiceProvider.GetRequiredService<IWorkspaceInvitationService>();
            Assert.Equal(InvitationStatus.Expired, (await service.AcceptAsync(_app.Seed.BobId, token)).Status);
            Assert.False(_app.WithDb(db => db.WorkspaceMembers.Any(m => m.WorkspaceId == _app.Seed.WorkspaceA && m.UserId == _app.Seed.BobId)));
        }

        [Fact]
        public async Task Member_cannot_create_invitation()
        {
            using var scope = _app.Services.CreateScope();
            var service = scope.ServiceProvider.GetRequiredService<IWorkspaceInvitationService>();
            Assert.False(await service.CanCreateAsync(_app.Seed.CarolId, _app.Seed.WorkspaceA));
            Assert.Equal(InvitationStatus.NotAllowed, (await service.CreateAsync(_app.Seed.CarolId, _app.Seed.WorkspaceA)).Status);
            Assert.False(_app.WithDb(db => db.WorkspaceInvitations.Any()));
        }

        [Theory]
        [InlineData(WorkspaceRole.Owner)]
        [InlineData(WorkspaceRole.Admin)]
        public async Task Team_manager_creates_token_stored_as_hash(WorkspaceRole role)
        {
            _app.WithDb(db =>
            {
                db.WorkspaceMembers.Single(m => m.WorkspaceId == _app.Seed.WorkspaceA && m.UserId == _app.Seed.AliceId).Role = role;
                return db.SaveChanges();
            });
            using var scope = _app.Services.CreateScope();
            var service = scope.ServiceProvider.GetRequiredService<IWorkspaceInvitationService>();
            Assert.True(await service.CanCreateAsync(_app.Seed.AliceId, _app.Seed.WorkspaceA));
            var result = await service.CreateAsync(_app.Seed.AliceId, _app.Seed.WorkspaceA);
            Assert.Equal(InvitationStatus.Ok, result.Status);
            Assert.NotNull(result.Token);
            var stored = _app.WithDb(db => db.WorkspaceInvitations.Single());
            Assert.Equal(WorkspaceInvitation.HashOf(result.Token), stored.TokenHash);
            Assert.Equal(_app.Seed.AliceId, stored.CreatedByUserId);
            Assert.Equal(_app.Seed.WorkspaceA, stored.WorkspaceId);
        }
    }
}
