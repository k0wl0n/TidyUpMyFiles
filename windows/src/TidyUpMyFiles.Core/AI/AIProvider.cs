using System.Net.Http;
using System.Text;
using System.Text.Json;
using TidyUpMyFiles.Core.Storage;

namespace TidyUpMyFiles.Core.AI;

public interface IAIProvider
{
    /// <summary>Sends one prompt and returns the model's text reply.</summary>
    Task<string> CompleteAsync(string system, string user, CancellationToken cancellationToken);
}

public sealed class AIException(string message) : Exception(message)
{
    public static AIException BadEndpoint(string text) => new($"Not a valid address: {text}");

    public static AIException Http(int status, string body) => new($"The AI service answered {status}: {Prefix(body)}");

    public static AIException UnexpectedReply(string text) => new($"Could not understand the AI reply: {Prefix(text)}");

    public static AIException MissingKey(AIProviderKind kind) =>
        new($"{kind.DisplayName()} needs an API key (saved in Credential Manager).");

    private static string Prefix(string text) => text.Length <= 300 ? text : text[..300];
}

/// <summary>Sends HTTP requests; swappable in tests so nothing goes over the network.</summary>
public interface IHttpTransport
{
    Task<(int Status, byte[] Body)> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken);
}

public sealed class HttpClientTransport : IHttpTransport
{
    // One shared client; the timeout matches the 120 seconds the Mac app allows per request.
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(120) };

    public async Task<(int Status, byte[] Body)> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        using var response = await Client.SendAsync(request, cancellationToken).ConfigureAwait(false);
        return ((int)response.StatusCode, await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false));
    }
}

/// <summary>One provider type speaking the four supported APIs.</summary>
public sealed class HttpAIProvider(AIProviderKind kind, string endpoint, string model, string? apiKey, IHttpTransport? transport = null)
    : IAIProvider
{
    private readonly IHttpTransport transport = transport ?? new HttpClientTransport();

    public AIProviderKind Kind { get; } = kind;

    public HttpRequestMessage MakeRequest(string system, string user)
    {
        var baseAddress = endpoint.Trim('/', ' ');
        var hasKey = !string.IsNullOrEmpty(apiKey);
        var headers = new Dictionary<string, string>();
        string path;
        object body;
        switch (Kind)
        {
            case AIProviderKind.Ollama:
                path = "/api/chat";
                body = new Dictionary<string, object>
                {
                    ["model"] = model,
                    ["stream"] = false,
                    ["format"] = "json",
                    ["messages"] = new[] { Message("system", system), Message("user", user) },
                };
                break;
            case AIProviderKind.OpenAI:
                path = "/chat/completions";
                if (hasKey)
                {
                    headers["Authorization"] = $"Bearer {apiKey}";
                }

                body = new Dictionary<string, object>
                {
                    ["model"] = model,
                    ["messages"] = new[] { Message("system", system), Message("user", user) },
                };
                break;
            case AIProviderKind.Anthropic:
                path = "/v1/messages";
                headers["x-api-key"] = hasKey ? apiKey! : throw AIException.MissingKey(Kind);
                headers["anthropic-version"] = "2023-06-01";
                body = new Dictionary<string, object>
                {
                    ["model"] = model,
                    ["max_tokens"] = 2048,
                    ["system"] = system,
                    ["messages"] = new[] { Message("user", user) },
                };
                break;
            case AIProviderKind.Gemini:
                path = $"/v1beta/models/{model}:generateContent";
                headers["x-goog-api-key"] = hasKey ? apiKey! : throw AIException.MissingKey(Kind);
                body = new Dictionary<string, object>
                {
                    ["systemInstruction"] = new Dictionary<string, object> { ["parts"] = new[] { Text(system) } },
                    ["contents"] = new[]
                    {
                        new Dictionary<string, object> { ["role"] = "user", ["parts"] = new[] { Text(user) } },
                    },
                    ["generationConfig"] = new Dictionary<string, object> { ["responseMimeType"] = "application/json" },
                };
                break;
            default:
                throw new InvalidOperationException($"Unknown provider {Kind}");
        }

        if (!Uri.TryCreate(baseAddress + path, UriKind.Absolute, out var uri)
            || !uri.Scheme.StartsWith("http", StringComparison.Ordinal))
        {
            throw AIException.BadEndpoint(endpoint);
        }

        var request = new HttpRequestMessage(HttpMethod.Post, uri)
        {
            Content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(body)),
        };
        request.Content.Headers.ContentType = new("application/json");
        foreach (var (name, value) in headers)
        {
            request.Headers.TryAddWithoutValidation(name, value);
        }

        return request;
    }

    public async Task<string> CompleteAsync(string system, string user, CancellationToken cancellationToken)
    {
        using var request = MakeRequest(system, user);
        var (status, data) = await transport.SendAsync(request, cancellationToken).ConfigureAwait(false);
        var text = Encoding.UTF8.GetString(data);
        if (status is < 200 or >= 300)
        {
            throw AIException.Http(status, text);
        }

        return ReplyText(text) ?? throw AIException.UnexpectedReply(text);
    }

    private string? ReplyText(string text)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(text);
        }
        catch (JsonException)
        {
            throw AIException.UnexpectedReply(text);
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw AIException.UnexpectedReply(text);
            }

            return Kind switch
            {
                AIProviderKind.Ollama => StringAt(Member(root, "message"), "content"),
                AIProviderKind.OpenAI => StringAt(Member(First(Member(root, "choices")), "message"), "content"),
                AIProviderKind.Anthropic => AnthropicText(Member(root, "content")),
                AIProviderKind.Gemini => StringAt(First(Member(Member(First(Member(root, "candidates")), "content"), "parts")), "text"),
                _ => null,
            };
        }
    }

    private static string? AnthropicText(JsonElement? content)
    {
        if (content is not { ValueKind: JsonValueKind.Array } blocks)
        {
            return null;
        }

        foreach (var block in blocks.EnumerateArray())
        {
            if (StringAt(block, "type") == "text")
            {
                return StringAt(block, "text");
            }
        }

        return null;
    }

    private static JsonElement? Member(JsonElement? element, string name) =>
        element is { ValueKind: JsonValueKind.Object } value && value.TryGetProperty(name, out var found) ? found : null;

    private static JsonElement? First(JsonElement? element) =>
        element is { ValueKind: JsonValueKind.Array } array && array.GetArrayLength() > 0 ? array[0] : null;

    private static string? StringAt(JsonElement? element, string name) =>
        Member(element, name) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

    private static Dictionary<string, object> Message(string role, string content) =>
        new() { ["role"] = role, ["content"] = content };

    private static Dictionary<string, object> Text(string text) => new() { ["text"] = text };
}
