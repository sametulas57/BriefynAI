using System.Net;
using System.Text.RegularExpressions;
using MeetingWeb.Models;
using MeetingWeb.Tests.Infrastructure;

namespace MeetingWeb.Tests.Security
{
    public class WorkspaceNavigationFixture : IAsyncLifetime
    {
        public BriefynFactory Factory { get; } = new();

        public async Task InitializeAsync()
        {
            await Factory.InitializeAsync();
            // Alice also belongs to workspace B, so she can switch between two companies.
            Factory.WithDb(db =>
            {
                db.WorkspaceMembers.Add(new WorkspaceMember { WorkspaceId = Factory.Seed.WorkspaceB, UserId = Factory.Seed.AliceId, Role = WorkspaceRole.Member });
                return db.SaveChanges();
            });
        }

        public Task DisposeAsync() { Factory.Dispose(); return Task.CompletedTask; }
    }

    // Regression from a browser check: switching company while viewing a meeting summary ended on "page not found".
    // Legitimate navigation must land somewhere useful; outsiders must still learn nothing about the meeting.
    public class WorkspaceNavigationTests : IClassFixture<WorkspaceNavigationFixture>
    {
        private readonly BriefynFactory _app;
        private SeedData S => _app.Seed;

        public WorkspaceNavigationTests(WorkspaceNavigationFixture fixture) => _app = fixture.Factory;

        private static async Task<string> PageTextAsync(HttpClient client, string url) =>
            WebUtility.HtmlDecode(await client.GetStringAsync(url));

        [Fact]
        public async Task History_lists_both_workspaces_under_the_switch_menu()
        {
            var alice = _app.ClientFor(S.AliceId);

            var history = await PageTextAsync(alice, "/History");
            var switchMenu = history[history.IndexOf("Ekip Değiştir", StringComparison.Ordinal)..];
            switchMenu = switchMenu[..switchMenu.IndexOf("</ul>", StringComparison.Ordinal)];

            Assert.Contains("A Şirketi", switchMenu);
            Assert.Contains("B Şirketi", switchMenu);
            Assert.Contains($"/Workspace/Switch?workspaceId={S.WorkspaceA}&returnUrl=/History", switchMenu);
            Assert.Contains($"/Workspace/Switch?workspaceId={S.WorkspaceB}&returnUrl=/History", switchMenu);
        }

        [Fact]
        public async Task History_shows_the_active_workspace_and_highlights_it_after_switching()
        {
            var alice = _app.ClientFor(S.AliceId);
            var history = await PageTextAsync(alice, "/History");
            Assert.Contains("title=\"A Şirketi\"", history);
            Assert.Matches("<h6[^>]*class=\"dropdown-header\">A Şirketi</h6>", history);

            var response = await alice.GetAsync($"/Workspace/Switch?workspaceId={S.WorkspaceB}&returnUrl=/History");

            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            Assert.Equal("/History", response.Headers.Location!.OriginalString);
            history = await PageTextAsync(alice, "/History");
            Assert.Contains("title=\"B Şirketi\"", history);
            Assert.Matches("<h6[^>]*class=\"dropdown-header\">B Şirketi</h6>", history);
            var activeItem = Regex.Match(history, $"<a[^>]*href=\"/Workspace/Switch\\?workspaceId={S.WorkspaceB}&returnUrl=/History\"[^>]*>.*?</a>").Value;
            Assert.Contains("class=\"dropdown-item py-2 text-primary fw-semibold\"", activeItem);
            Assert.Contains("B Şirketi", activeItem);
        }

        [Fact]
        public async Task Switching_company_from_a_meeting_summary_opens_that_companys_history()
        {
            var alice = _app.ClientFor(S.AliceId);
            await alice.GetAsync($"/Details?id={S.MeetingA}");

            // The menu sends only the path as returnUrl (the meeting id is dropped).
            var res = await alice.GetAsync($"/Workspace/Switch?workspaceId={S.WorkspaceB}&returnUrl=/Details");

            Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
            Assert.Equal("/History", res.Headers.Location!.OriginalString);
            var history = await PageTextAsync(alice, "/History");
            Assert.Contains("B gizli toplantı", history);
            Assert.DoesNotContain("A gizli toplantı", history);
        }

        [Fact]
        public async Task Switching_company_from_a_company_wide_page_stays_on_that_page()
        {
            var res = await _app.ClientFor(S.AliceId).GetAsync($"/Workspace/Switch?workspaceId={S.WorkspaceB}&returnUrl=/Workspace/Members");

            Assert.Equal("/Workspace/Members", res.Headers.Location!.OriginalString);
        }

        [Fact]
        public async Task Meeting_page_without_an_id_goes_to_history_instead_of_not_found()
        {
            var res = await _app.ClientFor(S.AliceId).GetAsync("/Details");

            Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
            Assert.Equal("/History", res.Headers.Location!.OriginalString);
        }

        [Fact]
        public async Task Unavailable_meeting_explains_and_reveals_nothing()
        {
            // Carol is only in workspace A; Bob's meeting is in B.
            var carol = _app.ClientFor(S.CarolId);

            var res = await carol.GetAsync($"/Details?id={S.MeetingB}");
            var missing = await carol.GetAsync("/Details?id=999999");

            Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
            Assert.Equal(res.Headers.Location, missing.Headers.Location); // same answer as for an id that does not exist
            var page = await PageTextAsync(carol, res.Headers.Location!.OriginalString);
            Assert.Contains("Bu özet seçili ekipte bulunamadı", page);
            Assert.DoesNotContain("B gizli toplantı", page);
        }
    }
}
