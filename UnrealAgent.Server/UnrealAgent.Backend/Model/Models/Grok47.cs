using UnrealAgent.Backend.Auth;
using UnrealAgent.Backend.Model.Attributes;

namespace UnrealAgent.Backend.Model.Models;

/// <summary>
/// xAI Grok 4.7 모델 정의입니다. OpenAI 호환 Chat Completions를 사용합니다.
/// </summary>
[AgentModel(Order = 23)]
public sealed class Grok47 : IModel
{
    public const string ModelId = "grok-4.7";
    public string Id => ModelId;
    public string DisplayName => "Grok 4.7";
    public string Description => "xAI Grok 4.7 — 코드와 에디터 작업용 기본 모델입니다 (API 키 또는 XAI_API_KEY).";
    public int MaxOutputTokens => 32_000;
    public int ContextWindow => 500_000;
    public string Provider => AuthConfig.XaiProvider;
    public bool bSupportsVision => true;
}
