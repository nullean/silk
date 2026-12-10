using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Nullean.Silk.Running;
using Nullean.Silk.Transcripts;

namespace Nullean.Silk.Agents.Acp;

/// <summary>
/// Drives any agent that speaks the Agent Client Protocol over stdio (<c>gemini --acp</c>, <c>copilot --acp</c>, <c>opencode acp</c>):
/// initialize, <c>session/new</c> with the suite's MCP servers in the workspace, one <c>session/prompt</c>, then the transcript is
/// built from the <c>session/update</c> notifications. Permission requests are allowed. silk advertises no file system or terminal
/// capability, so the agent uses its own tools. ACP has no turn limit and no required usage report: a <c>max_turns</c> check cannot be
/// verified and usage is empty.
/// </summary>
/// <param name="name">The name <c>--agent</c> uses.</param>
/// <param name="executable">The agent's executable.</param>
/// <param name="arguments">The arguments that start its ACP server.</param>
/// <param name="mcpSettle">
/// How long to wait after <c>session/new</c> before prompting, when the suite has MCP servers. Some agents (Copilot) connect their MCP
/// servers in the background and answer a prompt that arrives too early as if the tools did not exist; ACP has no "ready" signal, so a
/// wait is all there is. <c>SILK_ACP_SETTLE_MS</c> overrides it.
/// </param>
/// <param name="skillsDirectory">Where the agent finds project skills relative to its working directory, or null when that is not verified.</param>
public sealed class AcpRunner(
	string name,
	string executable,
	IReadOnlyList<string> arguments,
	TimeSpan mcpSettle = default,
	string? skillsDirectory = null
) : IAgentRunner
{
	/// <inheritdoc />
	public string Name => name;

	/// <inheritdoc />
	public string? SkillsDirectory => skillsDirectory;

	/// <inheritdoc />
	public async Task<Transcript> RunAsync(TrialSpec spec, CancellationToken cancellationToken)
	{
		if (spec.Model is not null)
			return Transcript.Failed(
				$"silk cannot select a model for the ACP agent '{name}' yet: it would run its default instead of '{spec.Model}'. Remove the model, or use claude, codex or cursor."
			);
		if (spec.Sandbox is not null)
			return Transcript.Failed(
				$"the Docker sandbox is not supported for the ACP agent '{name}' yet: it needs a long-lived container, and silk only wraps one-shot runs."
			);
		var info = new ProcessStartInfo(executable)
		{
			RedirectStandardInput = true,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			UseShellExecute = false,
			WorkingDirectory = spec.WorkingDirectory,
			StandardOutputEncoding = new UTF8Encoding(false),
			StandardInputEncoding = new UTF8Encoding(false),
		};
		foreach (var argument in arguments)
			info.ArgumentList.Add(argument);
		foreach (var (key, value) in spec.Environment)
			info.Environment[key] = value;

		Process process;
		try
		{
			process = Process.Start(info) ?? throw new InvalidOperationException($"could not start '{executable}'.");
		}
		catch (System.ComponentModel.Win32Exception e)
		{
			return Transcript.Failed($"could not start '{executable}' - is it on PATH? ({e.Message})");
		}

		using (process)
		{
			var stderr = process.StandardError.ReadToEndAsync(CancellationToken.None);
			using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
			timeout.CancelAfter(spec.Timeout);
			using var connection = new AcpConnection(process.StandardOutput, process.StandardInput);
			string? failure = null;
			try
			{
				await ConverseAsync(connection, spec, mcpSettle, timeout.Token).ConfigureAwait(false);
			}
			catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
			{
				failure = string.Create(CultureInfo.InvariantCulture, $"timed out after {spec.Timeout}");
			}
			catch (AcpException)
			{
				// the agent's error is in the log, and the transcript builder words it
			}
			catch (InvalidOperationException e)
			{
				failure = e.Message;
			}
			finally
			{
				Stop(process);
			}

			var errors = await stderr.ConfigureAwait(false);
			return AcpTranscript.Build(connection.Log, failure, errors, [.. spec.McpServers.Select(s => s.Name)]);
		}
	}

	private static async Task ConverseAsync(AcpConnection connection, TrialSpec spec, TimeSpan mcpSettle, CancellationToken cancellationToken)
	{
		var init = await connection.RequestAsync(
			"initialize",
			new JsonObject
			{
				["protocolVersion"] = 1,
				["clientCapabilities"] = new JsonObject
				{
					["fs"] = new JsonObject { ["readTextFile"] = false, ["writeTextFile"] = false },
					["terminal"] = false,
				},
			},
			cancellationToken
		).ConfigureAwait(false);
		var mcpCapabilities = init?["agentCapabilities"]?["mcpCapabilities"];
		var servers = new JsonArray();
		foreach (var server in spec.McpServers)
			servers.Add((JsonNode?)Describe(server, mcpCapabilities));

		var session = await connection.RequestAsync(
			"session/new",
			new JsonObject { ["cwd"] = spec.WorkingDirectory, ["mcpServers"] = servers },
			cancellationToken
		).ConfigureAwait(false);
		if (spec.McpServers.Count > 0)
		{
			var settle = int.TryParse(
				spec.Environment.GetValueOrDefault("SILK_ACP_SETTLE_MS") ?? Environment.GetEnvironmentVariable("SILK_ACP_SETTLE_MS"),
				out var ms
			) ? TimeSpan.FromMilliseconds(ms) : mcpSettle;
			if (settle > TimeSpan.Zero)
				await Task.Delay(settle, cancellationToken).ConfigureAwait(false);
		}

		var sessionId = session?["sessionId"]?.GetValue<string>() ?? throw new InvalidOperationException("session/new returned no sessionId.");
		await connection.RequestAsync(
			"session/prompt",
			new JsonObject { ["sessionId"] = sessionId, ["prompt"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = spec.Prompt }) },
			cancellationToken
		).ConfigureAwait(false);
	}

	/// <summary>An MCP server as <c>session/new</c> takes it.</summary>
	/// <param name="server">The server.</param>
	/// <param name="capabilities">The agent's <c>mcpCapabilities</c>, to refuse a transport it does not support.</param>
	/// <exception cref="InvalidOperationException">The agent cannot take this kind of server.</exception>
	public static JsonObject Describe(ResolvedMcpServer server, JsonNode? capabilities)
	{
		switch (server.Type)
		{
			case "stdio":
				return new JsonObject
				{
					["name"] = server.Name,
					["command"] = server.Command,
					["args"] = new JsonArray([.. server.Args.Select(a => JsonValue.Create(a))]),
					["env"] = new JsonArray([.. server.Env.Select(e => (JsonNode)new JsonObject { ["name"] = e.Key, ["value"] = e.Value })]),
				};
			case "http" or "sse":
				if (capabilities?[server.Type]?.GetValue<bool>() != true)
					throw new InvalidOperationException(
						$"the agent does not support {server.Type} MCP servers (server '{server.Name}'): its mcpCapabilities do not include {server.Type}."
					);
				return new JsonObject
				{
					["type"] = server.Type,
					["name"] = server.Name,
					["url"] = server.Url,
					["headers"] = new JsonArray([.. server.Headers.Select(h => (JsonNode)new JsonObject { ["name"] = h.Key, ["value"] = h.Value })]),
				};
			default:
				throw new InvalidOperationException($"MCP server '{server.Name}' is {server.Type}, which ACP does not support.");
		}
	}

	private static void Stop(Process process)
	{
		try
		{
			process.StandardInput.Close();
		}
		catch (IOException)
		{
			// already closed
		}

		try
		{
			if (!process.WaitForExit(TimeSpan.FromSeconds(2)))
				process.Kill(entireProcessTree: true);
		}
		catch (InvalidOperationException)
		{
			// already exited
		}
	}
}
