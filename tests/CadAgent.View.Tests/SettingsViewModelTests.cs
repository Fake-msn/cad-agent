using CadAgent.Core;
using CadAgent.Llm;
using CadAgent.View.ViewModels;

namespace CadAgent.View.Tests;

public class SettingsViewModelTests
{
    private sealed class FakeLlm : ILlmClient
    {
        public Task<ChatResponse> ChatAsync(ChatRequest request, CancellationToken ct = default)
            => Task.FromResult(new ChatResponse("OK", new TokenUsage(1, 1), "fake"));
        public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<string>>(new[] { "fake" });
    }

    private static string TempProject()
    {
        string d = Path.Combine(Path.GetTempPath(), "cadagent-settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(d, ".cadagent"));
        return d;
    }

    private static string? _savedEnv;
    private static string? _savedMineruToken;

    private static void ClearEnv()
    {
        _savedEnv = Environment.GetEnvironmentVariable("CADAGENT_LLM_API_KEY");
        Environment.SetEnvironmentVariable("CADAGENT_LLM_API_KEY", null);
        _savedMineruToken = Environment.GetEnvironmentVariable(MineruToken.EnvVar);
        Environment.SetEnvironmentVariable(MineruToken.EnvVar, null);
    }

    private static void RestoreEnv()
    {
        Environment.SetEnvironmentVariable("CADAGENT_LLM_API_KEY", _savedEnv);
        Environment.SetEnvironmentVariable(MineruToken.EnvVar, _savedMineruToken);
    }

    [Fact]
    public void SaveLlmProfile_StoresProfileAndKey_KeyStatusMasksPlaintext()
    {
        string dir = TempProject();
        ClearEnv();
        try
        {
            var vm = new SettingsViewModel(dir);
            vm.SaveLlmProfile("p1", "http://localhost:11434/v1", "m1", false, DataPolicy.LocalOnly, "sk-abcd1234");
            Assert.Contains(vm.LlmProfiles, p => p.Name == "p1");
            var store = LlmConfigStore.Load(Path.Combine(dir, ".cadagent", "llm-profiles.json"));
            Assert.Contains(store.Profiles, p => p.Name == "p1");
            var protector = new DpapiKeyProtector(Path.Combine(dir, ".cadagent", "keys"));
            Assert.Equal("sk-abcd1234", protector.Retrieve("p1"));
            string status = vm.KeyStatus("p1");
            Assert.DoesNotContain("sk-abcd1234", status);
            Assert.Contains("尾 1234", status);
            Assert.Equal("未配置", vm.KeyStatus("missing"));
        }
        finally { RestoreEnv(); Directory.Delete(dir, true); }
    }

    [Fact]
    public void SaveLlmProfile_EmptyKey_KeepsExistingKey()
    {
        string dir = TempProject();
        ClearEnv();
        try
        {
            var vm = new SettingsViewModel(dir);
            vm.SaveLlmProfile("p1", "http://localhost:11434/v1", "m1", false, DataPolicy.LocalOnly, "sk-old-key-9999");
            vm.SaveLlmProfile("p1", "http://localhost:11434/v1", "m2", false, DataPolicy.LocalOnly, null);
            var protector = new DpapiKeyProtector(Path.Combine(dir, ".cadagent", "keys"));
            Assert.Equal("sk-old-key-9999", protector.Retrieve("p1"));
            Assert.Equal("m2", vm.LlmProfiles.Single(p => p.Name == "p1").Model);
        }
        finally { RestoreEnv(); Directory.Delete(dir, true); }
    }

    [Fact]
    public void RemoveLlmProfile_RemovesProfileAndKey()
    {
        string dir = TempProject();
        ClearEnv();
        try
        {
            var vm = new SettingsViewModel(dir);
            vm.SaveLlmProfile("p1", "http://localhost:11434/v1", "m1", false, DataPolicy.LocalOnly, "sk-x-1234");
            vm.RemoveLlmProfile("p1");
            Assert.DoesNotContain(vm.LlmProfiles, p => p.Name == "p1");
            var protector = new DpapiKeyProtector(Path.Combine(dir, ".cadagent", "keys"));
            Assert.Null(protector.Retrieve("p1"));
        }
        finally { RestoreEnv(); Directory.Delete(dir, true); }
    }

    [Fact]
    public void SetActiveLlmProfile_SetsActive()
    {
        string dir = TempProject();
        try
        {
            var vm = new SettingsViewModel(dir);
            vm.SaveLlmProfile("p1", "http://localhost:11434/v1", "m1", false, DataPolicy.LocalOnly, null);
            vm.SetActiveLlmProfile("p1");
            Assert.Equal("p1", vm.ActiveLlmProfile);
            // CLI 互通：同一文件 load 可见
            var store = LlmConfigStore.Load(Path.Combine(dir, ".cadagent", "llm-profiles.json"));
            Assert.Equal("p1", store.ActiveProfileName);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task TestLlm_WithFactory_ReturnsOk()
    {
        string dir = TempProject();
        ClearEnv();
        try
        {
            var vm = new SettingsViewModel(dir, (_, _) => new FakeLlm());
            vm.SaveLlmProfile("p1", "http://localhost:11434/v1", "m1", false, DataPolicy.LocalOnly, "sk-aaaa1111");
            Assert.Equal("连接 OK", await vm.TestLlmAsync("p1"));
            Assert.Contains("不存在", await vm.TestLlmAsync("nope"));
        }
        finally { RestoreEnv(); Directory.Delete(dir, true); }
    }

    [Fact]
    public void EmbeddingProfile_SaveSetActiveRemove()
    {
        string dir = TempProject();
        try
        {
            var vm = new SettingsViewModel(dir);
            vm.SaveEmbeddingProfile("e1", "http://localhost:8080/embed", "em", 1024, 20, 60, "sk-embed-0001");
            Assert.Contains(vm.EmbeddingProfiles, p => p.Name == "e1");
            vm.SetActiveEmbeddingProfile("e1");
            Assert.Equal("e1", vm.ActiveEmbeddingProfile);
            vm.RemoveEmbeddingProfile("e1");
            Assert.DoesNotContain(vm.EmbeddingProfiles, p => p.Name == "e1");
            Assert.Null(vm.ActiveEmbeddingProfile);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void SaveMineru_SavesOptionsAndToken()
    {
        string dir = TempProject();
        ClearEnv();
        try
        {
            var vm = new SettingsViewModel(dir);
            vm.SaveMineru(new MineruOptions(MineruMode.Ocr, "ch", true, false), "mineru-token-5678");
            var o = MineruConfigStore.Load(Path.Combine(dir, ".cadagent"));
            Assert.Equal(MineruMode.Ocr, o.Mode);
            Assert.False(o.EnableTable);
            Assert.Contains("尾 5678", vm.MineruTokenStatus);
            var protector = new DpapiKeyProtector(Path.Combine(dir, ".cadagent", "keys"));
            Assert.Equal("mineru-token-5678", protector.Retrieve("mineru"));
        }
        finally { RestoreEnv(); Directory.Delete(dir, true); }
    }

    [Fact]
    public void MineruTokenStatus_EnvToken_ReturnsEnvLabel()
    {
        string dir = TempProject();
        ClearEnv();
        Environment.SetEnvironmentVariable(MineruToken.EnvVar, "mineru-env-secret-8765");
        try
        {
            var vm = new SettingsViewModel(dir);
            Assert.Equal("已配置（环境变量）", vm.MineruTokenStatus);
        }
        finally { RestoreEnv(); Directory.Delete(dir, true); }
    }
}
