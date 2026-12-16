using System.Collections.Specialized;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Web;
using Google.Apis.Gmail.v1;
using Google.Apis.Http;
using Google.Apis.Services;
using Tidybox.Sync;

namespace Tidybox.Tests;

public sealed class GmailMailboxTests : IDisposable
{
    private readonly StubGmail _stub = new();
    private readonly GmailService _gmail;

    public GmailMailboxTests() =>
        _gmail = new GmailService(new BaseClientService.Initializer
        {
            HttpClientFactory = _stub,
            ApplicationName = "Tidybox.Tests",
            GZipEnabled = false,
        });

    public void Dispose() => _gmail.Dispose();

    [Fact]
    public async Task EnsureLabel_ReusesExistingLabelWhateverTheCase()
    {
        _stub.Labels = """{"labels":[{"id":"Label_1","name":"hub"},{"id":"Label_2","name":"HUB/!claude-login"}]}""";

        var id = await Mailbox().EnsureLabelAsync("Hub/!Claude-Login", CancellationToken.None);

        Assert.Equal("Label_2", id);
        Assert.Empty(_stub.CreatedLabels);
    }

    [Fact]
    public async Task EnsureLabel_NestsNewChildUnderExistingParentSpelling()
    {
        _stub.Labels = """{"labels":[{"id":"Label_1","name":"hub"}]}""";

        await Mailbox().EnsureLabelAsync("Hub/!Claude-Login", CancellationToken.None);

        Assert.Equal(["hub/!Claude-Login"], _stub.CreatedLabels);
    }

    [Fact]
    public async Task EnsureLabel_CreatesMissingParentThenChild()
    {
        var id = await Mailbox().EnsureLabelAsync("Hub/!Claude-Login", CancellationToken.None);

        Assert.Equal(["Hub", "Hub/!Claude-Login"], _stub.CreatedLabels);
        Assert.Equal("Created_2", id);
    }

    [Fact]
    public async Task ListHistorySince_KeepsFirstPageHistoryIdAndEveryChangeInOrder()
    {
        _stub.HistoryPages[""] = """
            {"history":[{"id":"101","messagesAdded":[
              {"message":{"id":"m1","labelIds":["INBOX"]}},
              {"message":{"id":"d1","labelIds":["DRAFT"]}}]}],
             "historyId":"200","nextPageToken":"p2"}
            """;
        _stub.HistoryPages["p2"] = """
            {"history":[
              {"id":"102","labelsAdded":[{"message":{"id":"m0"},"labelIds":["STARRED"]}]},
              {"id":"103","labelsRemoved":[{"message":{"id":"m0"},"labelIds":["UNREAD","INBOX"]}]},
              {"id":"104","messagesDeleted":[{"message":{"id":"m9"}}]}],
             "historyId":"250"}
            """;

        var page = await Mailbox().ListHistorySinceAsync(100, CancellationToken.None);

        Assert.Equal(
        [
            (HistoryKind.Added, "m1", "INBOX"),
            (HistoryKind.Added, "d1", "DRAFT"),
            (HistoryKind.LabelsAdded, "m0", "STARRED"),
            (HistoryKind.LabelsRemoved, "m0", "UNREAD,INBOX"),
            (HistoryKind.Deleted, "m9", ""),
        ], page.Changes.Select(c => (c.Kind, c.MessageId, string.Join(',', c.LabelIds))));
        Assert.Equal(200UL, page.LatestHistoryId);
        Assert.All(_stub.HistoryQueries, q => Assert.Equal(
            ["labelAdded", "labelRemoved", "messageAdded", "messageDeleted"], q.GetValues("historyTypes")!.Order()));
    }

    [Fact]
    public async Task GetMetadata_ReadsThreadDateAndListHeaders()
    {
        var meta = await Mailbox().GetMetadataAsync("m1", CancellationToken.None);

        Assert.Equal("t1", meta!.ThreadId);
        Assert.Equal(new DateTime(2026, 12, 8, 7, 30, 0, DateTimeKind.Utc), meta.InternalDateUtc);
        Assert.Equal(["INBOX", "UNREAD"], meta.LabelIds);
        Assert.Equal(new MessageHeader("List-Id", "News <news.shop.example>"), Assert.Single(meta.Headers));
        Assert.Contains("List-Id", _stub.MetadataQuery!.GetValues("metadataHeaders")!);
        Assert.Contains("List-Unsubscribe", _stub.MetadataQuery!.GetValues("metadataHeaders")!);
    }

    [Fact]
    public async Task GetInboxUnread_CountsUnreadConversations()
    {
        var unread = await Mailbox().GetInboxUnreadAsync(CancellationToken.None);

        Assert.Equal(7, unread);
    }

    [Fact]
    public async Task ListMessageIds_SearchFindingNothing_ComesBackEmptyNotNull()
    {
        _stub.MessageList = "";

        var page = await Mailbox().ListMessageIdsAsync("in:inbox has:nouserlabels", null, CancellationToken.None);

        Assert.Empty(page.Ids);
        Assert.Null(page.NextPageToken);
    }

    [Fact]
    public async Task ListHistorySince_ExpiredHistory_Throws()
    {
        _stub.HistoryNotFound = true;

        await Assert.ThrowsAsync<HistoryExpiredException>(
            () => Mailbox().ListHistorySinceAsync(100, CancellationToken.None));
    }

    private GmailMailbox Mailbox() => new(_gmail, new GmailQuota(TimeSpan.Zero));

    private sealed class StubGmail : HttpClientFactory
    {
        public string Labels { get; set; } = """{"labels":[]}""";
        public Dictionary<string, string> HistoryPages { get; } = [];
        public bool HistoryNotFound { get; set; }
        public List<string> CreatedLabels { get; } = [];
        public List<NameValueCollection> HistoryQueries { get; } = [];
        public NameValueCollection? MetadataQuery { get; private set; }
        public string MessageList { get; set; } = """{"messages":[{"id":"m1"}]}""";

        protected override HttpMessageHandler CreateHandler(CreateHttpClientArgs args) => new Handler(this);

        private sealed class Handler(StubGmail stub) : HttpMessageHandler
        {
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                var uri = request.RequestUri!;
                if (uri.AbsolutePath.EndsWith("/labels/INBOX") && request.Method == HttpMethod.Get)
                    return Json(HttpStatusCode.OK, """{"id":"INBOX","messagesUnread":9,"threadsUnread":7}""");

                if (uri.AbsolutePath.EndsWith("/labels") && request.Method == HttpMethod.Get)
                    return Json(HttpStatusCode.OK, stub.Labels);

                if (uri.AbsolutePath.EndsWith("/labels") && request.Method == HttpMethod.Post)
                {
                    var name = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken)).RootElement.GetProperty("name").GetString()!;
                    stub.CreatedLabels.Add(name);
                    return Json(HttpStatusCode.OK, JsonSerializer.Serialize(new { id = $"Created_{stub.CreatedLabels.Count}", name }));
                }

                if (uri.AbsolutePath.EndsWith("/history"))
                {
                    if (stub.HistoryNotFound)
                        return Json(HttpStatusCode.NotFound, """{"error":{"code":404,"message":"Requested entity was not found.","errors":[{"reason":"notFound"}]}}""");
                    var query = HttpUtility.ParseQueryString(uri.Query);
                    stub.HistoryQueries.Add(query);
                    return Json(HttpStatusCode.OK, stub.HistoryPages[query["pageToken"] ?? ""]);
                }

                if (uri.AbsolutePath.EndsWith("/messages") && request.Method == HttpMethod.Get)
                    return Json(HttpStatusCode.OK, stub.MessageList);

                if (uri.AbsolutePath.EndsWith("/messages/m1") && request.Method == HttpMethod.Get)
                {
                    stub.MetadataQuery = HttpUtility.ParseQueryString(uri.Query);
                    return Json(HttpStatusCode.OK, """
                        {"threadId":"t1","labelIds":["INBOX","UNREAD"],"internalDate":"1796715000000",
                         "payload":{"headers":[{"name":"List-Id","value":"News <news.shop.example>"}]}}
                        """);
                }

                throw new InvalidOperationException($"Unexpected request {request.Method} {uri}");
            }

            private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
                new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }
}
