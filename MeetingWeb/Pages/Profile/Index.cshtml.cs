using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using System.ComponentModel.DataAnnotations;
using MeetingWeb.Models;
using MeetingWeb.Data;
using MeetingWeb.Services;

namespace MeetingWeb.Pages.Profile
{
    // SECURITY GATEWAY: Restrict access to authenticated users only.
    [Authorize]
    public class ProfileModel : PageModel
    {
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly SignInManager<ApplicationUser> _signInManager;
        private readonly IAccountProfileService _profile;
        private readonly ApplicationDbContext _db;
        private readonly IAccountDeletionService _deletion;
        private readonly IZoomService _zoom;

        public ProfileModel(UserManager<ApplicationUser> userManager, SignInManager<ApplicationUser> signInManager, IAccountProfileService profile, ApplicationDbContext db, IAccountDeletionService deletion, IZoomService zoom)
        {
            _zoom = zoom;
            _userManager = userManager;
            _signInManager = signInManager;
            _profile = profile;
            _db = db;
            _deletion = deletion;
        }

        public string Username { get; set; } = "";
        public string Initials { get; set; } = "";
        public string ProfilePictureUrl { get; set; } = "";
        public bool ZoomEnabled { get; set; }
        public bool OverdueRemindersEnabled { get; set; }
        public bool CalendarInvitesEnabled { get; set; }
        public bool ZoomAutoImportEnabled { get; set; }
        public int? ZoomAutoImportWorkspaceId { get; set; }
        public List<MeetingWeb.Models.Workspace> ZoomWorkspaces { get; set; } = new();
        // Email of the linked Zoom account; null when not connected.
        public string? ZoomEmail { get; set; }
        public bool ZoomNeedsReconnect { get; set; }

        [BindProperty]
        public ProfileInputModel ProfileInput { get; set; } = new();

        [BindProperty]
        public PasswordInputModel PasswordInput { get; set; } = new();

        public class ProfileInputModel
        {
            [Required(ErrorMessage = "Ad Soyad boş bırakılamaz.")]
            [StringLength(100, MinimumLength = 3, ErrorMessage = "En az 3 karakter giriniz.")]
            [Display(Name = "Ad Soyad")]
            public string FullName { get; set; } = "";

            [RegularExpression(@"^[5]\d{9}$", ErrorMessage = "Lütfen başına 0 koymadan 10 haneli giriniz (Örn: 5551234567).")]
            [Display(Name = "Telefon Numarası")]
            public string? PhoneNumber { get; set; }
        }

        public class PasswordInputModel
        {
            [Required(ErrorMessage = "Mevcut şifrenizi girmelisiniz.")]
            [DataType(DataType.Password)]
            public string OldPassword { get; set; } = "";

            [Required(ErrorMessage = "Yeni şifre belirlemelisiniz.")]
            [StringLength(100, MinimumLength = 6, ErrorMessage = "En az 6 karakter olmalıdır.")]
            [DataType(DataType.Password)]
            public string NewPassword { get; set; } = "";

            [Required(ErrorMessage = "Şifre tekrarı zorunludur.")]
            [DataType(DataType.Password)]
            [Compare("NewPassword", ErrorMessage = "Şifreler eşleşmiyor.")]
            public string ConfirmPassword { get; set; } = "";
        }

        // Initialize form data with the current authenticated user's state.
        public async Task<IActionResult> OnGetAsync()
        {
            var user = await _userManager.GetUserAsync(User);
            if (user == null) return NotFound("Kullanıcı bulunamadı.");

            await LoadProfileDataAsync(user);
            ProfileInput.PhoneNumber = user.PhoneNumber ?? "";
            ProfileInput.FullName = user.FullName;

            return Page();
        }

        // --- PROFILE UPDATE PIPELINE ---
        public async Task<IActionResult> OnPostUpdateProfileAsync()
        {
            var user = await _userManager.GetUserAsync(User);
            if (user == null) return NotFound("Kullanıcı bulunamadı.");

            ModelState.Clear();
            if (!TryValidateModel(ProfileInput, nameof(ProfileInput)))
            {
                await LoadProfileDataAsync(user);
                return Page();
            }

            var status = await _profile.UpdateProfileAsync(user, ProfileInput.FullName, ProfileInput.PhoneNumber);
            if (status == ProfileSaveStatus.PhoneInUse)
            {
                TempData["ErrorMessage"] = "Bu telefon numarası başka bir hesap tarafından kullanılıyor.";
                await LoadProfileDataAsync(user);
                return Page();
            }
            if (status != ProfileSaveStatus.Saved)
            {
                SetSaveError(status);
                return RedirectToPage();
            }

            // Refresh the authentication cookie so the new name shows in the layout.
            await _signInManager.RefreshSignInAsync(user);
            TempData["StatusMessage"] = "Profil bilgileriniz başarıyla güncellendi.";
            return RedirectToPage();
        }

        // --- PASSWORD MANAGEMENT PIPELINE ---
        public async Task<IActionResult> OnPostChangePasswordAsync()
        {
            var user = await _userManager.GetUserAsync(User);
            if (user == null) return NotFound("Kullanıcı bulunamadı.");

            ModelState.Clear();
            if (!TryValidateModel(PasswordInput, nameof(PasswordInput)))
            {
                await LoadProfileDataAsync(user);
                return Page();
            }

            var changePasswordResult = await _userManager.ChangePasswordAsync(user, PasswordInput.OldPassword, PasswordInput.NewPassword);

            if (!changePasswordResult.Succeeded)
            {
                foreach (var error in changePasswordResult.Errors)
                {
                    TempData["ErrorMessage"] = "Hata: " + error.Description;
                }
                return RedirectToPage();
            }

            await _signInManager.RefreshSignInAsync(user);
            TempData["StatusMessage"] = "Şifreniz başarıyla değiştirildi.";
            return RedirectToPage();
        }

        [BindProperty]
        public string DeletionPassword { get; set; } = "";

        public async Task<IActionResult> OnPostRequestDeletionAsync()
        {
            var user = await _userManager.GetUserAsync(User);
            if (user == null) return NotFound();
            var result = await _deletion.RequestAsync(user, DeletionPassword);
            switch (result.Status)
            {
                case DeletionRequestStatus.WrongPassword:
                    TempData["ErrorMessage"] = "Şifreniz yanlış. Hesap silme isteği alınmadı.";
                    return RedirectToPage();
                case DeletionRequestStatus.NotSaved:
                    TempData["ErrorMessage"] = "Hesap silme isteği kaydedilemedi. Lütfen tekrar deneyin.";
                    return RedirectToPage();
                case DeletionRequestStatus.BlockedByTeams:
                    TempData["ErrorMessage"] = "Önce şu ekiplerin kuruculuğunu devredin veya ekipleri silin: " + string.Join(", ", result.Teams!);
                    return RedirectToPage();
            }
            await _signInManager.SignOutAsync();
            TempData["StatusMessage"] = "Hesabınız 7 gün sonra silinecek. Bu sürede giriş yaparsanız silme isteğiniz iptal edilir.";
            return RedirectToPage("/Auth/Login");
        }

        // --- AJAX AVATAR UPLOAD HANDLER ---
        public async Task<IActionResult> OnPostUploadAvatarAsync([FromForm] string base64Image)
        {
            var user = await _userManager.GetUserAsync(User);
            if (user == null || string.IsNullOrEmpty(base64Image)) return new JsonResult(new { success = false });

            var result = await _profile.SetAvatarAsync(user, base64Image);
            switch (result.Status)
            {
                case AvatarStatus.NotJpeg:
                    return new JsonResult(new { success = false, message = "Lütfen bir fotoğraf seçin." });
                case AvatarStatus.NotSaved:
                    SetSaveError(result.SaveStatus!.Value);
                    return new JsonResult(new { success = false, message = "Fotoğraf kaydedilemedi. Lütfen tekrar deneyin." });
                case AvatarStatus.Saved:
                    try
                    {
                        await _signInManager.RefreshSignInAsync(user);
                        return new JsonResult(new { success = true, avatarUrl = UserDisplay.AvatarUrl(result.FileName) });
                    }
                    catch (Exception)
                    {
                        return new JsonResult(new { success = false, message = "Resim işlenirken sunucu kaynaklı bir hata oluştu." });
                    }
                default:
                    return new JsonResult(new { success = false, message = "Resim işlenirken sunucu kaynaklı bir hata oluştu." });
            }
        }

        // --- PHYSICAL AVATAR DELETION ---
        public async Task<IActionResult> OnPostRemoveAvatarAsync()
        {
            var user = await _userManager.GetUserAsync(User);
            if (user == null) return RedirectToPage();

            var result = await _profile.RemoveAvatarAsync(user);
            if (result.Status == AvatarStatus.NotSaved)
            {
                SetSaveError(result.SaveStatus!.Value);
                return RedirectToPage();
            }
            if (result.Status == AvatarStatus.Saved)
            {
                await _signInManager.RefreshSignInAsync(user);
            }

            TempData["StatusMessage"] = "Profil fotoğrafınız başarıyla kaldırıldı.";
            return RedirectToPage();
        }

        public async Task<IActionResult> OnPostZoomAutoImportAsync(int? workspaceId)
        {
            var user = await _userManager.GetUserAsync(User);
            if (user == null) return NotFound("Kullanıcı bulunamadı.");

            if (await _zoom.SetAutoImportAsync(user.Id, workspaceId))
                TempData["StatusMessage"] = "Otomatik alma ayarı kaydedildi.";
            else
                TempData["ErrorMessage"] = "Bu ekip seçilemedi.";

            return RedirectToPage("/Profile/Index");
        }

        public async Task<IActionResult> OnPostOverdueRemindersAsync(bool enabled)
        {
            var user = await _userManager.GetUserAsync(User);
            if (user == null) return NotFound("Kullanıcı bulunamadı.");
            var status = await _profile.SetOverdueRemindersAsync(user, enabled);
            if (status == ProfileSaveStatus.Saved) TempData["StatusMessage"] = enabled ? "Geciken görev hatırlatmaları açıldı." : "Geciken görev hatırlatmaları kapatıldı.";
            else SetSaveError(status);
            return RedirectToPage();
        }

        public async Task<IActionResult> OnPostCalendarInvitesAsync(bool enabled)
        {
            var user = await _userManager.GetUserAsync(User);
            if (user == null) return NotFound("Kullanıcı bulunamadı.");
            var status = await _profile.SetCalendarInvitesAsync(user, enabled);
            if (status == ProfileSaveStatus.Saved) TempData["StatusMessage"] = enabled
                ? "Görevleriniz için takvim daveti gönderimi açıldı."
                : "Görevleriniz için takvim daveti gönderimi kapatıldı. Takviminizde zaten duran görevler yine güncel tutulur.";
            else SetSaveError(status);
            return RedirectToPage();
        }

        // --- HELPER METHOD ---
        private async Task LoadProfileDataAsync(ApplicationUser user)
        {
            Username = user.Email ?? "";
            OverdueRemindersEnabled = user.OverdueRemindersEnabled;
            CalendarInvitesEnabled = user.CalendarInvitesEnabled;
            ProfilePictureUrl = UserDisplay.AvatarUrl(user.AvatarFileName);
            Initials = UserDisplay.Initials(user.FullName);
            ZoomEnabled = _zoom.IsEnabled;
            var connection = await _zoom.GetConnectionAsync(user.Id);
            ZoomEmail = connection?.ZoomEmail;
            ZoomNeedsReconnect = connection != null && ZoomService.NeedsReconnect(connection.GrantedScopes);
            ZoomAutoImportEnabled = _zoom.IsAutoImportEnabled;
            ZoomAutoImportWorkspaceId = connection?.AutoImportWorkspaceId;
            ZoomWorkspaces = await _db.WorkspaceMembers.AsNoTracking()
                .Where(m => m.UserId == user.Id)
                .Select(m => m.Workspace!)
                .OrderBy(w => w.Name)
                .ToListAsync();
        }

        private void SetSaveError(ProfileSaveStatus status)
        {
            if (status == ProfileSaveStatus.Changed)
                TempData["ErrorMessage"] = "Profiliniz bu arada değişti, kaydedilemedi. Sayfayı yenileyip tekrar deneyin.";
            else if (status == ProfileSaveStatus.PhoneTaken)
                TempData["ErrorMessage"] = "Bu telefon numarası başka bir hesap tarafından kullanılıyor.";
        }
    }
}
