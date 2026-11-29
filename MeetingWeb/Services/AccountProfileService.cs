using MeetingWeb.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace MeetingWeb.Services;

public enum ProfileSaveStatus { Saved, PhoneInUse, PhoneTaken, Changed }
public enum AvatarStatus { Saved, NotJpeg, NotSaved, Failed, NothingToRemove }
public record AvatarResult(AvatarStatus Status, string? FileName = null, ProfileSaveStatus? SaveStatus = null);

public interface IAccountProfileService
{
    Task<bool> IsPhoneTakenAsync(string? phone, string? exceptUserId);
    Task<ProfileSaveStatus> UpdateProfileAsync(ApplicationUser user, string fullName, string? phone);
    Task<ProfileSaveStatus> SetOverdueRemindersAsync(ApplicationUser user, bool enabled);
    Task<ProfileSaveStatus> SetCalendarInvitesAsync(ApplicationUser user, bool enabled);
    Task<AvatarResult> SetAvatarAsync(ApplicationUser user, string base64Image);
    Task<AvatarResult> RemoveAvatarAsync(ApplicationUser user);
}

public class AccountProfileService : IAccountProfileService
{
    private readonly UserManager<ApplicationUser> _users;
    private readonly IAvatarStorage _avatars;

    public AccountProfileService(UserManager<ApplicationUser> users, IAvatarStorage avatars)
    {
        _users = users;
        _avatars = avatars;
    }

    public Task<bool> IsPhoneTakenAsync(string? phone, string? exceptUserId) =>
        string.IsNullOrWhiteSpace(phone)
            ? Task.FromResult(false)
            : _users.Users.AnyAsync(u => u.PhoneNumber == phone && (exceptUserId == null || u.Id != exceptUserId));

    public async Task<ProfileSaveStatus> UpdateProfileAsync(ApplicationUser user, string fullName, string? phone)
    {
        // Uniqueness validation for the phone number field to prevent duplicates.
        if (await IsPhoneTakenAsync(phone, user.Id)) return ProfileSaveStatus.PhoneInUse;
        user.PhoneNumber = string.IsNullOrWhiteSpace(phone) ? null : phone;
        user.FullName = fullName;
        return await SaveAsync(user);
    }

    public Task<ProfileSaveStatus> SetOverdueRemindersAsync(ApplicationUser user, bool enabled)
    {
        user.OverdueRemindersEnabled = enabled;
        return SaveAsync(user);
    }

    public Task<ProfileSaveStatus> SetCalendarInvitesAsync(ApplicationUser user, bool enabled)
    {
        user.CalendarInvitesEnabled = enabled;
        return SaveAsync(user);
    }

    public async Task<AvatarResult> SetAvatarAsync(ApplicationUser user, string base64Image)
    {
        try
        {
            // Sanitize the Base64 payload by extracting the raw byte stream.
            var base64Data = base64Image.Split(',')[1];
            var bytes = Convert.FromBase64String(base64Data);
            if (!AvatarStorage.IsJpeg(bytes)) return new AvatarResult(AvatarStatus.NotJpeg);

            var fileName = await _avatars.SaveJpegAsync(user.Id, bytes);
            var previous = user.AvatarFileName;
            user.AvatarFileName = fileName;
            var status = await SaveAsync(user);
            if (status != ProfileSaveStatus.Saved)
            {
                // The profile still points at the previous photo, so that one stays and the new file goes.
                _avatars.Delete(fileName);
                return new AvatarResult(AvatarStatus.NotSaved, SaveStatus: status);
            }
            _avatars.Delete(previous);
            return new AvatarResult(AvatarStatus.Saved, fileName);
        }
        catch (Exception)
        {
            return new AvatarResult(AvatarStatus.Failed);
        }
    }

    public async Task<AvatarResult> RemoveAvatarAsync(ApplicationUser user)
    {
        if (user.AvatarFileName == null) return new AvatarResult(AvatarStatus.NothingToRemove);
        var previous = user.AvatarFileName;
        user.AvatarFileName = null;
        var status = await SaveAsync(user);
        if (status != ProfileSaveStatus.Saved) return new AvatarResult(AvatarStatus.NotSaved, SaveStatus: status);
        _avatars.Delete(previous);
        return new AvatarResult(AvatarStatus.Saved);
    }

    // A phone number taken just before saving or a concurrent account change leaves the row unchanged.
    private async Task<ProfileSaveStatus> SaveAsync(ApplicationUser user)
    {
        try
        {
            return (await _users.UpdateAsync(user)).Succeeded ? ProfileSaveStatus.Saved : ProfileSaveStatus.Changed;
        }
        catch (DbUpdateException)
        {
            return ProfileSaveStatus.PhoneTaken;
        }
    }
}
