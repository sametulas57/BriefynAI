using System.Data;
using Hangfire;
using MeetingWeb.Data;
using MeetingWeb.Models;
using Microsoft.EntityFrameworkCore;

namespace MeetingWeb.Services
{
    public enum TeamStatus { Done, Refused, Unauthorized, NotFound }

    // Message is user-facing Turkish text (shown as StatusMessage for Done, ErrorMessage for Refused); null means "no message".
    public record TeamResult(TeamStatus Status, string? Message = null, WorkspaceTitle? Title = null)
    {
        public static TeamResult Done(string? message = null, WorkspaceTitle? title = null) => new(TeamStatus.Done, message, title);
        public static TeamResult Refused(string message) => new(TeamStatus.Refused, message);
        public static readonly TeamResult Unauthorized = new(TeamStatus.Unauthorized);
        public static readonly TeamResult NotFound = new(TeamStatus.NotFound);
    }

    public record TeamRoster(Workspace? Workspace, List<WorkspaceMember> Members, List<WorkspaceTitle> Titles);

    // The team page's rules (ADR-0005, S7). workspaceId is the team the caller was looking at (the page passes the
    // session's value as-is); membership and role are always re-checked against the database here.
    public interface IWorkspaceTeamService
    {
        Task<TeamRoster> GetRosterAsync(int workspaceId);
        Task<TeamResult> CreateTitleAsync(string? userId, int? workspaceId, string? titleName, string? titleIcon);
        Task<TeamResult> UpdateTitleAsync(string? userId, int? workspaceId, int titleId, string? titleName, string? titleIcon);
        Task<TeamResult> DeleteTitleAsync(string? userId, int? workspaceId, int titleId);
        Task<TeamResult> AssignTitleAsync(string? userId, int? workspaceId, string targetUserId, int? titleId);
        Task<TeamResult> RemoveMemberAsync(string? userId, int? workspaceId, string targetUserId);
        Task<TeamResult> TransferOwnershipAsync(string? userId, int? workspaceId, string targetUserId);
        Task<TeamResult> SetRoleAsync(string? userId, int? workspaceId, string targetUserId, bool makeAdmin);
        Task<TeamResult> LeaveAsync(string? userId, int? workspaceId);
        Task<TeamResult> DeleteWorkspaceAsync(string? userId, int? workspaceId);
    }

    public class WorkspaceTeamService : IWorkspaceTeamService
    {
        private readonly ApplicationDbContext _context;
        private readonly IAudioStorage _audioStorage;
        private readonly ICalendarSyncService _calendar;
        private readonly IBackgroundJobClient _backgroundJobClient;
        private readonly ILogger<WorkspaceTeamService> _logger;

        public WorkspaceTeamService(ApplicationDbContext context, IAudioStorage audioStorage, ICalendarSyncService calendar,
            IBackgroundJobClient backgroundJobClient, ILogger<WorkspaceTeamService> logger)
        {
            _context = context;
            _audioStorage = audioStorage;
            _calendar = calendar;
            _backgroundJobClient = backgroundJobClient;
            _logger = logger;
        }

        public async Task<TeamRoster> GetRosterAsync(int workspaceId)
        {
            // Retrieve current workspace metadata.
            var workspace = await _context.Workspaces.FindAsync(workspaceId);

            var members = await _context.WorkspaceMembers
                .Include(wu => wu.User)
                .Include(wu => wu.Title)
                .Where(wu => wu.WorkspaceId == workspaceId)
                .ToListAsync();
            var titles = await _context.WorkspaceTitles.Where(t => t.WorkspaceId == workspaceId).OrderBy(t => t.Name).ToListAsync();
            return new TeamRoster(workspace, members, titles);
        }

        // --- TITLES ---
        // Like the other actions here, the team is the one the user was looking at (session); the permission is checked
        // against the database. The personal space has no titles.
        private async Task<WorkspaceMember?> TitleManagerAsync(string? userId, int? workspaceId)
        {
            var caller = await _context.WorkspaceMembers.Include(m => m.Workspace)
                .FirstOrDefaultAsync(m => m.WorkspaceId == workspaceId && m.UserId == userId);
            return caller != null && caller.CanManageTitles && !caller.Workspace.IsPersonal ? caller : null;
        }

        // Returns an error message, or null when the name and icon can be saved.
        private async Task<string?> ValidateTitleAsync(int workspaceId, string name, string? icon, int? exceptId)
        {
            if (name.Length == 0 || name.Length > WorkspaceTitle.NameMaxLength)
                return $"Unvan adı boş olamaz ve en fazla {WorkspaceTitle.NameMaxLength} karakter olabilir.";
            if (!TitleIcons.IsAllowed(icon)) return "Lütfen listedeki ikonlardan birini seçin.";
            if (await _context.WorkspaceTitles.AnyAsync(t => t.WorkspaceId == workspaceId && t.Name == name && t.Id != exceptId))
                return "Bu adda bir unvan zaten var.";
            return null;
        }

        // The unique index still guards against two saves at the same moment.
        private async Task<TeamResult> SaveTitleAsync(string doneMessage)
        {
            try
            {
                await _context.SaveChangesAsync();
                return TeamResult.Done(doneMessage);
            }
            catch (DbUpdateException)
            {
                return TeamResult.Refused("Bu adda bir unvan zaten var.");
            }
        }

        public async Task<TeamResult> CreateTitleAsync(string? userId, int? workspaceId, string? titleName, string? titleIcon)
        {
            var caller = await TitleManagerAsync(userId, workspaceId);
            if (caller == null) return TeamResult.Unauthorized;

            var name = (titleName ?? "").Trim();
            var icon = string.IsNullOrEmpty(titleIcon) ? null : titleIcon;
            if (await ValidateTitleAsync(caller.WorkspaceId, name, icon, null) is { } error)
                return TeamResult.Refused(error);

            _context.WorkspaceTitles.Add(new WorkspaceTitle { WorkspaceId = caller.WorkspaceId, Name = name, Icon = icon });
            return await SaveTitleAsync($"'{name}' unvanı eklendi.");
        }

        public async Task<TeamResult> UpdateTitleAsync(string? userId, int? workspaceId, int titleId, string? titleName, string? titleIcon)
        {
            var caller = await TitleManagerAsync(userId, workspaceId);
            if (caller == null) return TeamResult.Unauthorized;
            var title = await _context.WorkspaceTitles.FirstOrDefaultAsync(t => t.Id == titleId && t.WorkspaceId == caller.WorkspaceId);
            if (title == null) return TeamResult.NotFound;

            var name = (titleName ?? "").Trim();
            var icon = string.IsNullOrEmpty(titleIcon) ? null : titleIcon;
            if (await ValidateTitleAsync(caller.WorkspaceId, name, icon, title.Id) is { } error)
                return TeamResult.Refused(error);

            title.Name = name;
            title.Icon = icon;
            return await SaveTitleAsync("Unvan güncellendi.");
        }

        // People with the title stay in the team; only their title is cleared.
        public async Task<TeamResult> DeleteTitleAsync(string? userId, int? workspaceId, int titleId)
        {
            var caller = await TitleManagerAsync(userId, workspaceId);
            if (caller == null) return TeamResult.Unauthorized;
            var title = await _context.WorkspaceTitles.FirstOrDefaultAsync(t => t.Id == titleId && t.WorkspaceId == caller.WorkspaceId);
            if (title == null) return TeamResult.NotFound;

            await using var transaction = await _context.Database.BeginTransactionAsync();
            await _context.WorkspaceMembers.Where(m => m.TitleId == title.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(m => m.TitleId, (int?)null));
            _context.WorkspaceTitles.Remove(title);
            try
            {
                await _context.SaveChangesAsync();
            }
            catch (DbUpdateException)
            {
                // Someone was given this title in another tab after the members were cleared; nothing is deleted.
                return TeamResult.Refused("Bu unvan az önce birine atandı. Sayfayı yenileyip tekrar deneyin.");
            }
            await transaction.CommitAsync();

            return TeamResult.Done($"'{title.Name}' unvanı silindi; bu unvanı taşıyanlar ekipte kalır.");
        }

        // An empty titleId clears the person's title.
        public async Task<TeamResult> AssignTitleAsync(string? userId, int? workspaceId, string targetUserId, int? titleId)
        {
            var caller = await TitleManagerAsync(userId, workspaceId);
            if (caller == null) return TeamResult.Unauthorized;
            var target = await _context.WorkspaceMembers.FirstOrDefaultAsync(m => m.WorkspaceId == caller.WorkspaceId && m.UserId == targetUserId);
            if (target == null) return TeamResult.NotFound;
            // Read before saving: the answer to the page uses its name and icon even if someone deletes it right after.
            var title = titleId == null ? null
                : await _context.WorkspaceTitles.AsNoTracking().FirstOrDefaultAsync(t => t.Id == titleId && t.WorkspaceId == caller.WorkspaceId);
            if (titleId != null && title == null) return TeamResult.NotFound;

            target.TitleId = titleId;
            try
            {
                await _context.SaveChangesAsync();
            }
            catch (DbUpdateException)
            {
                // The title was deleted in another tab between the check above and this save.
                const string deleted = "Bu unvan az önce silindi. Listeyi yenileyip tekrar deneyin.";
                return TeamResult.Refused(deleted);
            }
            var message = titleId == null ? "Unvan kaldırıldı." : "Unvan atandı.";
            return TeamResult.Done(message, title);
        }

        // --- MEMBER EVICTION LOGIC ---
        public async Task<TeamResult> RemoveMemberAsync(string? userId, int? workspaceId, string targetUserId)
        {
            var currentUserId = userId ?? "";

            var caller = await _context.WorkspaceMembers.FirstOrDefaultAsync(w => w.WorkspaceId == workspaceId && w.UserId == currentUserId);
            if (caller == null || !WorkspaceMember.RunsTeam(caller.Role)) return TeamResult.Unauthorized;

            // Recheck both roles in the DELETE itself: roles may have changed since the read above. The founder removes
            // members and admins; an admin removes members only; nobody removes the founder.
            var removed = await _context.WorkspaceMembers
                .Where(m => m.WorkspaceId == workspaceId && m.UserId == targetUserId &&
                    m.UserId != currentUserId &&
                    _context.WorkspaceMembers.Any(c => c.WorkspaceId == m.WorkspaceId && c.UserId == currentUserId &&
                        ((c.Role == WorkspaceRole.Owner && (m.Role == WorkspaceRole.Member || m.Role == WorkspaceRole.Admin)) ||
                         (c.Role == WorkspaceRole.Admin && m.Role == WorkspaceRole.Member))))
                .ExecuteDeleteAsync();
            if (removed == 1)
                foreach (var taskId in await _calendar.InvitedTaskIdsForMemberAsync(workspaceId!.Value, targetUserId))
                    _backgroundJobClient.QueueCalendarSync(taskId, _logger);
            return removed == 1
                ? TeamResult.Done("Üye başarıyla ekipten çıkarıldı.")
                : TeamResult.Refused("Üye çıkarılamadı. Ekip üyeliklerini yeniden kontrol edin.");
        }

        public async Task<TeamResult> TransferOwnershipAsync(string? userId, int? workspaceId, string targetUserId)
        {
            if (await _context.Workspaces.AnyAsync(w => w.Id == workspaceId && w.IsPersonal)) return TeamResult.Unauthorized;
            if (targetUserId == userId)
            {
                return TeamResult.Refused("Kuruculuğu bu üyeye devredemezsiniz.");
            }
            await using var tx = await _context.Database.BeginTransactionAsync(IsolationLevel.Serializable);
            // Under Serializable, this read holds a lock on the target user until commit. Read it before
            // changing memberships so a concurrent deletion request cannot pass the ownership check.
            if (!await _context.Users.AnyAsync(u => u.Id == targetUserId && u.DeletionRequestedAtUtc == null))
            {
                return TeamResult.Refused("Kuruculuğu bu üyeye devredemezsiniz.");
            }
            var changedCaller = await _context.WorkspaceMembers
                .Where(m => m.WorkspaceId == workspaceId && m.UserId == userId && m.Role == WorkspaceRole.Owner)
                .ExecuteUpdateAsync(s => s.SetProperty(m => m.Role, WorkspaceRole.Member));
            if (changedCaller != 1) return TeamResult.Unauthorized;
            var changedTarget = await _context.WorkspaceMembers
                .Where(m => m.WorkspaceId == workspaceId && m.UserId == targetUserId &&
                    (m.Role == WorkspaceRole.Member || m.Role == WorkspaceRole.Admin) && m.User.DeletionRequestedAtUtc == null)
                .ExecuteUpdateAsync(s => s.SetProperty(m => m.Role, WorkspaceRole.Owner));
            if (changedTarget != 1)
            {
                return TeamResult.Refused("Kuruculuğu bu üyeye devredemezsiniz.");
            }
            await tx.CommitAsync();
            return TeamResult.Done("Kuruculuk devredildi.");
        }

        // --- ROLES ---
        // Only the founder makes a member an admin or an admin a member again, in one conditional update (both roles
        // rechecked at the moment of the change). The founder's own role changes only by transferring ownership.
        public async Task<TeamResult> SetRoleAsync(string? userId, int? workspaceId, string targetUserId, bool makeAdmin)
        {
            if (await _context.Workspaces.AnyAsync(w => w.Id == workspaceId && w.IsPersonal)) return TeamResult.Unauthorized;

            var from = makeAdmin ? WorkspaceRole.Member : WorkspaceRole.Admin;
            var to = makeAdmin ? WorkspaceRole.Admin : WorkspaceRole.Member;
            var changed = await _context.WorkspaceMembers
                .Where(m => m.WorkspaceId == workspaceId && m.UserId == targetUserId && m.UserId != userId && m.Role == from &&
                    _context.WorkspaceMembers.Any(c => c.WorkspaceId == m.WorkspaceId && c.UserId == userId && c.Role == WorkspaceRole.Owner))
                .ExecuteUpdateAsync(s => s.SetProperty(m => m.Role, to));

            return changed == 1
                ? TeamResult.Done(makeAdmin ? "Üye yönetici yapıldı." : "Yönetici yeniden üye yapıldı.")
                : TeamResult.Refused("Rol değiştirilemedi. Ekip üyeliklerini yeniden kontrol edin.");
        }

        // --- VOLUNTARY DEPARTURE LOGIC ---
        public async Task<TeamResult> LeaveAsync(string? userId, int? workspaceId)
        {
            var currentUserId = userId ?? "";

            var me = await _context.WorkspaceMembers.FirstOrDefaultAsync(w => w.WorkspaceId == workspaceId && w.UserId == currentUserId);

            if (me != null)
            {
                // Orphan Prevention: Owners cannot leave; they must transfer ownership or delete the tenant.
                if (me.Role == WorkspaceRole.Owner)
                {
                    return TeamResult.Refused("Ekip kurucusu ekipten ayrılamaz; isterseniz ekibi silebilirsiniz.");
                }

                var removed = await _context.WorkspaceMembers
                    .Where(m => m.WorkspaceId == workspaceId && m.UserId == currentUserId &&
                        (m.Role == WorkspaceRole.Member || m.Role == WorkspaceRole.Admin))
                    .ExecuteDeleteAsync();
                if (removed != 1)
                {
                    return TeamResult.Refused("Ekipten ayrılamadınız. Üyeliğinizi yeniden kontrol edin.");
                }

                foreach (var taskId in await _calendar.InvitedTaskIdsForMemberAsync(workspaceId!.Value, currentUserId))
                    _backgroundJobClient.QueueCalendarSync(taskId, _logger);

                return TeamResult.Done("Ekipten ayrıldınız.");
            }

            return TeamResult.NotFound;
        }

        // --- TENANT ANNIHILATION (CASCADE DELETE) ---
        public async Task<TeamResult> DeleteWorkspaceAsync(string? userId, int? workspaceId)
        {
            var currentUserId = userId ?? "";

            var caller = await _context.WorkspaceMembers
                .Include(w => w.Workspace)
                .FirstOrDefaultAsync(w => w.WorkspaceId == workspaceId && w.UserId == currentUserId);

            if (caller == null || caller.Role != WorkspaceRole.Owner)
                return TeamResult.Unauthorized;

            // Critical Guardrail: Prevent the deletion of the primary/default personal workspace.
            if (caller.Workspace?.IsPersonal == true)
            {
                return TeamResult.Refused("Kişisel alanınız silinemez; yalnız ekipler silinebilir.");
            }

            var workspaceToDelete = await _context.Workspaces.FindAsync(workspaceId);
            if (workspaceToDelete != null)
            {
                // Meetings, their lines, tasks, comments, reactions, members and invitations cascade in the database (ADR-0009).
                var audioFiles = await _context.Meetings
                    .Where(m => m.WorkspaceId == workspaceId && m.AudioFileName != null)
                    .Select(m => m.AudioFileName)
                    .ToListAsync();

                _context.Workspaces.Remove(workspaceToDelete);
                await _context.SaveChangesAsync();

                foreach (var audio in audioFiles) _audioStorage.Delete(audio);

                return TeamResult.Done($"'{workspaceToDelete.Name}' ekibi silindi.");
            }

            return TeamResult.NotFound;
        }
    }
}
