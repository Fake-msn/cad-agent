using System.Text;
using System.Text.Json;
using CadAgent.Acceptance;

Console.OutputEncoding = Encoding.UTF8;
if (args.Length == 1 && args[0] == "--help")
{
    PrintHelp();
    return AcceptanceExitCodes.Success;
}

if (args.Length < 2 || args[0] != "manifest")
{
    return Invalid("非法参数。使用 --help 查看用法。");
}

try
{
    return args[1] switch
    {
        "create" => CreateManifest(args[2..]),
        "verify" => VerifyManifest(args[2..]),
        _ => Invalid("未知 manifest 子命令。使用 --help 查看用法。")
    };
}
catch (ArgumentException ex)
{
    return Invalid(ex.Message);
}
catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
{
    PrintError(ex.Message);
    return AcceptanceExitCodes.Failure;
}

static int CreateManifest(string[] args)
{
    string[] allowed = { "root", "out", "corpus-id" };
    if (!TryParseOptions(args, allowed, out Dictionary<string, string> options))
    {
        return Invalid("manifest create 需要 --root <dir> --out <json> --corpus-id <id>。");
    }

    CorpusManifest manifest = CorpusManifestService.Create(
        options["root"], options["corpus-id"], options["out"]);
    PrintSuccess(manifest);
    return AcceptanceExitCodes.Success;
}

static int VerifyManifest(string[] args)
{
    string[] allowed = { "manifest", "root" };
    if (!TryParseOptions(args, allowed, out Dictionary<string, string> options))
    {
        return Invalid("manifest verify 需要 --manifest <json> --root <dir>。");
    }

    CorpusManifest manifest = CorpusManifestService.Verify(options["manifest"], options["root"]);
    PrintSuccess(manifest);
    return AcceptanceExitCodes.Success;
}

static bool TryParseOptions(
    string[] args,
    string[] allowed,
    out Dictionary<string, string> options)
{
    options = new Dictionary<string, string>(StringComparer.Ordinal);
    if (args.Length == 0 || args.Length % 2 != 0)
    {
        return false;
    }

    for (int i = 0; i < args.Length; i += 2)
    {
        string option = args[i];
        string value = args[i + 1];
        if (!option.StartsWith("--", StringComparison.Ordinal))
        {
            return false;
        }

        string name = option[2..];
        if (!allowed.Contains(name, StringComparer.Ordinal)
            || !options.TryAdd(name, value)
            || string.IsNullOrWhiteSpace(value)
            || value.StartsWith("--", StringComparison.Ordinal))
        {
            return false;
        }
    }

    return allowed.All(options.ContainsKey);
}

static void PrintHelp()
{
    Console.Out.WriteLine("CadAgent.Acceptance - 开发期验收 CLI");
    Console.Out.WriteLine();
    Console.Out.WriteLine("用法：");
    Console.Out.WriteLine("  CadAgent.Acceptance --help");
    Console.Out.WriteLine("  CadAgent.Acceptance manifest create --root <dir> --out <json> --corpus-id <id>");
    Console.Out.WriteLine("  CadAgent.Acceptance manifest verify --manifest <json> --root <dir>");
}

static void PrintSuccess(CorpusManifest manifest)
    => Console.Out.WriteLine(JsonSerializer.Serialize(new
    {
        ok = true,
        corpusId = manifest.CorpusId,
        files = manifest.Files.Count
    }));

static void PrintError(string message)
    => Console.Error.WriteLine(JsonSerializer.Serialize(new { ok = false, error = message }));

static int Invalid(string message)
{
    PrintError(message);
    return AcceptanceExitCodes.Invalid;
}
