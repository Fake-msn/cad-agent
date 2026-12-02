using System.Text.Json;
using System.Text.Json.Nodes;
using CadAgent.Acceptance;

namespace CadAgent.Acceptance.Tests;

public sealed class CorpusManifestServiceTests
{
    [Fact]
    public void Create_RequiresExactRoleCounts_AndVerifyRoundTrips()
    {
        using var corpus = new SyntheticCorpus();
        string manifest = Path.Combine(corpus.Root, "manifest.json");

        CorpusManifestService.Create(corpus.Root, "same-project-12");
        CorpusManifest loaded = CorpusManifestService.Verify(manifest, corpus.Root);

        Assert.Equal(2, loaded.SchemaVersion);
        Assert.Equal("same-project-12", loaded.CorpusId);
        Assert.Equal(12, loaded.ExpectedFileCount);
        Assert.Equal(12, loaded.Files.Count);
        Assert.Equal(4, loaded.RoleCounts["design"]);
        Assert.Equal(6, loaded.RoleCounts["structure"]);
        Assert.Equal(2, loaded.RoleCounts["plumbing"]);
        Assert.All(loaded.Files, file =>
        {
            Assert.True(file.Required);
            Assert.Equal(1, file.Bytes);
            Assert.Matches("^[0-9A-F]{64}$", file.Sha256);
            Assert.Equal("4BF5122F344554C53BDE2EBB8CD2B7E3D1600AD631C385A5D7CCE23C7785459A", file.Sha256);
            Assert.DoesNotContain('\\', file.RelativePath);
        });
        Assert.Equal(
            loaded.Files.Select(file => file.RelativePath).OrderBy(path => path, StringComparer.Ordinal),
            loaded.Files.Select(file => file.RelativePath));

        using JsonDocument json = JsonDocument.Parse(File.ReadAllText(manifest));
        Assert.Equal(2, json.RootElement.GetProperty("schemaVersion").GetInt32());
        Assert.False(json.RootElement.TryGetProperty("SchemaVersion", out _));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("count")]
    [InlineData("duplicate")]
    [InlineData("outside")]
    [InlineData("length")]
    [InlineData("sha")]
    public void Verify_InvalidInput_FailsClosed(string mode)
    {
        using var corpus = new SyntheticCorpus();
        string manifest = Path.Combine(corpus.Root, "manifest.json");
        CorpusManifestService.Create(corpus.Root, "same-project-12");

        if (mode == "missing")
        {
            File.Delete(manifest);
        }
        else
        {
            MutateManifest(manifest, root =>
            {
                JsonArray files = root["files"]!.AsArray();
                switch (mode)
                {
                    case "count":
                        root["expectedFileCount"] = 11;
                        break;
                    case "duplicate":
                        files[1]!["relativePath"] = files[0]!["relativePath"]!.GetValue<string>();
                        break;
                    case "outside":
                        files[0]!["relativePath"] = "../outside.dwg";
                        break;
                    case "length":
                        files[0]!["bytes"] = 2;
                        break;
                    case "sha":
                        files[0]!["sha256"] = new string('0', 64);
                        break;
                }
            });
        }

        Assert.Throws<InvalidDataException>(() => CorpusManifestService.Verify(manifest, corpus.Root));
    }

    [Theory]
    [InlineData("extra")]
    [InlineData("missing")]
    [InlineData("nested-extra")]
    public void Verify_ActualFileSetMustMatchManifest(string mode)
    {
        using var corpus = new SyntheticCorpus();
        string manifest = Path.Combine(corpus.Root, "manifest.json");
        CorpusManifestService.Create(corpus.Root, "same-project-12");

        if (mode == "extra")
        {
            File.WriteAllBytes(Path.Combine(corpus.Root, "design", "extra.dwg"), new byte[] { 1 });
        }
        else if (mode == "missing")
        {
            File.Delete(Path.Combine(corpus.Root, "design", "drawing-00.dwg"));
        }
        else
        {
            string nested = Path.Combine(corpus.Root, "design", "nested");
            Directory.CreateDirectory(nested);
            File.WriteAllBytes(Path.Combine(nested, "extra.dwg"), new byte[] { 1 });
        }

        Assert.Throws<InvalidDataException>(() => CorpusManifestService.Verify(manifest, corpus.Root));
    }

    [Fact]
    public void Verify_CaseSensitiveActualFileSetWithCaseVariantExtraFile_FailsClosed()
    {
        using var corpus = new SyntheticCorpus(caseSensitive: true);
        string designDirectory = Path.Combine(corpus.Root, "design");
        string manifest = Path.Combine(corpus.Root, "manifest.json");
        CorpusManifestService.Create(corpus.Root, "same-project-12");
        File.WriteAllBytes(Path.Combine(designDirectory, "DRAWING-00.dwg"), new byte[] { 1 });
        Assert.Equal(5, Directory.EnumerateFiles(designDirectory, "*.dwg").Count());

        Assert.Throws<InvalidDataException>(() => CorpusManifestService.Verify(manifest, corpus.Root));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("extra")]
    public void Create_RequiresExactRoleCounts(string mode)
    {
        using var corpus = new SyntheticCorpus();
        string path = Path.Combine(corpus.Root, "design", "drawing-00.dwg");
        if (mode == "missing")
        {
            File.Delete(path);
        }
        else
        {
            File.WriteAllBytes(Path.Combine(corpus.Root, "design", "extra.dwg"), new byte[] { 1 });
        }

        Assert.Throws<InvalidDataException>(() => CorpusManifestService.Create(corpus.Root, "same-project-12"));
    }

    [Fact]
    public void Create_RejectsNestedDwgFiles()
    {
        using var corpus = new SyntheticCorpus();
        string nested = Path.Combine(corpus.Root, "design", "nested");
        Directory.CreateDirectory(nested);
        File.WriteAllBytes(Path.Combine(nested, "extra.dwg"), new byte[] { 1 });

        Assert.Throws<InvalidDataException>(() => CorpusManifestService.Create(corpus.Root, "same-project-12"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("../outside.dwg")]
    [InlineData("/design/drawing-00.dwg")]
    [InlineData("C:/design/drawing-00.dwg")]
    [InlineData("design//drawing-00.dwg")]
    [InlineData("design/./drawing-00.dwg")]
    [InlineData("design/../drawing-00.dwg")]
    [InlineData("design/sub/drawing-00.dwg")]
    [InlineData("design\\drawing-00.dwg")]
    [InlineData("design/drawing-00.txt")]
    [InlineData("other/drawing-00.dwg")]
    public void Verify_InvalidRelativePath_FailsClosed(string relativePath)
    {
        using var corpus = new SyntheticCorpus();
        string manifest = Path.Combine(corpus.Root, "manifest.json");
        CorpusManifestService.Create(corpus.Root, "same-project-12");
        MutateManifest(manifest, root => root["files"]![0]!["relativePath"] = relativePath);

        Assert.Throws<InvalidDataException>(() => CorpusManifestService.Verify(manifest, corpus.Root));
    }

    [Theory]
    [InlineData("schema")]
    [InlineData("expected")]
    [InlineData("role-counts")]
    [InlineData("role")]
    [InlineData("required")]
    [InlineData("unknown")]
    [InlineData("missing-corpus-id")]
    [InlineData("null-sha")]
    [InlineData("short-sha")]
    [InlineData("non-hex-sha")]
    [InlineData("duplicate-case")]
    public void Verify_InvalidManifestContract_FailsClosed(string mode)
    {
        using var corpus = new SyntheticCorpus();
        string manifest = Path.Combine(corpus.Root, "manifest.json");
        CorpusManifestService.Create(corpus.Root, "same-project-12");
        MutateManifest(manifest, root =>
        {
            JsonArray files = root["files"]!.AsArray();
            switch (mode)
            {
                case "schema":
                    root["schemaVersion"] = 1;
                    break;
                case "expected":
                    root["expectedFileCount"] = 11;
                    break;
                case "role-counts":
                    root["roleCounts"]!["design"] = 3;
                    break;
                case "role":
                    files[0]!["role"] = "other";
                    break;
                case "required":
                    files[0]!["required"] = false;
                    break;
                case "unknown":
                    root["unexpected"] = true;
                    break;
                case "missing-corpus-id":
                    root.AsObject().Remove("corpusId");
                    break;
                case "null-sha":
                    files[0]!["sha256"] = null;
                    break;
                case "short-sha":
                    files[0]!["sha256"] = new string('A', 63);
                    break;
                case "non-hex-sha":
                    files[0]!["sha256"] = new string('G', 64);
                    break;
                case "duplicate-case":
                    files[1]!["relativePath"] = "design/DRAWING-00.dwg";
                    break;
            }
        });

        InvalidDataException exception = Assert.Throws<InvalidDataException>(
            () => CorpusManifestService.Verify(manifest, corpus.Root));
        if (mode == "duplicate-case")
        {
            Assert.Contains("相对路径重复", exception.Message);
        }
    }

    [Fact]
    public void Verify_Sha256ComparisonIsCaseInsensitive()
    {
        using var corpus = new SyntheticCorpus();
        string manifest = Path.Combine(corpus.Root, "manifest.json");
        CorpusManifestService.Create(corpus.Root, "same-project-12");
        MutateManifest(manifest, root =>
            root["files"]![0]!["sha256"] = root["files"]![0]!["sha256"]!.GetValue<string>().ToLowerInvariant());

        CorpusManifest loaded = CorpusManifestService.Verify(manifest, corpus.Root);

        Assert.Equal(12, loaded.Files.Count);
    }

    [Fact]
    public void Verify_MalformedJson_FailsClosed()
    {
        using var corpus = new SyntheticCorpus();
        string manifest = Path.Combine(corpus.Root, "manifest.json");
        File.WriteAllText(manifest, "{");

        Assert.Throws<InvalidDataException>(() => CorpusManifestService.Verify(manifest, corpus.Root));
    }

    [Fact]
    public void Verify_ReparsePoint_FailsClosed()
    {
        using var corpus = new SyntheticCorpus();
        string outside = Path.Combine(Path.GetTempPath(), "acceptance-outside-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(outside);
        File.WriteAllBytes(Path.Combine(outside, "drawing-00.dwg"), new byte[] { 1 });
        string junction = Path.Combine(corpus.Root, "design", "junction");
        try
        {
            CreateJunction(junction, outside);
            string manifest = Path.Combine(corpus.Root, "manifest.json");
            CorpusManifestService.Create(corpus.Root, "same-project-12");

            Assert.Throws<InvalidDataException>(() => CorpusManifestService.Verify(manifest, corpus.Root));
        }
        finally
        {
            if (Directory.Exists(junction))
            {
                Directory.Delete(junction);
            }

            if (Directory.Exists(outside))
            {
                Directory.Delete(outside, recursive: true);
            }
        }
    }

    [Fact]
    public void Create_ReparseRoot_FailsClosed()
    {
        using var corpus = new SyntheticCorpus();
        string junction = Path.Combine(Path.GetTempPath(), "acceptance-root-junction-" + Guid.NewGuid().ToString("N"));
        try
        {
            CreateJunction(junction, corpus.Root);

            Assert.Throws<InvalidDataException>(() => CorpusManifestService.Create(junction, "same-project-12"));
        }
        finally
        {
            if (Directory.Exists(junction))
            {
                Directory.Delete(junction);
            }
        }
    }

    [Fact]
    public void Create_ReparseRoleDirectory_FailsClosed()
    {
        using var corpus = new SyntheticCorpus();
        string outside = Path.Combine(Path.GetTempPath(), "acceptance-role-outside-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(outside);
        for (int i = 0; i < 4; i++)
        {
            File.WriteAllBytes(Path.Combine(outside, $"drawing-{i:00}.dwg"), new byte[] { 1 });
        }

        string junction = Path.Combine(corpus.Root, "design");
        Directory.Delete(junction, recursive: true);
        try
        {
            CreateJunction(junction, outside);

            Assert.Throws<InvalidDataException>(() => CorpusManifestService.Create(corpus.Root, "same-project-12"));
        }
        finally
        {
            if (Directory.Exists(junction))
            {
                Directory.Delete(junction, recursive: true);
            }

            if (Directory.Exists(outside))
            {
                Directory.Delete(outside, recursive: true);
            }
        }
    }

    [Fact]
    public void Create_RefusesOverwrite_AndLeavesNoTemporaryFiles()
    {
        using var corpus = new SyntheticCorpus();
        string manifest = Path.Combine(corpus.Root, "manifest.json");
        CorpusManifestService.Create(corpus.Root, "same-project-12");
        string original = File.ReadAllText(manifest);

        Assert.Throws<IOException>(() => CorpusManifestService.Create(corpus.Root, "same-project-12"));

        Assert.Equal(original, File.ReadAllText(manifest));
        Assert.Empty(Directory.GetFiles(corpus.Root, "*.tmp"));
    }

    [Fact]
    public void Cli_ManifestCreateAndVerify_ReturnJsonSuccess()
    {
        using var corpus = new SyntheticCorpus();
        string cli = typeof(CorpusManifestService).Assembly.Location;
        string manifest = Path.Combine(corpus.Root, "cli-manifest.json");

        CliResult created = RunCli(cli,
            "manifest", "create", "--root", corpus.Root, "--out", manifest, "--corpus-id", "same-project-12");
        CliResult verified = RunCli(cli,
            "manifest", "verify", "--manifest", manifest, "--root", corpus.Root);

        Assert.True(created.ExitCode == 0, created.Stdout + created.Stderr);
        Assert.True(verified.ExitCode == 0, verified.Stdout + verified.Stderr);
        using JsonDocument createJson = JsonDocument.Parse(created.Stdout);
        using JsonDocument verifyJson = JsonDocument.Parse(verified.Stdout);
        Assert.True(createJson.RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal("same-project-12", createJson.RootElement.GetProperty("corpusId").GetString());
        Assert.Equal(12, createJson.RootElement.GetProperty("files").GetInt32());
        Assert.True(verifyJson.RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal(12, verifyJson.RootElement.GetProperty("files").GetInt32());
    }

    [Fact]
    public void Cli_ManifestVerify_ValidationFailure_ReturnsJsonErrorAndExitOne()
    {
        using var corpus = new SyntheticCorpus();
        string cli = typeof(CorpusManifestService).Assembly.Location;
        string manifest = Path.Combine(corpus.Root, "missing-manifest.json");

        CliResult result = RunCli(cli,
            "manifest", "verify", "--manifest", manifest, "--root", corpus.Root);

        AssertJsonError(result, 1);
    }

    [Fact]
    public void Cli_ManifestVerify_InvalidArguments_ReturnJsonErrorAndExitThree()
    {
        using var corpus = new SyntheticCorpus();
        string cli = typeof(CorpusManifestService).Assembly.Location;

        CliResult result = RunCli(cli, "manifest", "verify", "--root", corpus.Root);

        AssertJsonError(result, 3);
    }

    private static void AssertJsonError(CliResult result, int expectedExitCode)
    {
        Assert.True(result.ExitCode == expectedExitCode, result.Stdout + result.Stderr);
        Assert.Equal(string.Empty, result.Stdout);
        using JsonDocument json = JsonDocument.Parse(result.Stderr);
        Assert.False(json.RootElement.GetProperty("ok").GetBoolean());
        Assert.False(string.IsNullOrWhiteSpace(json.RootElement.GetProperty("error").GetString()));
    }

    private static void MutateManifest(string manifest, Action<JsonObject> mutate)
    {
        JsonObject root = JsonNode.Parse(File.ReadAllText(manifest))!.AsObject();
        mutate(root);
        File.WriteAllText(manifest, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    private static CliResult RunCli(string cli, params string[] arguments)
    {
        var psi = new System.Diagnostics.ProcessStartInfo("dotnet")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        psi.ArgumentList.Add(cli);
        foreach (string argument in arguments)
        {
            psi.ArgumentList.Add(argument);
        }

        using System.Diagnostics.Process process = System.Diagnostics.Process.Start(psi)!;
        string stdout = process.StandardOutput.ReadToEnd();
        string stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();
        return new CliResult(process.ExitCode, stdout, stderr);
    }

    private sealed record CliResult(int ExitCode, string Stdout, string Stderr);

    private static void EnableCaseSensitiveDirectory(string path)
    {
        var psi = new System.Diagnostics.ProcessStartInfo("fsutil.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        psi.ArgumentList.Add("file");
        psi.ArgumentList.Add("setCaseSensitiveInfo");
        psi.ArgumentList.Add(path);
        psi.ArgumentList.Add("enable");

        using System.Diagnostics.Process process = System.Diagnostics.Process.Start(psi)!;
        string stdout = process.StandardOutput.ReadToEnd();
        string stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, $"启用目录大小写敏感失败: {stdout} {stderr}");
    }

    private static void CreateJunction(string junction, string target)
    {
        var psi = new System.Diagnostics.ProcessStartInfo(
            "cmd.exe", $"/c mklink /J \"{junction}\" \"{target}\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using System.Diagnostics.Process process = System.Diagnostics.Process.Start(psi)!;
        string stdout = process.StandardOutput.ReadToEnd();
        string stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, $"创建 junction 失败: {stdout} {stderr}");
    }

    private sealed class SyntheticCorpus : IDisposable
    {
        public string Root { get; }

        public SyntheticCorpus(bool caseSensitive = false)
        {
            Root = Path.Combine(Path.GetTempPath(), "acceptance-corpus-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
            if (caseSensitive)
            {
                EnableCaseSensitiveDirectory(Root);
            }

            foreach ((string role, int count) in new[]
                     {
                         ("design", 4),
                         ("structure", 6),
                         ("plumbing", 2)
                     })
            {
                string roleDirectory = Path.Combine(Root, role);
                Directory.CreateDirectory(roleDirectory);
                for (int i = 0; i < count; i++)
                {
                    File.WriteAllBytes(Path.Combine(roleDirectory, $"drawing-{i:00}.dwg"), new byte[] { 1 });
                }
            }
        }

        public void Dispose()
        {
            if (Directory.Exists(Root))
            {
                Directory.Delete(Root, recursive: true);
            }
        }
    }
}
