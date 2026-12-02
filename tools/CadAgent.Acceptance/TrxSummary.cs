using System.Globalization;
using System.Xml.Linq;

namespace CadAgent.Acceptance;

public sealed record TrxCase(
    string Name,
    string Outcome,
    long DurationMs,
    string? Message,
    string? Source = null);

public sealed record TrxSummary(
    int Total,
    int Passed,
    int Failed,
    int NotExecuted,
    IReadOnlyList<TrxCase> Cases);

public static class TrxSummaryReader
{
    public static TrxSummary Read(string trxPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(trxPath);
        XDocument document = XDocument.Load(trxPath);
        string defaultSource = Path.GetFileName(trxPath);
        IReadOnlyDictionary<string, string> assemblies = ReadAssemblyNames(document);
        var cases = new List<TrxCase>();
        int passed = 0;
        int failed = 0;
        int notExecuted = 0;

        foreach (XElement result in document.Descendants()
                     .Where(element => element.Name.LocalName == "UnitTestResult"))
        {
            string name = RequiredAttribute(result, "testName");
            string outcome = RequiredAttribute(result, "outcome");
            string duration = RequiredAttribute(result, "duration");
            if (!TimeSpan.TryParse(duration, CultureInfo.InvariantCulture, out TimeSpan parsedDuration)
                || parsedDuration < TimeSpan.Zero)
            {
                throw new InvalidDataException($"TRX duration 非法：{name}");
            }

            string? message = result.Descendants()
                .FirstOrDefault(element => element.Name.LocalName == "ErrorInfo")
                ?.Descendants()
                .FirstOrDefault(element => element.Name.LocalName == "Message")
                ?.Value;
            string source = result.Attribute("testId")?.Value is { } testId
                && assemblies.TryGetValue(testId, out string? assembly)
                    ? assembly
                    : defaultSource;
            var test = new TrxCase(name, outcome, (long)parsedDuration.TotalMilliseconds, message, source);
            cases.Add(test);

            switch (outcome)
            {
                case "Passed":
                    passed++;
                    break;
                case "Failed":
                    failed++;
                    break;
                case "NotExecuted":
                    notExecuted++;
                    break;
                default:
                    throw new InvalidDataException($"TRX outcome 非法：{outcome}");
            }
        }

        return new TrxSummary(cases.Count, passed, failed, notExecuted, cases);
    }

    // 默认 TRX 文件名含计算机名/用户名且同秒可能撞名；优先用被测程序集名标识项目。
    private static IReadOnlyDictionary<string, string> ReadAssemblyNames(XDocument document)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (XElement unitTest in document.Descendants()
                     .Where(element => element.Name.LocalName == "UnitTest"))
        {
            string? id = unitTest.Attribute("id")?.Value;
            string? codeBase = unitTest.Descendants()
                .FirstOrDefault(element => element.Name.LocalName == "TestMethod")
                ?.Attribute("codeBase")?.Value;
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(codeBase))
            {
                continue;
            }

            string? assembly = Path.GetFileName(codeBase.Replace('\\', Path.DirectorySeparatorChar));
            if (!string.IsNullOrWhiteSpace(assembly))
            {
                map[id] = assembly;
            }
        }

        return map;
    }

    private static string RequiredAttribute(XElement element, string name)
    {
        string? value = element.Attribute(name)?.Value;
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new InvalidDataException($"TRX UnitTestResult 缺少属性：{name}");
        }

        return value;
    }
}
