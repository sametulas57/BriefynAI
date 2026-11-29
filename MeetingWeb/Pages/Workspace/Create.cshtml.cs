using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using MeetingWeb.Models;
using MeetingWeb.Services;

namespace MeetingWeb.Pages.Workspace
{
    // SECURITY GATEWAY: Enforce authentication prior to tenant creation.
    [Authorize]
    public class CreateModel : PageModel
    {
        private readonly IWorkspaceCreationService _workspaces;
        private readonly UserManager<ApplicationUser> _userManager;

        public CreateModel(IWorkspaceCreationService workspaces, UserManager<ApplicationUser> userManager)
        {
            _workspaces = workspaces;
            _userManager = userManager;
        }

        // Data binding for the incoming workspace name payload.
        [BindProperty]
        public string WorkspaceName { get; set; } = string.Empty;

        public string? ErrorMessage { get; set; }

        // HTTP POST handler: Executed upon form submission to provision a new tenant.
        public async Task<IActionResult> OnPostAsync()
        {
            var userId = _userManager.GetUserId(User);
            if (userId == null) return RedirectToPage("/Auth/Login");

            var result = await _workspaces.CreateTeamAsync(userId, WorkspaceName);
            if (result.Error != null)
            {
                ErrorMessage = result.Error;
                return Page();
            }

            // 3. UX Optimization: Seamlessly inject the newly created workspace ID into the active session.
            HttpContext.Session.SetInt32(ActiveWorkspaceService.SessionKey, result.WorkspaceId!.Value);

            // Set a volatile status message for the UI toast notification.
            TempData["StatusMessage"] = $"🏢 '{result.Name}' başarıyla oluşturuldu ve aktif edildi.";
            return RedirectToPage("/Index");
        }
    }
}
