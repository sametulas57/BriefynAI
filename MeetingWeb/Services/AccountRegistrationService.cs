using MeetingWeb.Data;
using MeetingWeb.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace MeetingWeb.Services;

public record RegistrationResult(ApplicationUser? User, int WorkspaceId, bool PhoneTaken, IReadOnlyList<string> Errors);

public interface IAccountRegistrationService
{
    Task<RegistrationResult> RegisterAsync(string fullName, string email, string? phone, string password);
}

public class AccountRegistrationService : IAccountRegistrationService
{
    private readonly ApplicationDbContext _db;
    private readonly UserManager<ApplicationUser> _users;
    private readonly IAccountProfileService _profile;
    private readonly IWorkspaceCreationService _workspaces;

    public AccountRegistrationService(ApplicationDbContext db, UserManager<ApplicationUser> users,
        IAccountProfileService profile, IWorkspaceCreationService workspaces)
    {
        _db = db;
        _users = users;
        _profile = profile;
        _workspaces = workspaces;
    }

    public async Task<RegistrationResult> RegisterAsync(string fullName, string email, string? phone, string password)
    {
        // Enforce global uniqueness of phone numbers before creating an account.
        if (await _profile.IsPhoneTakenAsync(phone, null)) return new RegistrationResult(null, 0, true, Array.Empty<string>());

        await using var transaction = await _db.Database.BeginTransactionAsync();

        // Initialize a new identity principal.
        var user = new ApplicationUser { UserName = email, Email = email, PhoneNumber = phone, FullName = fullName };
        IdentityResult result;
        try
        {
            result = await _users.CreateAsync(user, password);
        }
        catch (DbUpdateException)
        {
            // Another sign-up took the same phone number a moment ago; the database's unique index refused this one.
            return new RegistrationResult(null, 0, true, Array.Empty<string>());
        }

        if (!result.Succeeded)
            return new RegistrationResult(null, 0, false, result.Errors.Select(e => e.Description).ToArray());

        var workspaceId = await _workspaces.CreatePersonalAsync(user.Id);
        await transaction.CommitAsync();
        return new RegistrationResult(user, workspaceId, false, Array.Empty<string>());
    }
}
