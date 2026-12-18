namespace Apps.Intento.Constants;

public static class IntentoLqaApiConstants
{
    public const string ProviderId = "ai.text.lqa.intento.genai_workflow";
    public const string EvaluatePath = "/ai/text/lqa";
    public const string ProfileReference = "https://api.inten.to/ai/text/lqa";

    public const int MaxTextBytes = 60_000;

    public const int MaxParallelRequests = 20;

    public static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);
}
