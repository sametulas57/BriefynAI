using System.Text;
using MeetingWeb.Services;

namespace MeetingWeb.Tests.Features
{
    public class EmailMessageTests
    {
        [Fact]
        public void BuildMessage_preserves_headers_and_utf8_plain_text_with_one_html_alternative()
        {
            const string subject = "İş planı: ç, ğ, ı, İ, ş";
            const string text = "İçerik: ç, ğ, ı, İ, ş\nHaftalık görüşme";
            const string html = "<p>İçerik: ç, ğ, ı, İ, ş</p>";

            using var message = EmailService.BuildMessage("sender@example.test", "Gönderen İşi", "recipient@example.test", subject, text, html);

            Assert.Equal("sender@example.test", message.From!.Address);
            Assert.Equal("Gönderen İşi", message.From.DisplayName);
            Assert.Equal("recipient@example.test", Assert.Single(message.To).Address);
            Assert.Equal(subject, message.Subject);
            Assert.False(message.IsBodyHtml);
            Assert.Equal(text, message.Body);
            Assert.Equal(Encoding.UTF8, message.SubjectEncoding);
            Assert.Equal(Encoding.UTF8, message.HeadersEncoding);
            Assert.Equal(Encoding.UTF8, message.BodyEncoding);
            var view = Assert.Single(message.AlternateViews);
            Assert.Equal("text/html", view.ContentType.MediaType);
            using var reader = new StreamReader(view.ContentStream);
            Assert.Equal(html, reader.ReadToEnd());
        }

        [Fact]
        public void BuildSeriesAgendaSubject_collapses_line_breaks()
        {
            Assert.Equal("Gündem: Haftalık Plan", EmailService.BuildSeriesAgendaSubject("Haftalık\r\nPlan"));
        }
    }
}
