using SchoolMS.AI;
using SchoolMS.AI.Llm;

namespace SchoolMS.Web.Utils;

public static class AssistantSetup
{
    /// <summary>Registers the AI assistant from the "Ai" settings. It reads ConnectionStrings:AiReadOnly when set, else
    /// Ai:ConnectionString, else the site's own database.</summary>
    public static void AddAssistant(this IServiceCollection services, IConfiguration config, string siteConnection)
    {
        var options = config.GetSection("Ai").Get<AssistantOptions>() ?? new AssistantOptions();
        var connection = new[] { config.GetConnectionString("AiReadOnly"), options.ConnectionString, siteConnection }
            .First(s => !string.IsNullOrWhiteSpace(s))!;
        services.AddSingleton(options);
        services.AddSingleton(sp =>
        {
            var log = sp.GetRequiredService<ILoggerFactory>().CreateLogger("Assistant");
            return new AssistantService(options, connection, CreateModel(options, log), (message, ex) => log.LogError(ex, "{Message}", message));
        });
    }

    static ILlmClient? CreateModel(AssistantOptions o, ILogger log)
    {
        var provider = (o.Provider ?? "").Trim().ToLowerInvariant();
        if (provider is "" or "none") return null;
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(Math.Max(5, o.LlmTimeoutSeconds) + 5) };
        var key = string.IsNullOrWhiteSpace(o.ApiKey) ? Environment.GetEnvironmentVariable("AI_API_KEY") ?? "" : o.ApiKey;
        switch (provider)
        {
            case "ollama":
                return new OllamaClient(http, Or(o.BaseUrl, "http://localhost:11434"), Or(o.Model, "qwen2.5:3b"));
            case "openai" when !string.IsNullOrWhiteSpace(o.BaseUrl) && !string.IsNullOrWhiteSpace(o.Model):
                return new OpenAiCompatibleClient(http, o.BaseUrl, o.Model, key);
            default:
                log.LogWarning("Ai:Provider '{Provider}' is not usable (OpenAI needs BaseUrl and Model). Using the built-in engine.", o.Provider);
                return null;
        }
    }

    static string Or(string value, string fallback) => string.IsNullOrWhiteSpace(value) ? fallback : value;
}
