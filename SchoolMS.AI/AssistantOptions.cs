namespace SchoolMS.AI;

/// <summary>appsettings.json section "Ai". Every value is optional; the defaults need no AI model and no internet.</summary>
public sealed class AssistantOptions
{
    public bool Enabled { get; set; } = true;

    /// <summary>Database the assistant READS from. Empty = the site's DefaultConnection
    /// (ConnectionStrings:AiReadOnly wins over both).</summary>
    public string ConnectionString { get; set; } = "";

    /// <summary>"None" (built-in Hinglish/English engine only), "Ollama" (free, runs on this PC) or
    /// "OpenAI" (any OpenAI-compatible endpoint, e.g. a free tier of Groq / Gemini / OpenRouter).</summary>
    public string Provider { get; set; } = "None";
    public string BaseUrl { get; set; } = "";
    public string Model { get; set; } = "";
    public string ApiKey { get; set; } = "";

    /// <summary>"Fallback": the model is asked only when the built-in engine is unsure (faster, more predictable).
    /// "Primary": the model is asked first, the built-in engine is the backup.</summary>
    public string LlmMode { get; set; } = "Fallback";

    public int LlmTimeoutSeconds { get; set; } = 90;
    public int QueryTimeoutSeconds { get; set; } = 30;
    /// <summary>Rows shown inside the chat (totals are always calculated on ALL rows).</summary>
    public int ChatRowLimit { get; set; } = 100;
    public int ExportRowLimit { get; set; } = 10000;
}
