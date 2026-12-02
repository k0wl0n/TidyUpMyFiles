using System.Net.Http;
using System.Text;
using System.Text.Json;
using TidyUpMyFiles.Core.AI;
using TidyUpMyFiles.Core.Engine;
using TidyUpMyFiles.Core.Execution;
using TidyUpMyFiles.Core.Model;
using TidyUpMyFiles.Core.Storage;

namespace TidyUpMyFiles.Core.Tests;

/// <summary>Ports AITests from the macOS tests; nothing here goes over the network.</summary>
public sealed class AITests : SandboxTest
{
    private sealed class ScriptedProvider(string reply) : IAIProvider
    {
        public string User { get; private set; } = "";

        public Task<string> CompleteAsync(string system, string user, CancellationToken cancellationToken)
        {
            User = user;
            return Task.FromResult(reply);
        }
    }

    private sealed class FakeTransport(int status, string body) : IHttpTransport
    {
        public HttpRequestMessage? Request { get; private set; }

        public string? RequestBody { get; private set; }

        public async Task<(int Status, byte[] Body)> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Request = request;
            RequestBody = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return (status, Encoding.UTF8.GetBytes(body));
        }
    }

    private AISettings Settings(bool allow, bool contents = false) => new()
    {
        Enabled = true,
        AllowedFolders = allow ? [Inbox] : [],
        ReadContentsFolders = contents ? [Inbox] : [],
    };

    private AISorter Sorter(IAIProvider provider, AISettings settings) => new(provider, settings, Guard);

    [Fact]
    public async Task OnlyNamesAndMetadataAreSentByDefault()
    {
        var file = MakeFile("notes.txt", contents: "secret diary");
        var provider = new ScriptedProvider("""{"suggestions":[{"file":"notes.txt","category":"Notes","destination":"~/Documents/Notes"}]}""");
        var folder = new WatchedFolder(Inbox);

        var items = await Sorter(provider, Settings(allow: true)).SuggestAsync(folder, [file]);
        Assert.DoesNotContain("secret diary", provider.User, StringComparison.Ordinal);
        Assert.Contains("notes.txt", provider.User, StringComparison.Ordinal);
        Assert.Single(items);
        Assert.Equal(RuleMode.Preview, items[0].Rule.Mode);
        Assert.True(Exists(file), "suggesting changes nothing");

        await Sorter(provider, Settings(allow: true, contents: true)).SuggestAsync(folder, [file]);
        Assert.Contains("secret diary", provider.User, StringComparison.Ordinal);
    }

    [Fact]
    public async Task FoldersOutsideTheAllowlistAreNeverSent()
    {
        var file = MakeFile("a.pdf");
        var provider = new ScriptedProvider("""{"suggestions":[]}""");

        var items = await Sorter(provider, Settings(allow: false)).SuggestAsync(new WatchedFolder(Inbox), [file]);

        Assert.Empty(items);
        Assert.Equal("", provider.User);
    }

    [Fact]
    public async Task SubfoldersAreNotSuggested()
    {
        var folderItem = Path.Combine(Inbox, "Project");
        Directory.CreateDirectory(folderItem);
        var provider = new ScriptedProvider("""{"suggestions":[{"file":"Project","category":"P","destination":"Elsewhere"}]}""");

        var items = await Sorter(provider, Settings(allow: true)).SuggestAsync(new WatchedFolder(Inbox), [folderItem]);

        Assert.Empty(items);
        Assert.Equal("", provider.User);
    }

    [Fact]
    public void UnsafeDestinationsAreDroppedAndRulesCanBeMadePermanent()
    {
        var facts = new[]
        {
            FileFactsReader.Read(MakeFile("invoice.pdf")),
            FileFactsReader.Read(MakeFile("x.txt")),
        };
        var hidden = Path.Combine(Root, "AppData", "Hidden").Replace('\\', '/');
        var suggestions = AISorter.Parse($$"""
            Sure! {"suggestions":[
              {"file":"invoice.pdf","category":"Invoices","destination":"~/Documents/Invoices","new_name":"2026 invoice.pdf"},
              {"file":"x.txt","category":"Bad","destination":"{{hidden}}"}
            ]}
            """);

        var items = Sorter(new ScriptedProvider(""), Settings(allow: true)).Items(suggestions, facts, new WatchedFolder(Inbox));

        Assert.Equal(["Invoices"], items.Select(item => item.Suggestion.Category));
        Assert.Equal(["rename", "move"], items[0].Steps.Select(step => step.Action.Verb));

        var rule = AISorter.PermanentRule(items[0]);
        Assert.Equal(new Condition.FileExtension(["pdf"]), rule.Condition);
        Assert.Equal(RuleMode.Preview, rule.Mode);
        Assert.Equal(["move"], rule.Actions.Select(action => action.Verb));
    }

    [Fact]
    public void ApprovedSuggestionRunsAndCanBeUndone()
    {
        var file = MakeFile("invoice.pdf");
        var facts = new[] { FileFactsReader.Read(file) };
        var folder = new WatchedFolder(Inbox);
        var items = Sorter(new ScriptedProvider(""), Settings(allow: true))
            .Items([new AISuggestion("invoice.pdf", "Bills", "Bills", null)], facts, folder);
        var organizer = new Organizer(new RulesConfig(Folders: [folder]), new AppSettings(), Store, Trash, new NoOpener(), Guard);

        var result = organizer.Approve(items);

        Assert.Equal([ActivityStatus.Done], result.Records.Select(record => record.Status));
        Assert.True(Exists(Path.Combine(Inbox, "Bills", "invoice.pdf")));
        organizer.Undo.UndoLast();
        Assert.True(Exists(file));
    }

    [Fact]
    public void ParseRejectsRepliesWithoutSuggestions()
    {
        Assert.Throws<AIException>(() => AISorter.Parse("no json here"));
        Assert.Throws<AIException>(() => AISorter.Parse("""{"other":1}"""));
        Assert.Throws<AIException>(() => AISorter.Parse("""{"suggestions":[{"category":"x"}]}"""));
    }

    [Fact]
    public async Task AnthropicRequestAndReply()
    {
        var transport = new FakeTransport(200, """{"content":[{"type":"text","text":"{\"suggestions\":[]}"}]}""");
        var provider = new HttpAIProvider(AIProviderKind.Anthropic, "https://api.anthropic.com", "m", "k", transport);

        var reply = await provider.CompleteAsync("s", "u", CancellationToken.None);

        Assert.Equal("""{"suggestions":[]}""", reply);
        var request = transport.Request!;
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("https://api.anthropic.com/v1/messages", request.RequestUri!.AbsoluteUri);
        Assert.Equal("k", request.Headers.GetValues("x-api-key").Single());
        Assert.Equal("2023-06-01", request.Headers.GetValues("anthropic-version").Single());
        Assert.Equal("application/json", request.Content!.Headers.ContentType!.MediaType);
        using var body = JsonDocument.Parse(transport.RequestBody!);
        Assert.Equal("m", body.RootElement.GetProperty("model").GetString());
        Assert.Equal(2048, body.RootElement.GetProperty("max_tokens").GetInt32());
        Assert.Equal("s", body.RootElement.GetProperty("system").GetString());
        Assert.Equal("u", body.RootElement.GetProperty("messages")[0].GetProperty("content").GetString());
    }

    [Fact]
    public async Task OllamaRequestUsesChatPathWithoutKey()
    {
        var transport = new FakeTransport(200, """{"message":{"content":"hi"}}""");
        var provider = new HttpAIProvider(AIProviderKind.Ollama, "http://localhost:11434/", "m", null, transport);

        Assert.Equal("hi", await provider.CompleteAsync("s", "u", CancellationToken.None));

        Assert.Equal("http://localhost:11434/api/chat", transport.Request!.RequestUri!.AbsoluteUri);
        using var body = JsonDocument.Parse(transport.RequestBody!);
        Assert.False(body.RootElement.GetProperty("stream").GetBoolean());
        Assert.Equal("json", body.RootElement.GetProperty("format").GetString());
        Assert.Equal("system", body.RootElement.GetProperty("messages")[0].GetProperty("role").GetString());
    }

    [Fact]
    public async Task OpenAiSendsBearerOnlyWithAKey()
    {
        var withKey = new FakeTransport(200, """{"choices":[{"message":{"content":"ok"}}]}""");
        Assert.Equal("ok", await new HttpAIProvider(AIProviderKind.OpenAI, "https://api.openai.com/v1", "m", "sk", withKey)
            .CompleteAsync("s", "u", CancellationToken.None));
        Assert.Equal("https://api.openai.com/v1/chat/completions", withKey.Request!.RequestUri!.AbsoluteUri);
        Assert.Equal("Bearer sk", withKey.Request.Headers.Authorization!.ToString());

        var withoutKey = new FakeTransport(200, """{"choices":[{"message":{"content":"ok"}}]}""");
        await new HttpAIProvider(AIProviderKind.OpenAI, "http://localhost:1234/v1", "m", null, withoutKey)
            .CompleteAsync("s", "u", CancellationToken.None);
        Assert.Null(withoutKey.Request!.Headers.Authorization);
    }

    [Fact]
    public async Task GeminiRequestAndReply()
    {
        var transport = new FakeTransport(200, """{"candidates":[{"content":{"parts":[{"text":"yo"}]}}]}""");
        var provider = new HttpAIProvider(AIProviderKind.Gemini, "https://generativelanguage.googleapis.com", "gemini-x", "g", transport);

        Assert.Equal("yo", await provider.CompleteAsync("s", "u", CancellationToken.None));

        Assert.Equal("https://generativelanguage.googleapis.com/v1beta/models/gemini-x:generateContent",
            transport.Request!.RequestUri!.AbsoluteUri);
        Assert.Equal("g", transport.Request.Headers.GetValues("x-goog-api-key").Single());
        using var body = JsonDocument.Parse(transport.RequestBody!);
        Assert.Equal("s", body.RootElement.GetProperty("systemInstruction").GetProperty("parts")[0].GetProperty("text").GetString());
        Assert.Equal("user", body.RootElement.GetProperty("contents")[0].GetProperty("role").GetString());
        Assert.Equal("application/json", body.RootElement.GetProperty("generationConfig").GetProperty("responseMimeType").GetString());
    }

    [Fact]
    public async Task ProviderErrorsHavePlainMessages()
    {
        var missingKey = new HttpAIProvider(AIProviderKind.Gemini, "https://x", "m", null, new FakeTransport(200, "{}"));
        var noKey = await Assert.ThrowsAsync<AIException>(() => missingKey.CompleteAsync("", "", CancellationToken.None));
        Assert.Equal("Google Gemini needs an API key (saved in Credential Manager).", noKey.Message);

        var badAddress = new HttpAIProvider(AIProviderKind.Ollama, "not a url", "m", null, new FakeTransport(200, "{}"));
        var bad = await Assert.ThrowsAsync<AIException>(() => badAddress.CompleteAsync("", "", CancellationToken.None));
        Assert.Equal("Not a valid address: not a url", bad.Message);

        var failing = new HttpAIProvider(AIProviderKind.Ollama, "http://localhost:11434", "m", null, new FakeTransport(500, "boom"));
        var http = await Assert.ThrowsAsync<AIException>(() => failing.CompleteAsync("", "", CancellationToken.None));
        Assert.Equal("The AI service answered 500: boom", http.Message);

        var odd = new HttpAIProvider(AIProviderKind.Ollama, "http://localhost:11434", "m", null, new FakeTransport(200, """{"x":1}"""));
        var unexpected = await Assert.ThrowsAsync<AIException>(() => odd.CompleteAsync("", "", CancellationToken.None));
        Assert.Equal("""Could not understand the AI reply: {"x":1}""", unexpected.Message);
    }
}
