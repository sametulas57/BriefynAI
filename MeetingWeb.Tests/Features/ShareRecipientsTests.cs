using MeetingWeb.Services;

namespace MeetingWeb.Tests.Features;

public class ShareRecipientsTests
{
    [Fact]
    public void Four_extras_are_refused_before_validation()
    {
        var result = ShareRecipients.Resolve([], "a@ornek.test,b@ornek.test,c@ornek.test,bozuk-adres", []);

        Assert.Equal(ShareRecipientsError.TooManyExtras, result.Error);
        Assert.Empty(result.Recipients);
    }

    [Fact]
    public void Invalid_extras_are_listed()
    {
        var result = ShareRecipients.Resolve([], "iyi@ornek.test, bozuk-adres", []);

        Assert.Equal(ShareRecipientsError.InvalidExtras, result.Error);
        Assert.Equal(new[] { "bozuk-adres" }, result.InvalidExtras);
        Assert.Empty(result.Recipients);
    }

    [Fact]
    public void Only_team_selections_are_kept_case_insensitively()
    {
        var result = ShareRecipients.Resolve(["EKIP@ornek.test", "disaridan@ornek.test"], null, [null, "ekip@ornek.test"]);

        Assert.Equal(ShareRecipientsError.None, result.Error);
        Assert.Equal(new[] { "EKIP@ornek.test" }, result.Recipients);
    }

    [Fact]
    public void Empty_selection_and_extras_have_no_recipients()
    {
        var result = ShareRecipients.Resolve([], null, []);

        Assert.Equal(ShareRecipientsError.NoRecipients, result.Error);
        Assert.Empty(result.Recipients);
    }

    [Fact]
    public void Duplicate_addresses_across_selections_and_extras_appear_once()
    {
        var result = ShareRecipients.Resolve(["ekip@ornek.test", "EKIP@ornek.test"],
            "EKIP@ornek.test; yeni@ornek.test yeni@ornek.test", ["ekip@ornek.test"]);

        Assert.Equal(ShareRecipientsError.None, result.Error);
        Assert.Equal(new[] { "ekip@ornek.test", "yeni@ornek.test" }, result.Recipients);
    }
}
