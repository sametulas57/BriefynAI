namespace MeetingWeb.Services;

public enum ShareRecipientsError { None, TooManyExtras, InvalidExtras, NoRecipients }

public record ShareRecipientsResult(ShareRecipientsError Error, IReadOnlyList<string> Recipients, IReadOnlyList<string> InvalidExtras);

// Addresses outside the team are allowed for sharing (e.g. a client, or a summary from a personal space), but capped
// per send; together with the hourly share limit this keeps the sender account from being abused.
public static class ShareRecipients
{
    public const int MaxExtraRecipients = 3;

    public static IReadOnlyList<string> ParseExtras(string? extraEmails) => (extraEmails ?? "")
        .Split(new[] { ',', ';', ' ', '\n', '\r', '\t' }, StringSplitOptions.RemoveEmptyEntries)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToList();

    public static bool IsValidEmail(string value)
    {
        try { return new System.Net.Mail.MailAddress(value).Address == value; }
        catch (FormatException) { return false; }
    }

    // Selected emails are kept only when they belong to the team; extras are appended; Distinct(OrdinalIgnoreCase).
    public static ShareRecipientsResult Resolve(IEnumerable<string> selectedEmails, string? extraEmails, IEnumerable<string?> teamEmails)
    {
        var extras = ParseExtras(extraEmails);
        if (extras.Count > MaxExtraRecipients)
            return new ShareRecipientsResult(ShareRecipientsError.TooManyExtras, [], []);

        var invalid = extras.Where(e => !IsValidEmail(e)).ToList();
        if (invalid.Count > 0)
            return new ShareRecipientsResult(ShareRecipientsError.InvalidExtras, [], invalid);

        var members = teamEmails.OfType<string>().ToList();
        var recipients = selectedEmails.Where(e => members.Contains(e, StringComparer.OrdinalIgnoreCase))
            .Concat(extras).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return recipients.Count == 0
            ? new ShareRecipientsResult(ShareRecipientsError.NoRecipients, [], [])
            : new ShareRecipientsResult(ShareRecipientsError.None, recipients, []);
    }
}
