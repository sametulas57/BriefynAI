namespace MeetingWeb.Services.PublicSite;

// The one list of recording types: the upload page (hint, file picker), its check (Pages/Upload.cshtml.cs) and the
// home page FAQ all read it. The size limit uses the same Upload:MaxMegabytes setting as uploads.
public sealed class UploadRules(IConfiguration configuration)
{
    public static IReadOnlyList<string> Extensions { get; } = [".mp3", ".wav", ".m4a"];

    // For the file picker: ".mp3,.wav,.m4a".
    public static string Accept { get; } = string.Join(",", Extensions);

    // The list as text, the last one joined with the given word: ".mp3, .wav veya .m4a".
    public static string ExtensionList(string lastJoiner) =>
        string.Join(", ", Extensions.SkipLast(1)) + " " + lastJoiner + " " + Extensions[^1];

    public int MaxMegabytes => configuration.GetValue("Upload:MaxMegabytes", 300);
}
