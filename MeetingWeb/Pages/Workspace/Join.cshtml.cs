using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Authorization;
using MeetingWeb.Models;
using MeetingWeb.Services;

namespace MeetingWeb.Pages.Workspace
{
    // SECURITY GATEWAY: Enforce authentication to prevent anonymous token exploitation.
    [Authorize]
    public class JoinModel : PageModel
    {
        private readonly IWorkspaceInvitationService _invitations;
        private readonly UserManager<ApplicationUser> _userManager;

        public JoinModel(IWorkspaceInvitationService invitations, UserManager<ApplicationUser> userManager)
        {
            _invitations = invitations;
            _userManager = userManager;
        }

        public string WorkspaceName { get; set; } = "";
        public string ErrorMessage { get; set; } = "";

        // Automatically captures the 'token' parameter from the query string (e.g., ?token=xyz)
        [BindProperty(SupportsGet = true)]
        public string Token { get; set; } = "";

        // HTTP GET: Validates the token's existence, expiration, and status upon page entry.
        public async Task<IActionResult> OnGetAsync()
        {
            if (string.IsNullOrEmpty(Token))
            {
                ErrorMessage = "Geçersiz veya eksik davet linki.";
                return Page();
            }

            var result = await _invitations.CheckAsync(Token);
            switch (result.Status)
            {
                case InvitationStatus.NotFound:
                    ErrorMessage = "Böyle bir davet bulunamadı veya sistemden silinmiş.";
                    break;
                case InvitationStatus.Expired:
                    ErrorMessage = "Bu davet linkinin süresi dolmuş veya daha önce kullanılmış.";
                    break;
                case InvitationStatus.CreatorLeft:
                    ErrorMessage = "Bu daveti oluşturan kişi artık ekibi yönetmiyor. Ekipten yeni bir davet isteyin.";
                    break;
                case InvitationStatus.Ok:
                    WorkspaceName = result.WorkspaceName!;
                    break;
            }
            return Page();
        }

        // HTTP POST: Executes the final join operation and invalidates the token.
        public async Task<IActionResult> OnPostAsync()
        {
            if (string.IsNullOrEmpty(Token)) return RedirectToPage("/Index");

            var userId = _userManager.GetUserId(User);
            if (userId == null) return RedirectToPage("/Auth/Login");

            var result = await _invitations.AcceptAsync(userId, Token);
            if (result.Status != InvitationStatus.Ok)
            {
                ErrorMessage = "Bu davet geçerliliğini yitirmiş.";
                return Page();
            }

            // CONTEXT SWITCH: Immediately update the session to reflect the new workspace as active.
            HttpContext.Session.SetInt32(ActiveWorkspaceService.SessionKey, result.WorkspaceId);
            TempData["StatusMessage"] = $"Tebrikler! '{result.WorkspaceName}' ekibine başarıyla katıldınız.";
            return RedirectToPage("/History");
        }
    }
}
