using System.Text.RegularExpressions;
using Nullean.Silk.Checking;
using Nullean.Silk.Inspecting;
using Nullean.Silk.Judging;
using Nullean.Silk.Model;
using Nullean.Silk.Reporting;
using Nullean.Silk.Transcripts;

namespace Nullean.Silk.Running;

/// <summary>
/// Runs one scenario end to end: setup hooks, a fresh working directory, the agent, grading, deterministic checks, and teardown
/// hooks that run whatever happened. Hooks are shell commands run in the suite's folder. They receive SILK_RUN_ID,
/// SILK_SCENARIO and SILK_WORKSPACE, and any <c>KEY=VALUE</c> line a hook prints becomes an environment variable for later hooks
/// and a <c>{{env.KEY}}</c> value for the prompt.
/// </summary>
public sealed partial class TrialRunner(
	IAgentRunner agent,
	IJudge judge,
	Func<string, string?> getEnvironmentVariable,
	TextWriter log,
	string docker = "docker",
	IUserSimulator? simulator = null,
	Func<McpServerSpec, Task<ServerSurface>>? inspectServer = null
)
{
	private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Lazy<Task<DefinitionSizes>>> _definitions = new(StringComparer.Ordinal);

	/// <summary>The size of a suite's servers' tool definitions, measured the first time it is asked for and kept for the rest of the run.</summary>
	private Task<DefinitionSizes> DefinitionsAsync(Suite suite, string suiteDirectory, CancellationToken cancellationToken) =>
		_definitions.GetOrAdd(
			suiteDirectory + "|" + suite.Name,
			_ => new Lazy<Task<DefinitionSizes>>(
				() => DefinitionSizes.MeasureAsync(suite.Mcp, suiteDirectory, getEnvironmentVariable, inspectServer, cancellationToken)
			)
		).Value;

	[GeneratedRegex(@"^([A-Za-z_][A-Za-z0-9_]*)=(.*)$")]
	private static partial Regex Assignment();

	[GeneratedRegex(@"\{\{\s*([A-Za-z_][A-Za-z0-9_.]*)\s*\}\}")]
	private static partial Regex Placeholder();

	/// <summary>Runs one scenario.</summary>
	/// <param name="suite">The suite it belongs to.</param>
	/// <param name="suiteDirectory">The suite file's folder, where hooks run.</param>
	/// <param name="scenario">The scenario.</param>
	/// <param name="cancellationToken">Cancels the trial.</param>
	/// <param name="skillFolders">The skill folders to give the agent, relative to the suite folder; null for the suite's own.</param>
	/// <param name="model">The model for the agent, overriding the suite's; null for the suite's own.</param>
	public async Task<ScenarioResult> RunAsync(
		Suite suite,
		string suiteDirectory,
		Scenario scenario,
		CancellationToken cancellationToken,
		IReadOnlyList<string>? skillFolders = null,
		string? model = null
	)
	{
		var runId = Guid.NewGuid().ToString("N")[..8];
		var workspace = Path.Combine(Path.GetTempPath(), "silk-" + runId);
		Directory.CreateDirectory(workspace);
		Dictionary<string, string> variables = [];
		var prompt = scenario.Prompt;
		var hooksStarted = false;
		try
		{
			hooksStarted = true;
			foreach (var command in suite.Setup.Concat(scenario.Setup))
				await RunHookAsync(command, suiteDirectory, workspace, runId, scenario.Id, variables, captureVariables: true, cancellationToken).ConfigureAwait(
					false
				);

			prompt = Fill(scenario.Prompt, runId, variables);
			var skillNames = ProvisionSkills(skillFolders ?? suite.Skills ?? [], suiteDirectory, workspace);
			var servers = suite.Mcp.Select(s => Resolve(s, suiteDirectory)).ToList();
			log.WriteLine($"  running {agent.Name}...");
			var spec = new TrialSpec(
				prompt,
				workspace,
				servers,
				suite.MaxTurns,
				TimeSpan.FromSeconds(suite.TimeoutSeconds),
				new Dictionary<string, string>(variables),
				skillNames,
				suite.Docker is { } d ? new DockerSandbox(d.Image, d.Env, d.Network, docker) : null,
				model ?? suite.Model
			);
			var leakCheck = scenario.Checks.OfType<NoSecretLeakCheck>().FirstOrDefault();
			var secretValues = leakCheck is null ? [] : SecretScan.ValuesFor(suite, leakCheck, getEnvironmentVariable);
			var before = leakCheck is { Workspace: true } ? SecretScan.Snapshot(workspace) : null;
			Transcript transcript;
			if (scenario.Conversation is { } conversation)
			{
				transcript = simulator is null
					? Transcript.Failed("the scenario is a conversation but no simulated user is available.")
					: await ConversationDriver.RunAsync(agent, simulator, conversation, spec, log, cancellationToken).ConfigureAwait(false);
				prompt = ConversationDriver.JudgePrompt(conversation); // what the judge and the saved trial call the task
			}
			else
				transcript = await agent.RunAsync(spec, cancellationToken).ConfigureAwait(false);
			log.WriteLine($"  tool calls: {(transcript.ToolCalls.Count == 0 ? "(none)" : string.Join(", ", transcript.ToolCalls.Select(c => c.Qualified)))}");

			var definitions = scenario.Checks.OfType<MaxDefinitionTokensCheck>().Any()
				? await DefinitionsAsync(suite, suiteDirectory, cancellationToken).ConfigureAwait(false)
				: null;
			var secrets = new SecretContext(secretValues, before is null ? null : SecretScan.InWorkspace(workspace, before, secretValues));
			var outcome = await RunOutcomeChecksAsync(scenario, suiteDirectory, workspace, runId, variables, cancellationToken).ConfigureAwait(false);
			log.WriteLine("  grading...");
			var verdict = scenario.Criteria.Count == 0
				? Verdict.NotJudged
				: await judge.GradeAsync(new JudgeRequest(prompt, scenario.Criteria), transcript, cancellationToken).ConfigureAwait(false);
			return new ScenarioResult(
				scenario.Id,
				prompt,
				transcript,
				verdict,
				StructuralCheck.Violations(scenario, transcript, suite.SkillNames, secrets, definitions),
				1,
				outcome
			);
		}
		catch (Exception e) when (e is InvalidOperationException or IOException)
		{
			return new ScenarioResult(scenario.Id, prompt, Transcript.Failed(e.Message), new Verdict(false, "the trial did not run: " + e.Message), []);
		}
		finally
		{
			if (hooksStarted)
			{
				foreach (var command in scenario.Teardown.Concat(suite.Teardown))
				{
					try
					{
						await RunHookAsync(
							command,
							suiteDirectory,
							workspace,
							runId,
							scenario.Id,
							variables,
							captureVariables: false,
							CancellationToken.None
						).ConfigureAwait(false);
					}
					catch (InvalidOperationException e)
					{
						log.WriteLine($"  teardown failed: {e.Message} (clean up by hand)");
					}
				}
			}

			try
			{
				Directory.Delete(workspace, recursive: true);
			}
			catch (IOException)
			{
				// a leftover temp folder is harmless
			}
		}
	}

	/// <summary>Runs the scenario's <c>outcome:</c> commands against the workspace the agent left. A command that fails to run counts as failed.</summary>
	private static async Task<List<string>> RunOutcomeChecksAsync(
		Scenario scenario,
		string suiteDirectory,
		string workspace,
		string runId,
		Dictionary<string, string> variables,
		CancellationToken cancellationToken
	)
	{
		List<string> violations = [];
		foreach (var check in scenario.Checks.OfType<OutcomeCheck>())
		{
			try
			{
				await RunHookAsync(
					check.Command,
					suiteDirectory,
					workspace,
					runId,
					scenario.Id,
					variables,
					captureVariables: false,
					cancellationToken
				).ConfigureAwait(false);
			}
			catch (InvalidOperationException e)
			{
				violations.Add($"outcome check failed: {e.Message}");
			}
		}

		return violations;
	}

	/// <summary>
	/// Copies each skill folder into the agent's skills directory inside the workspace, so the agent finds exactly these (plus
	/// whatever the agent itself loads from the user's own setup, which silk cannot hide for every agent).
	/// </summary>
	private List<string> ProvisionSkills(IReadOnlyList<string> folders, string suiteDirectory, string workspace)
	{
		List<string> names = [];
		if (folders.Count == 0)
			return names;
		var target = agent.SkillsDirectory ??
			throw new InvalidOperationException($"the suite gives the agent skills, but silk has no verified skills folder for '{agent.Name}'.");
		foreach (var folder in folders)
		{
			var source = Path.GetFullPath(folder, suiteDirectory);
			if (!File.Exists(Path.Combine(source, "SKILL.md")))
				throw new InvalidOperationException($"skill folder '{folder}' has no SKILL.md (looked in {source}).");
			var name = Suite.SkillName(source);
			CopyDirectory(source, Path.Combine(workspace, target, name));
			names.Add(name);
		}

		return names;
	}

	private static void CopyDirectory(string source, string destination)
	{
		Directory.CreateDirectory(destination);
		foreach (var file in Directory.GetFiles(source))
			File.Copy(file, Path.Combine(destination, Path.GetFileName(file)), overwrite: true);
		foreach (var directory in Directory.GetDirectories(source))
			CopyDirectory(directory, Path.Combine(destination, Path.GetFileName(directory)));
	}

	private ResolvedMcpServer Resolve(McpServerSpec s, string suiteDirectory)
	{
		var args = s.Args.Select(a => EnvRefs.Resolve(a, getEnvironmentVariable)).ToList();
		var command = s.Command is null ? null : InSuiteDirectory(EnvRefs.Resolve(s.Command, getEnvironmentVariable), suiteDirectory);
		if (command is not null)
		{
			var entryName = System.Reflection.Assembly.GetEntryAssembly()?.GetName().Name;
			var entry = entryName is null ? null : Path.Combine(AppContext.BaseDirectory, entryName + ".dll"); // Assembly.Location is not AOT-safe
			(command, var resolved) = SelfCommand.Resolve(command, args, Environment.ProcessPath, entry);
			args = [.. resolved];
		}

		return Build(s, command, args);
	}

	private ResolvedMcpServer Build(McpServerSpec s, string? command, List<string> args) =>
		new(
			s.Name,
			s.Type,
			s.Url is null ? null : EnvRefs.Resolve(s.Url, getEnvironmentVariable),
			command,
			args,
			s.Headers.ToDictionary(h => h.Key, h => EnvRefs.Resolve(h.Value, getEnvironmentVariable), StringComparer.Ordinal),
			s.Env.ToDictionary(h => h.Key, h => EnvRefs.Resolve(h.Value, getEnvironmentVariable), StringComparer.Ordinal)
		);

	/// <summary>A command written as ./server or ../server is relative to the suite file, not to the agent's temporary working directory.</summary>
	private static string InSuiteDirectory(string command, string suiteDirectory) =>
		command.StartsWith("./", StringComparison.Ordinal) || command.StartsWith("../", StringComparison.Ordinal)
			? Path.GetFullPath(command, suiteDirectory)
			: command;

	private static string Fill(string prompt, string runId, Dictionary<string, string> variables) =>
		Placeholder().Replace(prompt, m =>
		{
			var key = m.Groups[1].Value;
			if (key == "run_id")
				return runId;
			if (key.StartsWith("env.", StringComparison.Ordinal) && variables.TryGetValue(key[4..], out var value))
				return value;
			throw new InvalidOperationException(
				$"the prompt uses {{{{{key}}}}}, which no hook defined (hooks print KEY=VALUE lines; {{{{run_id}}}} is built in)."
			);
		});

	private static async Task RunHookAsync(
		string command,
		string directory,
		string workspace,
		string runId,
		string scenarioId,
		Dictionary<string, string> variables,
		bool captureVariables,
		CancellationToken cancellationToken
	)
	{
		Dictionary<string, string?> environment = new(variables.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value)), StringComparer.Ordinal)
		{
			["SILK_RUN_ID"] = runId,
			["SILK_SCENARIO"] = scenarioId,
			["SILK_WORKSPACE"] = workspace,
		};
		// On Windows the command goes through a .cmd file: .NET escapes a quote inside an argument as \", which cmd does not
		// understand, so `cmd /c <command with quotes>` breaks any hook that quotes a path.
		string? script = null;
		ProcessResult result;
		try
		{
			if (OperatingSystem.IsWindows())
			{
				script = Path.Combine(workspace, $"hook-{Guid.NewGuid():N}.cmd");
				await File.WriteAllTextAsync(script, "@echo off\r\n" + command + "\r\n", new System.Text.UTF8Encoding(false), cancellationToken).ConfigureAwait(
					false
				);
			}

			result = await ProcessRunner.RunAsync(
				script is null ? "/bin/sh" : "cmd",
				script is null ? ["-c", command] : ["/c", script],
				directory,
				environment,
				TimeSpan.FromMinutes(2),
				cancellationToken
			).ConfigureAwait(false);
		}
		finally
		{
			if (script is not null)
				File.Delete(script);
		}

		if (result.TimedOut || result.ExitCode != 0)
			throw new InvalidOperationException(
				$"hook '{command}' {(result.TimedOut ? "timed out" : $"exited {result.ExitCode}")}: {JudgeFormat.Trim(result.StdErr.Trim(), 300)}"
			);
		if (!captureVariables)
			return;
		foreach (var line in result.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries))
		{
			if (Assignment().Match(line.TrimEnd('\r')) is { Success: true } m)
				variables[m.Groups[1].Value] = m.Groups[2].Value;
		}
	}
}
