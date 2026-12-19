using Nullean.Silk.Judging;
using Nullean.Silk.Model;
using Nullean.Silk.Running;
using Nullean.Silk.Transcripts;

namespace Nullean.Silk.Tests;

internal sealed class FakeAgent(Func<TrialSpec, Transcript> run, string? skillsDirectory = null, string name = "fake") : IAgentRunner
{
	public string? SkillsDirectory { get; } = skillsDirectory;

	public List<TrialSpec> Specs { get; } = [];

	public string Name => name;

	public Task<Transcript> RunAsync(TrialSpec spec, CancellationToken cancellationToken)
	{
		Specs.Add(spec);
		return Task.FromResult(run(spec));
	}
}

internal sealed class FakeJudge(bool pass) : IJudge
{
	public int Calls { get; private set; }

	public JudgeRequest? LastRequest { get; private set; }

	public Task<Verdict> GradeAsync(JudgeRequest request, Transcript transcript, CancellationToken cancellationToken)
	{
		Calls++;
		LastRequest = request;
		return Task.FromResult(new Verdict(pass, pass ? "judge says pass" : "judge says fail"));
	}
}

internal static class Samples
{
	public static ToolCall Call(string name, string? server = null, string? result = "ok") => new("id-" + name, server, name, null, result, false);

	public static Transcript Run(IReadOnlyList<ToolCall> calls, Usage? usage = null, IReadOnlyList<string>? mcpErrors = null) =>
		new("raw", calls, "the answer", false, null, usage, mcpErrors);

	public static Scenario Scenario(
		IReadOnlyList<Check>? checks = null,
		string prompt = "do it",
		IReadOnlyList<string>? setup = null,
		IReadOnlyList<string>? teardown = null
	) => new("s1", prompt, "it worked", checks ?? [], setup ?? [], teardown ?? []);

	public static Suite Suite(
		Scenario scenario,
		IReadOnlyList<McpServerSpec>? mcp = null,
		IReadOnlyList<string>? setup = null,
		IReadOnlyList<string>? teardown = null
	) => new("suite", mcp ?? [], setup ?? [], teardown ?? [], 5, 60, [scenario]);

	public static string Fixture(string path) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", path));
}
