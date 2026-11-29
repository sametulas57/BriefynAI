using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using MeetingWeb.Models;
using MeetingWeb.Services;

namespace MeetingWeb.Pages.Workspace
{
    // SECURITY GATEWAY: Enforce authentication for the entire page.
    [Authorize]
    public class InviteModel : PageModel
    {
        private readonly IWorkspaceInvitationService _invitations;
        private readonly UserManager<ApplicationUser> _userManager;

        private readonly IActiveWorkspaceService _activeWorkspace;

        // Inviting into a personal space is allowed but gently discouraged on the page.
        public bool IsPersonalWorkspace { get; set; }

        public InviteModel(IWorkspaceInvitationService invitations, UserManager<ApplicationUser> userManager, IActiveWorkspaceService activeWorkspace)
        {
            _activeWorkspace = activeWorkspace;
            _invitations = invitations;
            _userManager = userManager;
        }

        public string GeneratedLink { get; set; } = "";
        public string WorkspaceName { get; set; } = "";

        // HTTP GET: Intercepts page load to verify UI-level access rights.
        public async Task<IActionResult> OnGetAsync()
        {
            var currentUserId = _userManager.GetUserId(User);
            var membership = await _activeWorkspace.GetActiveMembershipAsync(currentUserId);
            if (membership == null) return RedirectToPage("/Workspace/Create");
            IsPersonalWorkspace = membership.Workspace.IsPersonal;

            if (!await _invitations.CanCreateAsync(currentUserId, membership.WorkspaceId))
            {
                TempData["ErrorMessage"] = "Davet bağlantısını yalnız ekip kurucusu ve yöneticiler oluşturabilir.";
                return RedirectToPage("/Workspace/Members");
            }

            WorkspaceName = membership.Workspace?.Name ?? "Ekip";

            return Page();
        }

        // HTTP POST: Intercepts form submission to execute the invitation logic safely.
        public async Task<IActionResult> OnPostAsync()
        {
            var currentUserId = _userManager.GetUserId(User);
            var membership = await _activeWorkspace.GetActiveMembershipAsync(currentUserId);
            if (membership == null) return RedirectToPage("/Workspace/Create");
            IsPersonalWorkspace = membership.Workspace.IsPersonal;

            var result = await _invitations.CreateAsync(currentUserId, membership.WorkspaceId);
            if (result.Status == InvitationStatus.NotAllowed)
            {
                TempData["ErrorMessage"] = "Davet bağlantısını yalnız ekip kurucusu ve yöneticiler oluşturabilir.";
                return RedirectToPage("/Workspace/Members");
            }
            var token = result.Token;

            // 2. Dynamic Routing: Construct the absolute URL matching the current host environment.
            var request = HttpContext.Request;
            GeneratedLink = $"{request.Scheme}://{request.Host}/Workspace/Join?token={token}";

            WorkspaceName = membership.Workspace?.Name ?? "Ekip";

            return Page();
        }
    }
}