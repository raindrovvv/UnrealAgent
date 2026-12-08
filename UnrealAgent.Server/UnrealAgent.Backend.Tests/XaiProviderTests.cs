using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Http;
using UnrealAgent.Backend.Auth;
using UnrealAgent.Backend.Chat;
using UnrealAgent.Backend.Conversation;
using UnrealAgent.Backend.Core;
using UnrealAgent.Backend.Model;
using UnrealAgent.Backend.Model.Models;
using UnrealAgent.Backend.Prompt;
using UnrealAgent.Backend.Provider;
using UnrealAgent.Backend.Skill;
using UnrealAgent.Backend.Tool;
using Xunit;

namespace UnrealAgent.Backend.Tests;

public sealed class XaiProviderTests
{
    private const string FakeXaiKey = "test-xai-key";

    [Fact]
    public void Model_registry_includes_grok_4_7()
    {
        ModelRegistry Registry = new();
        Registry.DiscoverModels(typeof(Grok47).Assembly);

        IModel Model = Assert.IsType<Grok47>(Registry.FindById(Grok47.ModelId));
        Assert.Equal("Grok 4.7", Model.DisplayName);
        Assert.Equal(AuthConfig.XaiProvider, Model.Provider);
        Assert.Equal(500_000, Model.ContextWindow);
        Assert.Equal(32_000, Model.MaxOutputTokens);
        Assert.True(Model.bSupportsVision);
        Assert.False(Model.bUsesMaxCompletionTokens);
    }

    [Fact]
    public void Endpoint_map_sends_xai_to_api_xai_and_keeps_existing_hosts()
    {
        AuthConfig Auth = new();
        RedirectConfig(Auth);
        Auth.SetApiKey(AuthConfig.XaiProvider, FakeXaiKey);
        Auth.SetApiKey(AuthConfig.OpenAIProvider, "test-openai-key");
        Auth.SetApiKey(AuthConfig.DeepSeekProvider, "test-deepseek-key");

        Assert.True(OpenAICompatEndpoints.TryResolve(AuthConfig.XaiProvider, Auth, out string XaiUrl, out string XaiKey));
        Assert.Equal(OpenAICompatEndpoints.XaiBaseUrl, XaiUrl);
        Assert.Equal(FakeXaiKey, XaiKey);

        Assert.True(OpenAICompatEndpoints.TryResolve(AuthConfig.OpenAIProvider, Auth, out string OpenAIUrl, out _));
        Assert.Equal("https://api.openai.com/v1", OpenAIUrl);
        Assert.True(OpenAICompatEndpoints.TryResolve(AuthConfig.DeepSeekProvider, Auth, out string DeepSeekUrl, out _));
        Assert.Equal("https://api.deepseek.com", DeepSeekUrl);
        Assert.False(OpenAICompatEndpoints.TryResolve("unknown", Auth, out _, out _));
    }

    [Fact]
    public void Api_key_uses_settings_then_environment()
    {
        Environment.SetEnvironmentVariable("XAI_API_KEY", "env-xai-key");
        try
        {
            AuthConfig FromEnv = new();
            Assert.Equal("env-xai-key", FromEnv.XaiApiKey);
            Assert.False(FromEnv.HasStoredApiKey(AuthConfig.XaiProvider));

            AuthConfig Stored = new();
            RedirectConfig(Stored);
            Stored.SetApiKey(AuthConfig.XaiProvider, FakeXaiKey);
            Assert.True(Stored.HasStoredApiKey(AuthConfig.XaiProvider));
            Assert.Equal(FakeXaiKey, Stored.XaiApiKey);

            Stored.SetApiKey(AuthConfig.XaiProvider, "  ");
            Assert.False(Stored.HasStoredApiKey(AuthConfig.XaiProvider));
            Assert.Equal("env-xai-key", Stored.XaiApiKey);
        }
        finally
        {
            Environment.SetEnvironmentVariable("XAI_API_KEY", null);
        }
    }

    [Fact]
    public async Task Missing_key_returns_guidance_and_does_not_call_http()
    {
        Environment.SetEnvironmentVariable("XAI_API_KEY", null);

        RecordingHandler Handler = new();
        OpenAICompatProvider Provider = CreateProvider(Handler, SelectGrok: true);
        MessageSpan Span = new() { UserInput = new UserInput("what is a light?") };

        List<ChatEvent> Events = [];
        await foreach (ChatEvent Event in Provider.StreamTurnAsync(Span, null!, CancellationToken.None))
            Events.Add(Event);

        Assert.Equal(0, Handler.CallCount);
        ChatEvent.System System = Assert.IsType<ChatEvent.System>(Events[0]);
        Assert.Contains("XAI_API_KEY", System.Content, StringComparison.Ordinal);
        Assert.IsType<ChatEvent.Done>(Events[1]);
    }

    [Fact]
    public void Provider_factory_routes_xai_through_openai_compat()
    {
        OpenAICompatProvider Provider = CreateProvider(new RecordingHandler(), SelectGrok: true);
        ProviderFactory Factory = new([Provider]);

        Assert.Same(Provider, Factory.GetProvider(AuthConfig.XaiProvider));
        Assert.Same(Provider, Factory.GetProvider(AuthConfig.OpenAIProvider));
        Assert.Same(Provider, Factory.GetProvider(AuthConfig.DeepSeekProvider));
    }

    [Fact]
    public async Task Text_request_posts_to_xai_chat_completions_with_bearer_key()
    {
        Environment.SetEnvironmentVariable("XAI_API_KEY", null);

        RecordingHandler Handler = new()
        {
            ResponseBody = """
                data: {"choices":[{"delta":{"content":"hello from grok"}}]}

                data: {"choices":[{"delta":{},"finish_reason":"stop"}]}

                data: [DONE]

                """
        };
        OpenAICompatProvider Provider = CreateProvider(Handler, SelectGrok: true, ApiKey: FakeXaiKey);
        UserInput Input = new("what is a light?");
        Assert.True(Input.bUseFastTextPath);
        MessageSpan Span = new() { UserInput = Input };

        List<ChatEvent> Events = [];
        await foreach (ChatEvent Event in Provider.StreamTurnAsync(Span, null!, CancellationToken.None))
            Events.Add(Event);

        Assert.Equal(1, Handler.CallCount);
        Assert.NotNull(Handler.LastRequest);
        Assert.Equal("https://api.x.ai/v1/chat/completions", Handler.LastRequest!.RequestUri?.AbsoluteUri);
        Assert.Equal("Bearer", Handler.LastRequest.Headers.Authorization?.Scheme);
        Assert.Equal(FakeXaiKey, Handler.LastRequest.Headers.Authorization?.Parameter);

        string BodyText = Handler.LastBody ?? "";
        Assert.NotEmpty(BodyText);
        JsonNode Body = JsonNode.Parse(BodyText)!;
        Assert.Equal(Grok47.ModelId, Body["model"]?.GetValue<string>());
        Assert.Equal(true, Body["stream"]?.GetValue<bool>());
        Assert.Equal(2048, Body["max_tokens"]?.GetValue<int>());
        Assert.Null(Body["max_completion_tokens"]);

        Assert.Contains(Events, Event => Event is ChatEvent.Assistant { Content: "hello from grok" });
        Assert.IsType<ChatEvent.Done>(Events[^1]);
        Assert.DoesNotContain(Events, Event => Event is ChatEvent.System);
    }

    [Fact]
    public async Task Single_chunk_tool_call_becomes_execute_tools()
    {
        string Arguments = """{"location":"Seoul"}""";
        string Payload = new JsonObject
        {
            ["choices"] = new JsonArray
            {
                new JsonObject
                {
                    ["delta"] = new JsonObject
                    {
                        ["tool_calls"] = new JsonArray
                        {
                            new JsonObject
                            {
                                ["index"] = 0,
                                ["id"] = "call_abc",
                                ["type"] = "function",
                                ["function"] = new JsonObject
                                {
                                    ["name"] = "get_temperature",
                                    ["arguments"] = Arguments
                                }
                            }
                        }
                    },
                    ["finish_reason"] = "tool_calls"
                }
            }
        }.ToJsonString();
        RecordingHandler Handler = new()
        {
            ResponseBody = $"data: {Payload}\n\ndata: [DONE]\n\n"
        };

        OpenAICompatRequest Request = new(
            OpenAICompatEndpoints.XaiBaseUrl,
            FakeXaiKey,
            Grok47.ModelId,
            "system",
            [],
            [],
            256,
            bUseMaxCompletionTokens: false);

        OpenAICompatStream Stream = new(new HttpClient(Handler, disposeHandler: false));
        List<ChatEvent> Events = [];
        await foreach (ChatEvent Event in Stream.StreamAsync(Request, CancellationToken.None))
            Events.Add(Event);

        Assert.Equal("https://api.x.ai/v1/chat/completions", Handler.LastRequest?.RequestUri?.AbsoluteUri);
        Assert.Equal(FakeXaiKey, Handler.LastRequest?.Headers.Authorization?.Parameter);
        Assert.Empty(Events);

        ApiStreamSpan.Result Result = Stream.Complete();
        ApiStreamSpan.Result.ExecuteTools Tools = Assert.IsType<ApiStreamSpan.Result.ExecuteTools>(Result);
        Block.ToolUse Call = Assert.Single(Tools.ToolCalls);
        Assert.Equal("call_abc", Call.Id);
        Assert.Equal("get_temperature", Call.Name);
        Assert.Equal(Arguments, Call.InputJson);
    }

    private static OpenAICompatProvider CreateProvider(RecordingHandler Handler, bool SelectGrok, string? ApiKey = null)
    {
        ModelRegistry Registry = new();
        Registry.DiscoverModels(typeof(Grok47).Assembly);
        ModelSettings Settings = new(Registry);
        RedirectConfig(Settings);
        if (SelectGrok)
            Settings.Select(Registry.FindById(Grok47.ModelId)!);

        AuthConfig Auth = new();
        RedirectConfig(Auth);
        if (ApiKey is not null)
            Auth.SetApiKey(AuthConfig.XaiProvider, ApiKey);

        ToolRegistry Tools = new(EmptyServices.Instance);
        PromptBuilder Prompts = new(Tools, Settings, new SkillRegistry(), new DocsRagService());
        return new OpenAICompatProvider(
            new SingleHandlerFactory(Handler),
            Auth,
            Prompts,
            Tools,
            new ToolExecutor(Tools),
            Settings);
    }

    private static void RedirectConfig(object Target)
    {
        string Dir = Path.Combine(TestHost.Home, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Dir);
        string FileName = Target is ModelSettings ? "ModelSettings.json" : "AuthConfig.json";
        FieldInfo? Field = Target.GetType().GetField("ConfigPath", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(Field);
        Field.SetValue(Target, Path.Combine(Dir, FileName));
    }

    private sealed class EmptyServices : IServiceProvider
    {
        public static readonly EmptyServices Instance = new();
        public object? GetService(Type serviceType) => null;
    }

    private sealed class SingleHandlerFactory(HttpMessageHandler Handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(Handler, disposeHandler: false);
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        public int CallCount { get; private set; }
        public HttpRequestMessage? LastRequest { get; private set; }
        public string? LastBody { get; private set; }
        public string ResponseBody { get; init; } = "data: [DONE]\n\n";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            CallCount++;
            LastRequest = request;
            LastBody = request.Content is null
                ? null
                : await request.Content.ReadAsStringAsync(cancellationToken);

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(ResponseBody, Encoding.UTF8, "text/event-stream")
            };
        }
    }
}
