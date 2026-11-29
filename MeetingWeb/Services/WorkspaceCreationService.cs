using MeetingWeb.Data;
using MeetingWeb.Models;

namespace MeetingWeb.Services
{
    public record WorkspaceCreated(int? WorkspaceId, string? Name, string? Error);

    public interface IWorkspaceCreationService
    {
        Task<WorkspaceCreated> CreateTeamAsync(string userId, string? rawName);
        Task<int> CreatePersonalAsync(string userId);
    }

    public class WorkspaceCreationService : IWorkspaceCreationService
    {
        private readonly ApplicationDbContext _context;

        public WorkspaceCreationService(ApplicationDbContext context) => _context = context;

        public async Task<WorkspaceCreated> CreateTeamAsync(string userId, string? rawName)
        {
            var name = (rawName ?? "").Trim();
            if (name.Length == 0) return new WorkspaceCreated(null, null, "Ekip adı boş olamaz.");
            if (name.Length > Workspace.NameMaxLength)
                return new WorkspaceCreated(null, null, $"Ekip adı en fazla {Workspace.NameMaxLength} karakter olabilir.");

            var workspace = BuildWorkspace(userId, name, false);
            await _context.SaveChangesAsync();
            return new WorkspaceCreated(workspace.Id, workspace.Name, null);
        }

        public async Task<int> CreatePersonalAsync(string userId)
        {
            var workspace = BuildWorkspace(userId, "Kişisel Alanım", true);
            await _context.SaveChangesAsync();
            return workspace.Id;
        }

        private Workspace BuildWorkspace(string userId, string name, bool isPersonal)
        {
            var workspace = new Workspace { Name = name, IsPersonal = isPersonal, CreatedByUserId = userId };
            workspace.Members.Add(new WorkspaceMember { UserId = userId, Role = WorkspaceRole.Owner });
            _context.Workspaces.Add(workspace);
            return workspace;
        }
    }
}
