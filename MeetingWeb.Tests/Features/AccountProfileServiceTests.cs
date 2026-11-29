using MeetingWeb.Models;
using MeetingWeb.Services;
using MeetingWeb.Tests.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace MeetingWeb.Tests.Features;

public class AccountProfileServiceTests : IAsyncLifetime
{
    private readonly BriefynFactory _app = new();

    public Task InitializeAsync() => _app.InitializeAsync();
    public Task DisposeAsync() { _app.Dispose(); return Task.CompletedTask; }

    [Fact]
    public async Task Phone_check_finds_another_user_and_excludes_the_owner()
    {
        _app.WithDb(db =>
        {
            db.Users.Single(u => u.Id == _app.Seed.BobId).PhoneNumber = "5551234567";
            return db.SaveChanges();
        });
        using var scope = _app.Services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<IAccountProfileService>();

        Assert.True(await service.IsPhoneTakenAsync("5551234567", _app.Seed.AliceId));
        Assert.True(await service.IsPhoneTakenAsync("5551234567", null));
        Assert.False(await service.IsPhoneTakenAsync("5551234567", _app.Seed.BobId));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Phone_check_ignores_empty_phone_numbers(string? phone)
    {
        using var scope = _app.Services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<IAccountProfileService>();

        Assert.False(await service.IsPhoneTakenAsync(phone, null));
    }

    [Fact]
    public async Task Taken_phone_is_refused_without_modifying_the_user_or_row()
    {
        _app.WithDb(db =>
        {
            db.Users.Single(u => u.Id == _app.Seed.BobId).PhoneNumber = "5551234567";
            return db.SaveChanges();
        });
        using var scope = _app.Services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<IAccountProfileService>();
        var user = (await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByIdAsync(_app.Seed.AliceId))!;
        var fullName = user.FullName;
        var phone = user.PhoneNumber;

        var result = await service.UpdateProfileAsync(user, "Yeni İsim", "5551234567");

        Assert.Equal(ProfileSaveStatus.PhoneInUse, result);
        Assert.Equal(fullName, user.FullName);
        Assert.Equal(phone, user.PhoneNumber);
        var saved = _app.WithDb(db => db.Users.Single(u => u.Id == user.Id));
        Assert.Equal(fullName, saved.FullName);
        Assert.Equal(phone, saved.PhoneNumber);
    }

    [Theory]
    [InlineData("5557654321", "5557654321")]
    [InlineData("   ", null)]
    public async Task Valid_profile_is_saved(string phone, string? expectedPhone)
    {
        using var scope = _app.Services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<IAccountProfileService>();
        var user = (await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByIdAsync(_app.Seed.AliceId))!;

        var result = await service.UpdateProfileAsync(user, "Yeni İsim", phone);

        Assert.Equal(ProfileSaveStatus.Saved, result);
        var saved = _app.WithDb(db => db.Users.Single(u => u.Id == user.Id));
        Assert.Equal("Yeni İsim", saved.FullName);
        Assert.Equal(expectedPhone, saved.PhoneNumber);
    }

    [Fact]
    public async Task Png_avatar_is_refused_without_writing_a_file()
    {
        using var scope = _app.Services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<IAccountProfileService>();
        var avatars = scope.ServiceProvider.GetRequiredService<IAvatarStorage>();
        var user = (await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByIdAsync(_app.Seed.AliceId))!;

        var result = await service.SetAvatarAsync(user, "data:image/png;base64," + Convert.ToBase64String(new byte[] { 0x89, 0x50, 0x4E, 0x47 }));

        Assert.Equal(AvatarStatus.NotJpeg, result.Status);
        Assert.Empty(Directory.GetFiles(avatars.Folder));
        Assert.Null(_app.WithDb(db => db.Users.Single(u => u.Id == user.Id).AvatarFileName));
    }

    [Fact]
    public async Task Jpeg_avatar_is_saved_and_the_previous_file_is_deleted()
    {
        using var scope = _app.Services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<IAccountProfileService>();
        var avatars = scope.ServiceProvider.GetRequiredService<IAvatarStorage>();
        var user = (await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByIdAsync(_app.Seed.AliceId))!;
        var bytes = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0 };
        var previous = await avatars.SaveJpegAsync(user.Id, bytes);
        _app.WithDb(db =>
        {
            db.Users.Single(u => u.Id == user.Id).AvatarFileName = previous;
            return db.SaveChanges();
        });
        user.AvatarFileName = previous;

        var result = await service.SetAvatarAsync(user, "data:image/jpeg;base64," + Convert.ToBase64String(bytes));

        Assert.Equal(AvatarStatus.Saved, result.Status);
        Assert.NotNull(result.FileName);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(Path.Combine(avatars.Folder, result.FileName)));
        Assert.False(File.Exists(Path.Combine(avatars.Folder, previous)));
        Assert.Equal(result.FileName, _app.WithDb(db => db.Users.Single(u => u.Id == user.Id).AvatarFileName));
    }

    [Fact]
    public async Task Removing_a_missing_avatar_returns_nothing_to_remove()
    {
        using var scope = _app.Services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<IAccountProfileService>();
        var user = (await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByIdAsync(_app.Seed.AliceId))!;

        var result = await service.RemoveAvatarAsync(user);

        Assert.Equal(AvatarStatus.NothingToRemove, result.Status);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Reminder_and_calendar_preferences_are_saved(bool enabled)
    {
        using var scope = _app.Services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<IAccountProfileService>();
        var user = (await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByIdAsync(_app.Seed.AliceId))!;

        Assert.Equal(ProfileSaveStatus.Saved, await service.SetOverdueRemindersAsync(user, enabled));
        Assert.Equal(ProfileSaveStatus.Saved, await service.SetCalendarInvitesAsync(user, enabled));

        var saved = _app.WithDb(db => db.Users.Single(u => u.Id == user.Id));
        Assert.Equal(enabled, saved.OverdueRemindersEnabled);
        Assert.Equal(enabled, saved.CalendarInvitesEnabled);
    }
}
