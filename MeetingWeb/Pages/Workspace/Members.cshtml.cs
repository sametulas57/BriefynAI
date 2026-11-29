using MeetingWeb.Models;
using MeetingWeb.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace MeetingWeb.Pages.Workspace
{
    // SECURITY GATEWAY: Restrict access to authenticated users only.
    [Authorize]
    public class MembersModel : PageModel
    {
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly IActiveWorkspaceService _activeWorkspace;
        private readonly IWorkspaceTeamService _team;

        public MembersModel(UserManager<ApplicationUser> userManager, IActiveWorkspaceService activeWorkspace, IWorkspaceTeamService team)
        {
            _userManager = userManager;
            _activeWorkspace = activeWorkspace;
            _team = team;
        }

        public string WorkspaceName { get; set; } = "";
        public WorkspaceRole? CurrentUserRole { get; set; }
        public string CurrentUserId { get; set; } = "";

        // The personal space cannot be deleted (checked again in OnPostDeleteWorkspaceAsync); decided by the flag, not the name.
        public bool IsPersonalWorkspace { get; set; }

        // Primary collection to hold the roster of workspace members.
        public List<WorkspaceMember> TeamMembers { get; set; } = new List<WorkspaceMember>();

        // Lookup dictionaries for O(1) retrieval of user metadata (Names and Avatars).
        public Dictionary<string, string> UserNames { get; set; } = new Dictionary<string, string>();
        public Dictionary<string, string> UserAvatars { get; set; } = new Dictionary<string, string>();

        // The team's titles, for the title list and the assignment choices.
        public List<WorkspaceTitle> Titles { get; set; } = new();
        public bool CanManageTitles { get; set; }

        // HTTP GET: Initializes the dashboard and resolves tenant context.
        public async Task<IActionResult> OnGetAsync()
        {
            CurrentUserId = _userManager.GetUserId(User) ?? "";

            // 1. Context Resolution (S7): verified membership, falling back to an owned workspace when the session is stale.
            int? activeWorkspaceId = (await _activeWorkspace.GetActiveMembershipAsync(CurrentUserId))?.WorkspaceId;

            // 2. Redirect to onboarding if the user is completely orphaned.
            if (activeWorkspaceId == null) return RedirectToPage("/Workspace/Create");

            var roster = await _team.GetRosterAsync(activeWorkspaceId.Value);
            WorkspaceName = roster.Workspace?.Name ?? "Ekip";
            IsPersonalWorkspace = roster.Workspace?.IsPersonal == true;
            TeamMembers = roster.Members;
            Titles = roster.Titles;

            // Establish the Role-Based Access Control (RBAC) context for the viewing user.
            var currentUserRecord = TeamMembers.FirstOrDefault(wu => wu.UserId == CurrentUserId);
            if (currentUserRecord == null) return RedirectToPage("/Index");

            CurrentUserRole = currentUserRecord.Role;
            CanManageTitles = currentUserRecord.CanManageTitles && !IsPersonalWorkspace;

            // Names and photos come with the members (Include above).
            foreach (var member in TeamMembers)
            {
                UserNames[member.UserId] = string.IsNullOrWhiteSpace(member.User.FullName) ? UserDisplay.UnknownName : member.User.FullName;
                if (member.User.AvatarFileName != null) UserAvatars[member.UserId] = UserDisplay.AvatarUrl(member.User.AvatarFileName);
            }

            return Page();
        }

        // The session's workspace is used as-is (not ActiveWorkspaceService's fallback): a destructive action must hit
        // the team the user was looking at, or nothing. Membership and role are verified against the database in the service.
        public async Task<IActionResult> OnPostCreateTitleAsync(string? titleName, string? titleIcon) =>
            ToPage(await _team.CreateTitleAsync(_userManager.GetUserId(User),
                HttpContext.Session.GetInt32(ActiveWorkspaceService.SessionKey), titleName, titleIcon));

        public async Task<IActionResult> OnPostUpdateTitleAsync(int titleId, string? titleName, string? titleIcon) =>
            ToPage(await _team.UpdateTitleAsync(_userManager.GetUserId(User),
                HttpContext.Session.GetInt32(ActiveWorkspaceService.SessionKey), titleId, titleName, titleIcon));

        public async Task<IActionResult> OnPostDeleteTitleAsync(int titleId) =>
            ToPage(await _team.DeleteTitleAsync(_userManager.GetUserId(User),
                HttpContext.Session.GetInt32(ActiveWorkspaceService.SessionKey), titleId));

        public async Task<IActionResult> OnPostRemoveMemberAsync(string targetUserId) =>
            ToPage(await _team.RemoveMemberAsync(_userManager.GetUserId(User),
                HttpContext.Session.GetInt32(ActiveWorkspaceService.SessionKey), targetUserId));

        public async Task<IActionResult> OnPostTransferOwnershipAsync(string targetUserId) =>
            ToPage(await _team.TransferOwnershipAsync(_userManager.GetUserId(User),
                HttpContext.Session.GetInt32(ActiveWorkspaceService.SessionKey), targetUserId));

        public async Task<IActionResult> OnPostSetRoleAsync(string targetUserId, bool makeAdmin) =>
            ToPage(await _team.SetRoleAsync(_userManager.GetUserId(User),
                HttpContext.Session.GetInt32(ActiveWorkspaceService.SessionKey), targetUserId, makeAdmin));

        public async Task<IActionResult> OnPostAssignTitleAsync(string targetUserId, int? titleId)
        {
            var result = await _team.AssignTitleAsync(_userManager.GetUserId(User),
                HttpContext.Session.GetInt32(ActiveWorkspaceService.SessionKey), targetUserId, titleId);
            switch (result.Status)
            {
                case TeamStatus.Unauthorized: return Unauthorized();
                case TeamStatus.NotFound: return NotFound();
                case TeamStatus.Refused:
                    if (WantsJson) return new JsonResult(new { success = false, message = result.Message });
                    TempData["ErrorMessage"] = result.Message;
                    break;
                case TeamStatus.Done:
                    if (WantsJson) return new JsonResult(new { success = true, message = result.Message, name = result.Title?.Name, icon = result.Title?.Icon });
                    TempData["StatusMessage"] = result.Message;
                    break;
            }
            return RedirectToPage();
        }

        // The page's script asks for a short answer, so saving one person's title leaves the choices in other rows as they
        // are; a plain form post (no script) still reloads the page with the message on top.
        private bool WantsJson => Request.GetTypedHeaders().Accept.Any(a => a.MediaType == "application/json");

        public async Task<IActionResult> OnPostLeaveWorkspaceAsync()
        {
            var result = await _team.LeaveAsync(_userManager.GetUserId(User),
                HttpContext.Session.GetInt32(ActiveWorkspaceService.SessionKey));
            switch (result.Status)
            {
                case TeamStatus.NotFound: return RedirectToPage("/Index");
                case TeamStatus.Refused:
                    TempData["ErrorMessage"] = result.Message;
                    return RedirectToPage();
                case TeamStatus.Done:
                    // Clear session context upon departure.
                    HttpContext.Session.Remove(ActiveWorkspaceService.SessionKey);
                    TempData["StatusMessage"] = result.Message;
                    break;
            }
            return RedirectToPage("/Index");
        }

        public async Task<IActionResult> OnPostDeleteWorkspaceAsync()
        {
            var result = await _team.DeleteWorkspaceAsync(_userManager.GetUserId(User),
                HttpContext.Session.GetInt32(ActiveWorkspaceService.SessionKey));
            switch (result.Status)
            {
                case TeamStatus.Unauthorized: return Unauthorized();
                case TeamStatus.Refused:
                    TempData["ErrorMessage"] = result.Message;
                    return RedirectToPage();
                case TeamStatus.NotFound: return RedirectToPage("/Index");
                case TeamStatus.Done:
                    HttpContext.Session.Remove(ActiveWorkspaceService.SessionKey);
                    TempData["StatusMessage"] = result.Message;
                    break;
            }
            return RedirectToPage("/Index");
        }

        private IActionResult ToPage(TeamResult result)
        {
            switch (result.Status)
            {
                case TeamStatus.Unauthorized: return Unauthorized();
                case TeamStatus.NotFound: return NotFound();
                case TeamStatus.Done: if (result.Message != null) TempData["StatusMessage"] = result.Message; break;
                case TeamStatus.Refused: TempData["ErrorMessage"] = result.Message; break;
            }
            return RedirectToPage();
        }
    }
}
