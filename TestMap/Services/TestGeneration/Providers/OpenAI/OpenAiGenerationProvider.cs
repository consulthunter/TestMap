using System.ClientModel;
using System.ClientModel.Primitives;
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.Connectors.OpenAI;
using OpenAI;
using TestMap.Models.Configuration.AiProviders;
using TestMap.Models.Configuration.AiProviders.OpenAI;
using TestMap.Services.ModelCalls;
using TestMap.Services.TestGeneration.Providers.Abstractions;

namespace TestMap.Services.TestGeneration.Providers.OpenAI;

public class OpenAiGenerationProvider : SemanticKernelGenerationProviderBase
{
    public override AiProvider Provider => AiProvider.OpenAi;

    public override Task CreateAsync(
        IAiProviderConfig providerConfig,
        AiProviderMode mode,
        CancellationToken cancellationToken = default)
    {
        var config = providerConfig as OpenAiConfig
                     ?? throw new InvalidOperationException("OpenAI config was not provided.");

        // An HttpClient given to Semantic Kernel itself would take away the SDK's own time limit and retries.
        var client = new OpenAIClient(
            new ApiKeyCredential(config.ApiKey),
            new OpenAIClientOptions
            {
                OrganizationId = string.IsNullOrWhiteSpace(config.OrgId) ? null : config.OrgId,
                Transport = new HttpClientPipelineTransport(new HttpClient(new UsageHandler()) { Timeout = Timeout.InfiniteTimeSpan })
            });
        var service = new OpenAIChatCompletionService(config.Model, client);

        Initialize(mode, service, service);
        return Task.CompletedTask;
    }

    protected override PromptExecutionSettings CreateExecutionSettings(double temperature)
    {
        return new OpenAIPromptExecutionSettings
        {
            Temperature = temperature
        };
    }
}