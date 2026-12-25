namespace CadAgent.Llm;

/// <summary>MinerU token 解析：环境变量 MINERU_TOKEN 优先（脚本/CI），其次 DPAPI 键（档案名 mineru）。</summary>
public static class MineruToken
{
    public const string ProfileName = "mineru";
    public const string EnvVar = "MINERU_TOKEN";

    public static string? Resolve(IKeyProtector protector)
    {
        string? env = Environment.GetEnvironmentVariable(EnvVar);
        if (!string.IsNullOrEmpty(env)) return env;
        return protector.Retrieve(ProfileName);
    }
}
