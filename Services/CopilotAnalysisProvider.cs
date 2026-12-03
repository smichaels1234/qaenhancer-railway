using Microsoft.Copilot;

namespace backend.Services;

public interface IAIAnalysisProvider
{
    Task<string> GenerateAsync(string systemPrompt, string userPrompt);
}

public sealed class CopilotAnalysisProvider(IConfiguration configuration) : IAIAnalysisProvider
{
    private static readonly string RuntimeRoot = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "QAEnhancer", "copilot");

    internal static CopilotClient CreateClient(string token) => new(new CopilotClientOptions
    {
        Mode = CopilotClientMode.Empty,
        Runtime = RuntimeConnection.ForDefault(baseDirectory: Path.Combine(RuntimeRoot, Guid.NewGuid().ToString("N"))),
        GitHub = new ClientGitHubOptions { Token = token.Trim(), UseLoggedInUser = false }
    });

    public async Task<string> GenerateAsync(string systemPrompt, string userPrompt)
    {
        var token = configuration["Copilot:Token"];
        var model = configuration["Copilot:Model"];
        if (string.IsNullOrWhiteSpace(token) || string.IsNullOrWhiteSpace(model))
            throw new InvalidOperationException("Configure Copilot:Token and Copilot:Model before running AI analysis.");

        await using var client = CreateClient(token);
        await client.StartAsync();
        var session = await client.CreateSessionAsync(new CreateSessionOptions
        {
            Model = model.Trim(),
            EnableConfigDiscovery = false,
            Tools = new SessionToolOptions { AvailableTools = [] }
        });
        try
        {
            var response = await session.SendAndWaitAsync(new MessageOptions
            {
                Prompt = $"{systemPrompt}\n\n{userPrompt}"
            }, TimeSpan.FromMinutes(5));
            if (string.IsNullOrWhiteSpace(response?.Data.Content))
                throw new InvalidOperationException("Copilot returned an empty response.");
            return response.Data.Content;
        }
        finally
        {
            try
            {
                await session.DisposeAsync();
            }
            finally
            {
                await client.DeleteSessionAsync(session.SessionId);
            }
        }
    }
}
