namespace TestMap.Models.Configuration.AiProviders;

public enum AiProvider
{
    Amazon,
    GoogleGemini,
    GoogleCloud,
    CustomOpenAi,
    Ollama,
    OpenAi,
    Anthropic,

    /// <summary>No model was asked: TestMap made the attempt itself.</summary>
    None
}