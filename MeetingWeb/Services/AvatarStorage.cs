namespace MeetingWeb.Services;

public interface IAvatarStorage
{
    string Folder { get; }
    Task<string> SaveJpegAsync(string userId, byte[] bytes);
    // mustSucceed: an error that keeps the file (e.g. no access) throws instead of being skipped.
    void Delete(string? fileName, bool mustSucceed = false);
}

public class AvatarStorage : IAvatarStorage
{
    // Avatars are the only public uploads (see the /uploads guard in Program.cs); one current file per user.
    public string Folder { get; }

    public AvatarStorage(IWebHostEnvironment env)
    {
        Folder = Path.Combine(env.WebRootPath, "uploads", "avatars");
    }

    // S10: the file is served publicly as .jpg, so only JPEG content (FF D8 FF) is accepted.
    public static bool IsJpeg(byte[] bytes) =>
        bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF;

    public async Task<string> SaveJpegAsync(string userId, byte[] bytes)
    {
        Directory.CreateDirectory(Folder);
        // A new name per upload busts the browser cache; the previous file is removed so each user keeps one.
        var fileName = $"{userId}-{DateTime.UtcNow.Ticks:x}.jpg";
        await File.WriteAllBytesAsync(Path.Combine(Folder, fileName), bytes);
        return fileName;
    }

    // File names come from our own column, but Path.GetFileName keeps the delete inside the avatar folder.
    // File.Exists also reads as false when the file cannot be reached, so mustSucceed calls File.Delete directly:
    // a missing file is fine, any other failure throws.
    public void Delete(string? fileName, bool mustSucceed = false)
    {
        if (string.IsNullOrEmpty(fileName)) return;
        var path = Path.Combine(Folder, Path.GetFileName(fileName));
        if (mustSucceed) File.Delete(path);
        else if (File.Exists(path)) File.Delete(path);
    }
}
