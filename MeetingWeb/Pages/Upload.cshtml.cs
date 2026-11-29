using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Authorization;
using MeetingWeb.Models;
using MeetingWeb.Services;
using MeetingWeb.Services.PublicSite;

namespace MeetingWeb.Pages
{
    // SECURITY GATEWAY: Only authenticated users can upload files to the processing queue.
    [Authorize]
    public class UploadModel : PageModel
    {
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly IMeetingUploadService _upload;
        private readonly IActiveWorkspaceService _activeWorkspace;
        private readonly IConfiguration _configuration;
        private readonly IZoomService _zoom;
        private readonly IMeetingSeriesService _series;

        // Shown on the page and checked in the browser before uploading.
        public int MaxMegabytes => _configuration.GetValue("Upload:MaxMegabytes", 300);

        public UploadModel(UserManager<ApplicationUser> userManager, IMeetingUploadService upload, IActiveWorkspaceService activeWorkspace, IConfiguration configuration, IZoomService zoom,
            IMeetingSeriesService series)
        {
            _series = series;
            _zoom = zoom;
            _configuration = configuration;
            _activeWorkspace = activeWorkspace;
            _userManager = userManager;
            _upload = upload;
        }

        [BindProperty]
        public IFormFile? UploadFile { get; set; }

        public string? ErrorMessage { get; set; }
        [BindProperty]
        public int? SeriesId { get; set; }
        public List<SeriesSummary> AvailableSeries { get; private set; } = new();

        // Shows the "Zoom'dan al" link (ADR-0011).
        public bool ZoomConnected { get; set; }

        public async Task OnGetAsync()
        {
            var userId = _userManager.GetUserId(User);
            ZoomConnected = _zoom.IsEnabled && await _zoom.GetConnectionAsync(userId!) != null;
            var membership = await _activeWorkspace.GetActiveMembershipAsync(userId);
            if (membership != null) AvailableSeries = await _series.ListAsync(userId, membership.WorkspaceId);
        }

        public async Task<IActionResult> OnPostAsync()
        {
            ErrorMessage = null;
            await OnGetAsync();

            // 1. FILE VALIDATION: Prevent empty payloads.
            if (UploadFile == null || UploadFile.Length == 0)
            {
                ErrorMessage = "Lütfen bir dosya seçin.";
                return Page();
            }

            if (UploadFile.Length > MaxMegabytes * 1024L * 1024L)
            {
                ErrorMessage = $"Dosya çok büyük. En fazla {MaxMegabytes} MB'lık bir kayıt yükleyebilirsiniz; uzun toplantıları parçalara bölerek yükleyebilirsiniz.";
                return Page();
            }

            var extension = Path.GetExtension(UploadFile.FileName).ToLowerInvariant();

            if (!UploadRules.Extensions.Contains(extension))
            {
                ErrorMessage = $"Geçersiz dosya formatı! Lütfen sadece {UploadRules.ExtensionList("veya")} yükleyin.";
                return Page();
            }

            var userId = _userManager.GetUserId(User);

            // 2. TENANT RESOLUTION (S7): the remembered workspace is re-checked against current membership.
            int? activeWorkspaceId = (await _activeWorkspace.GetActiveMembershipAsync(userId))?.WorkspaceId;

            if (activeWorkspaceId == null)
            {
                ErrorMessage = "Henüz bir ekibiniz yok. Kayıt yüklemek için önce bir ekip oluşturun ya da bir davete katılın.";
                return Page();
            }

            var result = await _upload.StartAsync(userId, activeWorkspaceId.Value, SeriesId, UploadFile);
            if (result.SeriesNotFound)
            {
                ErrorMessage = "Seçilen seri bulunamadı.";
                return Page();
            }

            // 6. UX ROUTING: Immediately redirect to the Details page for Real-Time SignalR tracking.
            return RedirectToPage("/Details", new { id = result.MeetingId });
        }
    }
}
