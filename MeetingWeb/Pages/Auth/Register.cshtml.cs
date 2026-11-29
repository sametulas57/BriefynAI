using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using System.ComponentModel.DataAnnotations;
using MeetingWeb.Models;
using MeetingWeb.Services;

namespace MeetingWeb.Pages.Auth
{
    public class RegisterModel : PageModel
    {
        private readonly SignInManager<ApplicationUser> _signInManager;
        private readonly IAccountRegistrationService _registration;

        public RegisterModel(
            SignInManager<ApplicationUser> signInManager,
            IAccountRegistrationService registration)
        {
            _signInManager = signInManager;
            _registration = registration;
        }

        [BindProperty]
        public InputModel Input { get; set; } = new();

        // Data Transfer Object (DTO) for incoming registration form payload.
        public class InputModel
        {
            [Required(ErrorMessage = "Ad Soyad alanı zorunludur.")]
            [StringLength(100, ErrorMessage = "{0} en az {2} ve en fazla {1} karakter uzunluğunda olmalıdır.", MinimumLength = 3)]
            [Display(Name = "Ad Soyad")]
            public string FullName { get; set; } = string.Empty;

            [Required(ErrorMessage = "E-posta alanı zorunludur.")]
            [EmailAddress(ErrorMessage = "Lütfen geçerli bir e-posta adresi giriniz.")]
            public string Email { get; set; } = string.Empty;

            // Strict regex validation: Turkish mobile format without leading zero.
            [RegularExpression(@"^[5]\d{9}$", ErrorMessage = "Lütfen telefon numaranızı başında 0 olmadan 10 haneli giriniz (Örn: 5551234567).")]
            [Display(Name = "Telefon Numarası")]
            public string? PhoneNumber { get; set; }

            [Required(ErrorMessage = "Şifre alanı zorunludur.")]
            [StringLength(100, MinimumLength = 6, ErrorMessage = "Şifreniz en az 6 karakter uzunluğunda olmalıdır.")]
            [DataType(DataType.Password)]
            [Display(Name = "Şifre")]
            public string Password { get; set; } = string.Empty;

            // Security enforcement: Password match validation prior to hashing.
            [Required(ErrorMessage = "Şifre tekrarı zorunludur.")]
            [DataType(DataType.Password)]
            [Display(Name = "Şifre Tekrar")]
            [Compare("Password", ErrorMessage = "Şifreler birbiriyle eşleşmiyor. Lütfen kontrol edin.")]
            public string ConfirmPassword { get; set; } = string.Empty;

            // The Range attribute was removed; validation is performed manually below.
            [Display(Name = "KVKK Onayı")]
            public bool IsKvkkAccepted { get; set; }
        }

        // HTTP POST handler for the registration workflow.
        public async Task<IActionResult> OnPostAsync(string? returnUrl = null)
        {
            // Validate KVKK consent manually before checking ModelState.IsValid
            if (!Input.IsKvkkAccepted)
            {
                ModelState.AddModelError("Input.IsKvkkAccepted", "Kayıt olmak için KVKK metnini onaylamanız gerekmektedir.");
            }

            if (ModelState.IsValid)
            {
                var result = await _registration.RegisterAsync(Input.FullName, Input.Email, Input.PhoneNumber, Input.Password);
                if (result.PhoneTaken)
                {
                    ModelState.AddModelError("Input.PhoneNumber", "Bu telefon numarası zaten başka bir hesap tarafından kullanılıyor.");
                    return Page();
                }

                if (result.Errors.Count != 0)
                {
                    // Bubble up ASP.NET Core Identity validation errors (e.g., weak passwords) to the UI.
                    foreach (var error in result.Errors)
                    {
                        ModelState.AddModelError(string.Empty, error);
                    }
                    return Page();
                }

                // State management: Inject the new WorkspaceId into the user's active session.
                HttpContext.Session.SetInt32(ActiveWorkspaceService.SessionKey, result.WorkspaceId);

                // Authenticate the user bypassing the login screen and redirect to dashboard.
                await _signInManager.SignInAsync(result.User!, isPersistent: false);
                // After registration, return to the originating local page (e.g. upload → /Upload), never an external URL (plan decision 9).
                if (!string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl)) return LocalRedirect(returnUrl);
                return RedirectToPage("/Index");
            }

            // If ModelState has errors (e.g. missing KVKK consent), return the page with those errors.
            return Page();
        }
    }
}
