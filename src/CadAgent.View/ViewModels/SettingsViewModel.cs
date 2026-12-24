using CadAgent.Core;
using CadAgent.Llm;

namespace CadAgent.View.ViewModels;

/// <summary>
/// 设置页视图模型（spec §4.1/§4.2）：直接读写既有 llm-profiles.json + DPAPI keys/ + mineru.json；
/// 与 CLI 互通（同文件同 keys 目录）。key 永不回显明文（只给“未配置/已配置（尾 xxxx）/已配置（环境变量）”）。
/// </summary>
public sealed class SettingsViewModel
{
    private readonly string _agentDir;
    private readonly string _configPath;
    private readonly DpapiKeyProtector _protector;
    private readonly Func<ProviderProfile, string, ILlmClient>? _clientFactory;

    public SettingsViewModel(string projectDir, Func<ProviderProfile, string, ILlmClient>? clientFactory = null)
    {
        _agentDir = Path.Combine(projectDir, ".cadagent");
        _configPath = Path.Combine(_agentDir, "llm-profiles.json");
        _protector = new DpapiKeyProtector(Path.Combine(_agentDir, "keys"));
        _clientFactory = clientFactory;
        Reload();
    }

    public IReadOnlyList<ProviderProfile> LlmProfiles { get; private set; } = Array.Empty<ProviderProfile>();
    public string? ActiveLlmProfile { get; private set; }
    public IReadOnlyList<EmbeddingProfile> EmbeddingProfiles { get; private set; } = Array.Empty<EmbeddingProfile>();
    public string? ActiveEmbeddingProfile { get; private set; }
    public MineruOptions Mineru { get; private set; } = new();
    public string? ErrorMessage { get; private set; }

    public void Reload()
    {
        try
        {
            var store = LlmConfigStore.Load(_configPath);
            LlmProfiles = store.Profiles.ToList();
            ActiveLlmProfile = store.ActiveProfileName;
            EmbeddingProfiles = store.EmbeddingProfiles.ToList();
            ActiveEmbeddingProfile = store.ActiveEmbeddingProfileName;
            Mineru = MineruConfigStore.Load(_agentDir);
            ErrorMessage = null;
        }
        catch (Exception ex) { ErrorMessage = ex.Message; }
    }

    private static string Tail(string s, int n) => s.Length <= n ? s : s[^n..];

    public string KeyStatus(string name)
    {
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CADAGENT_LLM_API_KEY")))
            return "已配置（环境变量）";
        string? k = _protector.Retrieve(name);
        return string.IsNullOrEmpty(k) ? "未配置" : $"已配置（尾 {Tail(k, 4)}）";
    }

    public string MineruTokenStatus
    {
        get
        {
            if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable(MineruToken.EnvVar)))
                return "已配置（环境变量）";
            string? t = MineruToken.Resolve(_protector);
            return string.IsNullOrEmpty(t) ? "未配置" : $"已配置（尾 {Tail(t, 4)}）";
        }
    }

    public void SaveLlmProfile(string name, string endpoint, string model, bool visionCapable,
        DataPolicy policy, string? key)
    {
        var store = LlmConfigStore.Load(_configPath);
        var existing = store.Profiles.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        store.Upsert(new ProviderProfile(name, endpoint, model, visionCapable, policy,
            existing?.Limits ?? new ProfileLimits()));
        if (!string.IsNullOrEmpty(key)) _protector.Store(name, key);
        store.Save();
        Reload();
    }

    public void RemoveLlmProfile(string name)
    {
        var store = LlmConfigStore.Load(_configPath);
        store.Remove(name);
        _protector.Delete(name);
        store.Save();
        Reload();
    }

    public void SetActiveLlmProfile(string name)
    {
        var store = LlmConfigStore.Load(_configPath);
        store.SetActive(name);
        store.Save();
        Reload();
    }

    public async Task<string> TestLlmAsync(string name)
    {
        var store = LlmConfigStore.Load(_configPath);
        var profile = store.Profiles.FirstOrDefault(p =>
            string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        if (profile is null) return $"profile 不存在: {name}";
        string? key = DpapiKeyProtector.ResolveKey(_protector, profile.Name);
        if (string.IsNullOrEmpty(key)) return "无可用密钥";
        ILlmClient client = _clientFactory?.Invoke(profile, key) ?? new OpenAiClient(profile, key);
        try
        {
            ProbeResult r = await new LlmProbe(client).RunAsync(false);
            return r.Connected && r.CompletionOk ? "连接 OK" : $"失败: {r.Error}";
        }
        finally { (client as IDisposable)?.Dispose(); }
    }

    public void SaveEmbeddingProfile(string name, string endpoint, string model, int dimension,
        int batchSize, int timeoutSeconds, string? key)
    {
        var store = LlmConfigStore.Load(_configPath);
        store.UpsertEmbedding(new EmbeddingProfile(name, endpoint, model, dimension, batchSize, timeoutSeconds));
        if (!string.IsNullOrEmpty(key)) _protector.Store(name, key);
        store.Save();
        Reload();
    }

    public void RemoveEmbeddingProfile(string name)
    {
        var store = LlmConfigStore.Load(_configPath);
        store.RemoveEmbedding(name);
        _protector.Delete(name);
        store.Save();
        Reload();
    }

    public void SetActiveEmbeddingProfile(string name)
    {
        var store = LlmConfigStore.Load(_configPath);
        store.SetActiveEmbedding(name);
        store.Save();
        Reload();
    }

    public void SaveMineru(MineruOptions options, string? token)
    {
        MineruConfigStore.Save(_agentDir, options);
        if (!string.IsNullOrEmpty(token)) _protector.Store(MineruToken.ProfileName, token);
        Reload();
    }
}
