using MeetingWeb.Services;
using MeetingWeb.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace MeetingWeb.Tests.Security;

public class AvatarStorageTests : IAsyncLifetime
{
    private readonly BriefynFactory _app = new();

    public Task InitializeAsync() => _app.InitializeAsync();
    public Task DisposeAsync() { _app.Dispose(); return Task.CompletedTask; }

    [Fact]
    public void IsJpeg_accepts_the_jpeg_signature()
    {
        Assert.True(AvatarStorage.IsJpeg(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0 }));
    }

    [Fact]
    public void IsJpeg_rejects_png_and_short_content()
    {
        Assert.False(AvatarStorage.IsJpeg(new byte[] { 0x89, 0x50, 0x4E, 0x47 }));
        Assert.False(AvatarStorage.IsJpeg(new byte[] { 0xFF, 0xD8 }));
    }

    [Fact]
    public async Task SaveJpeg_writes_bytes_in_the_avatar_folder_with_a_user_prefix()
    {
        var storage = _app.Services.GetRequiredService<IAvatarStorage>();
        Directory.Delete(storage.Folder);
        var bytes = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0 };

        var fileName = await storage.SaveJpegAsync(_app.Seed.AliceId, bytes);

        Assert.Equal(Path.Combine(_app.WebRoot, "uploads", "avatars"), storage.Folder);
        Assert.StartsWith(_app.Seed.AliceId + "-", fileName);
        Assert.EndsWith(".jpg", fileName);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(Path.Combine(storage.Folder, fileName)));
    }

    [Fact]
    public void Delete_keeps_files_outside_the_avatar_folder()
    {
        var storage = _app.Services.GetRequiredService<IAvatarStorage>();
        var outside = Path.Combine(_app.WebRoot, "uploads", "x");
        var inside = Path.Combine(storage.Folder, "x");
        File.WriteAllText(outside, "outside");
        File.WriteAllText(inside, "inside");

        storage.Delete("../x");

        Assert.True(File.Exists(outside));
        Assert.False(File.Exists(inside));
    }

    [Fact]
    public void Delete_null_does_nothing()
    {
        var storage = _app.Services.GetRequiredService<IAvatarStorage>();

        storage.Delete(null);

        Assert.Empty(Directory.GetFiles(storage.Folder));
    }
}
