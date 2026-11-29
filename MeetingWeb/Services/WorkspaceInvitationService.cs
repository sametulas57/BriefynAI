using MeetingWeb.Data;
using MeetingWeb.Models;
using Microsoft.EntityFrameworkCore;

namespace MeetingWeb.Services
{
    public enum InvitationStatus { Ok, NotFound, Expired, CreatorLeft, NotAllowed }
    public record InvitationCheck(InvitationStatus Status, string? WorkspaceName = null, int WorkspaceId = 0);
    public record InvitationLink(InvitationStatus Status, string? Token = null);

    public interface IWorkspaceInvitationService
    {
        Task<InvitationCheck> CheckAsync(string token);
        Task<InvitationCheck> AcceptAsync(string userId, string token);
        Task<InvitationLink> CreateAsync(string? userId, int workspaceId);
        Task<bool> CanCreateAsync(string? userId, int workspaceId);
    }

    public class WorkspaceInvitationService : IWorkspaceInvitationService
    {
        private readonly ApplicationDbContext _context;

        public WorkspaceInvitationService(ApplicationDbContext context) => _context = context;

        // Invitations whose creator is still the team's founder or an admin.
        private IQueryable<WorkspaceInvitation> CreatorRunsTeam() =>
            _context.WorkspaceInvitations.Where(i => _context.WorkspaceMembers.Any(c =>
                c.WorkspaceId == i.WorkspaceId && c.UserId == i.CreatedByUserId &&
                (c.Role == WorkspaceRole.Owner || c.Role == WorkspaceRole.Admin)));

        public async Task<InvitationCheck> CheckAsync(string token)
        {
            var invitation = await _context.WorkspaceInvitations
                .Include(i => i.Workspace)
                .FirstOrDefaultAsync(i => i.TokenHash == WorkspaceInvitation.HashOf(token));
            if (invitation == null) return new InvitationCheck(InvitationStatus.NotFound);
            if (!invitation.IsUsable(DateTime.UtcNow)) return new InvitationCheck(InvitationStatus.Expired);
            if (!await CreatorRunsTeam().AnyAsync(i => i.Id == invitation.Id))
                return new InvitationCheck(InvitationStatus.CreatorLeft);
            return new InvitationCheck(InvitationStatus.Ok, invitation.Workspace?.Name ?? "Bilinmeyen Ekip", invitation.WorkspaceId);
        }

        public async Task<InvitationCheck> AcceptAsync(string userId, string token)
        {
            var invitation = await _context.WorkspaceInvitations
                .Include(i => i.Workspace)
                .FirstOrDefaultAsync(i => i.TokenHash == WorkspaceInvitation.HashOf(token));
            if (invitation == null || !invitation.IsUsable(DateTime.UtcNow))
                return new InvitationCheck(InvitationStatus.Expired);

            // CONSUME TOKEN first, with one conditional update: of two people using the same link at once, only one
            // gets a row back; the other is refused. The creator must still run the team at this moment, so a link made
            // by an admin who has since been made a member (or removed) no longer works. Joining is in the same transaction.
            await using var transaction = await _context.Database.BeginTransactionAsync();
            var consumed = await CreatorRunsTeam()
                .Where(i => i.Id == invitation.Id && i.UsedAtUtc == null)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(i => i.UsedAtUtc, DateTime.UtcNow)
                    .SetProperty(i => i.UsedByUserId, userId));
            if (consumed == 0) return new InvitationCheck(InvitationStatus.Expired);

            // IDEMPOTENCY CHECK: Ensure the user is not already a member to prevent duplicate join records.
            var isAlreadyMember = await _context.WorkspaceMembers
                .AnyAsync(wu => wu.WorkspaceId == invitation.WorkspaceId && wu.UserId == userId);

            if (!isAlreadyMember)
            {
                // Assign the user with the default 'Member' role.
                _context.WorkspaceMembers.Add(new WorkspaceMember
                {
                    WorkspaceId = invitation.WorkspaceId,
                    UserId = userId,
                    Role = WorkspaceRole.Member
                });
            }

            await _context.SaveChangesAsync();
            await transaction.CommitAsync();

            return new InvitationCheck(InvitationStatus.Ok, invitation.Workspace?.Name, invitation.WorkspaceId);
        }

        public async Task<bool> CanCreateAsync(string? userId, int workspaceId)
        {
            var role = await _context.WorkspaceMembers
                .Where(wu => wu.WorkspaceId == workspaceId && wu.UserId == userId)
                .Select(wu => wu.Role)
                .FirstOrDefaultAsync();
            return WorkspaceMember.RunsTeam(role);
        }

        public async Task<InvitationLink> CreateAsync(string? userId, int workspaceId)
        {
            if (!await CanCreateAsync(userId, workspaceId)) return new InvitationLink(InvitationStatus.NotAllowed);

            // Only the hash of this single-use token is stored.
            var token = WorkspaceInvitation.NewToken();
            _context.WorkspaceInvitations.Add(new WorkspaceInvitation
            {
                WorkspaceId = workspaceId,
                TokenHash = WorkspaceInvitation.HashOf(token),
                CreatedByUserId = userId
            });
            await _context.SaveChangesAsync();
            return new InvitationLink(InvitationStatus.Ok, token);
        }
    }
}
