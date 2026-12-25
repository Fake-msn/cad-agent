namespace CadAgent.Core.Chat;

public enum ChatRouteKind { Query, Draw, Admin, Ask, Help }

/// <summary>能力名白名单（spec §1.2/§2.3/§2.5）。</summary>
public static class ChatCapabilities
{
    public const string Rooms = "rooms";
    public const string Storeys = "storeys";
    public const string Building = "building";
    public const string ClauseSearch = "clause-search";
    public const string ClauseAsk = "clause-ask";
    public const string Check = "check";
    public const string Plan = "plan";
    public const string Adjudicate = "adjudicate";
    public const string Signoff = "signoff";
    public const string Export = "export";

    public static readonly IReadOnlySet<string> QuerySet = new HashSet<string>(StringComparer.Ordinal)
        { Rooms, Storeys, Building, ClauseSearch, ClauseAsk, Check };

    public static readonly IReadOnlySet<string> AdminSet = new HashSet<string>(StringComparer.Ordinal)
        { Adjudicate, Signoff, Export };
}

/// <summary>归类路由：LLM 输出 schema 校验产物，或斜杠命令解析产物。</summary>
public sealed record ChatRoute(
    ChatRouteKind Kind,
    string Capability,
    IReadOnlyList<string> Terms,
    string? Question,
    string? Intent,
    IReadOnlyDictionary<string, string>? Params)
{
    public static ChatRoute Help() =>
        new(ChatRouteKind.Help, "", Array.Empty<string>(), null, null, null);
}

public sealed class InvalidChatRouteException : Exception
{
    public InvalidChatRouteException(string message) : base(message) { }
}
