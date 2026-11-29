using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SchoolMS.AI.Llm;

public interface ILlmClient
{
    string Name { get; }
    /// <summary>Returns the model's reply to one system + user message, asked to be a JSON object.</summary>
    Task<string> CompleteJsonAsync(string system, string user, CancellationToken ct);
}

/// <summary>Ollama (https://ollama.com): free models that run on this computer; no data leaves it.</summary>
public sealed class OllamaClient(HttpClient http, string baseUrl, string model) : ILlmClient
{
    public string Name => "Ollama " + model;

    public async Task<string> CompleteJsonAsync(string system, string user, CancellationToken ct)
    {
        var body = new
        {
            model,
            stream = false,
            format = "json",
            options = new { temperature = 0, num_ctx = 8192 },
            messages = new[] { new { role = "system", content = system }, new { role = "user", content = user } },
        };
        using var response = await http.PostAsJsonAsync(baseUrl.TrimEnd('/') + "/api/chat", body, ct);
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadFromJsonAsync<JsonNode>(cancellationToken: ct);
        return json?["message"]?["content"]?.GetValue<string>() ?? throw new JsonException("Model ne khali jawab diya.");
    }
}

/// <summary>Any "/chat/completions" service (Groq, Gemini, OpenRouter, LM Studio ...).</summary>
public sealed class OpenAiCompatibleClient(HttpClient http, string baseUrl, string model, string apiKey) : ILlmClient
{
    public string Name => model;

    public async Task<string> CompleteJsonAsync(string system, string user, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, baseUrl.TrimEnd('/') + "/chat/completions");
        if (apiKey.Length > 0) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        request.Content = JsonContent.Create(new
        {
            model,
            temperature = 0,
            response_format = new { type = "json_object" },
            messages = new[] { new { role = "system", content = system }, new { role = "user", content = user } },
        });
        using var response = await http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadFromJsonAsync<JsonNode>(cancellationToken: ct);
        return json?["choices"]?[0]?["message"]?["content"]?.GetValue<string>() ?? throw new JsonException("Model ne khali jawab diya.");
    }
}
