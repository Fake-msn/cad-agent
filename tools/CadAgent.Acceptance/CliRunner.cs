using CadAgent.Cli;

namespace CadAgent.Acceptance;

public sealed record CliResult(int ExitCode, string Stdout, string Stderr);

public static class CliRunner
{
    public static CliResult Run(string projectDir, params string[] args)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectDir);
        ArgumentNullException.ThrowIfNull(args);

        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        string[] full = args.Append("--project").Append(projectDir).ToArray();
        int code = CommandRouter.Run(full, stdout, stderr);
        return new CliResult(code, stdout.ToString(), stderr.ToString());
    }
}
