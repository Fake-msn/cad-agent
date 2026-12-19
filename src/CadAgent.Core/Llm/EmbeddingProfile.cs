namespace CadAgent.Core;

/// <summary>③嵌入档案（纯模型无密钥，同 ProviderProfile 口径）。Endpoint=完整 POST URL（DashScope 多模态 embedding 端点）。</summary>
public sealed record EmbeddingProfile(string Name, string Endpoint, string Model, int Dimension = 1024, int BatchSize = 20, int TimeoutSeconds = 60);
