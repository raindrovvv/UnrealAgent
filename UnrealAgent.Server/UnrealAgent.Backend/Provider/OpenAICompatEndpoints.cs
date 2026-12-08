using UnrealAgent.Backend.Auth;

namespace UnrealAgent.Backend.Provider;

/// <summary>
/// OpenAI 호환 Chat Completions 엔드포인트입니다. OpenAI, DeepSeek, xAI(Grok)가 공유합니다.
/// xAI는 <c>https://api.x.ai/v1/chat/completions</c>를 사용합니다. Responses API는 사용하지 않습니다.
/// </summary>
public static class OpenAICompatEndpoints
{
    public const string OpenAIBaseUrl = "https://api.openai.com/v1";
    public const string DeepSeekBaseUrl = "https://api.deepseek.com";
    public const string XaiBaseUrl = "https://api.x.ai/v1";

    public static bool TryResolve(string ProviderId, AuthConfig Auth, out string BaseUrl, out string ApiKey)
    {
        switch (ProviderId)
        {
            case AuthConfig.DeepSeekProvider:
                BaseUrl = DeepSeekBaseUrl;
                ApiKey = Auth.DeepSeekApiKey ?? "";
                return true;
            case AuthConfig.OpenAIProvider:
                BaseUrl = OpenAIBaseUrl;
                ApiKey = Auth.OpenAIApiKey ?? "";
                return true;
            case AuthConfig.XaiProvider:
                BaseUrl = XaiBaseUrl;
                ApiKey = Auth.XaiApiKey ?? "";
                return true;
            default:
                BaseUrl = "";
                ApiKey = "";
                return false;
        }
    }
}
