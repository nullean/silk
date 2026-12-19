using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Nullean.Silk.Model;
using Nullean.Silk.Running;

namespace Nullean.Silk.Inspecting;

/// <summary>One tool as a server lists it.</summary>
/// <param name="Name">The tool's name.</param>
/// <param name="Description">The tool's description, or null when it has none.</param>
/// <param name="InputSchema">The tool's input schema, or null when the server sent none.</param>
/// <param name="Annotations">The tool's annotations, or null when the server sent none.</param>
/// <param name="Raw">The whole definition as the server sent it.</param>
public sealed record ToolDefinition(string Name, string? Description, JsonNode? InputSchema, JsonObject? Annotations, JsonObject Raw)
{
	/// <summary>
	/// What the definition adds to an agent's context, as an estimate: four characters a token over the name, the description, the
	/// input schema and the annotations, the same estimate as <see cref="Scoring.SkillFootprint"/>. Agents format tool lists in their own
	/// ways, so this is a size to compare, not a bill.
	/// </summary>
	public int EstimatedTokens
	{
		get
		{
			var characters = Name.Length + (Description?.Length ?? 0) + (InputSchema?.ToJsonString().Length ?? 0) + (Annotations?.ToJsonString().Length ?? 0);
			return (characters + 3) / 4;
		}
	}
}

/// <summary>What a server said about itself: the tools it lists.</summary>
/// <param name="Server">The name the suite gives the server.</param>
/// <param name="ReportedName">The name the server reports in <c>initialize</c>, or null.</param>
/// <param name="ProtocolVersion">The protocol version the server answered with, or null.</param>
/// <param name="Tools">The tools, in the order the server listed them.</param>
public sealed record ServerSurface(string Server, string? ReportedName, string? ProtocolVersion, IReadOnlyList<ToolDefinition> Tools)
{
	/// <summary>The estimated tokens of every tool definition together.</summary>
	public int EstimatedTokens => Tools.Sum(t => t.EstimatedTokens);
}

/// <summary>A server could not be inspected. The message never holds a resolved credential.</summary>
/// <param name="message">What went wrong.</param>
public sealed class McpInspectException(string message) : Exception(message);

/// <summary>
/// Asks an MCP server for its tool list with no agent in between: <c>initialize</c>, <c>notifications/initialized</c>, then
/// <c>tools/list</c> (every page). It speaks stdio and streamable HTTP. It sends nothing from a suite but the server's own command,
/// arguments, environment and headers, and a failure message names the server and the problem, never a header or an argument value.
/// </summary>
public static class McpInspector
{
	private const string ProtocolVersion = "2025-06-18";

	/// <summary>Lists the tools of <paramref name="spec"/>.</summary>
	/// <param name="spec">The server, as a suite writes it. <c>env:NAME</c> references are resolved here.</param>
	/// <param name="suiteDirectory">The folder a command written as <c>./server</c> is relative to.</param>
	/// <param name="getEnvironmentVariable">Reads an environment variable.</param>
	/// <param name="timeout">How long the whole inspection may take.</param>
	/// <param name="httpHandler">The handler an HTTP server is reached through, or null for the default; tests pass a fake.</param>
	/// <param name="cancellationToken">Cancels the inspection.</param>
	/// <exception cref="McpInspectException">The server did not connect, answered badly or is of a type silk does not inspect.</exception>
	public static async Task<ServerSurface> InspectAsync(
		McpServerSpec spec,
		string suiteDirectory,
		Func<string, string?> getEnvironmentVariable,
		TimeSpan timeout,
		HttpMessageHandler? httpHandler,
		CancellationToken cancellationToken
	)
	{
		using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		cts.CancelAfter(timeout);
		try
		{
			IRpc rpc = spec.Type switch
			{
				"stdio" => StdioRpc.Start(spec, suiteDirectory, getEnvironmentVariable),
				"http" => new HttpRpc(spec, getEnvironmentVariable, httpHandler),
				"sse" =>
					throw new McpInspectException(
						$"MCP server '{spec.Name}' uses the legacy sse transport, which silk does not inspect; serve it over streamable http, or lint another."
					),
				_ => throw new McpInspectException($"MCP server '{spec.Name}' has the type '{spec.Type}', which silk does not inspect."),
			};
			await using (rpc.ConfigureAwait(false))
				return await ListAsync(spec.Name, rpc, cts.Token).ConfigureAwait(false);
		}
		catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
		{
			throw new McpInspectException($"MCP server '{spec.Name}' did not answer within {timeout.TotalSeconds:0} seconds.");
		}
		catch (InvalidOperationException e)
		{
			// an env: reference that is not set: the message names the variable, never a value
			throw new McpInspectException($"MCP server '{spec.Name}': {e.Message}");
		}
	}

	/// <summary>Does the handshake and reads every page of <c>tools/list</c>. Separate from the transports so it is testable.</summary>
	internal static async Task<ServerSurface> ListAsync(string server, IRpc rpc, CancellationToken cancellationToken)
	{
		var init = await rpc.RequestAsync(
			"initialize",
			new JsonObject
			{
				["protocolVersion"] = ProtocolVersion,
				["capabilities"] = new JsonObject(),
				["clientInfo"] = new JsonObject { ["name"] = "silk-lint", ["version"] = "0" },
			},
			cancellationToken
		).ConfigureAwait(false);
		var reportedName = init?["serverInfo"]?["name"]?.GetValue<string>();
		var version = init?["protocolVersion"]?.GetValue<string>();
		await rpc.NotifyAsync("notifications/initialized", cancellationToken).ConfigureAwait(false);

		List<ToolDefinition> tools = [];
		string? cursor = null;
		for (var page = 0; page < 100; page++)
		{
			var pageParameters = new JsonObject();
			if (cursor is not null)
				pageParameters["cursor"] = cursor;
			var result = await rpc.RequestAsync("tools/list", pageParameters, cancellationToken).ConfigureAwait(false);
			if (result?["tools"] is not JsonArray list)
				throw new McpInspectException($"MCP server '{server}' answered tools/list without a \"tools\" list.");
			foreach (var item in list)
			{
				if (item is not JsonObject tool)
					throw new McpInspectException($"MCP server '{server}' listed a tool that is not an object.");
				tools.Add(
					new ToolDefinition(
						tool["name"] is JsonValue n && n.TryGetValue<string>(out var name) ? name : "",
						tool["description"] is JsonValue d && d.TryGetValue<string>(out var description) ? description : null,
						tool["inputSchema"]?.DeepClone(),
						tool["annotations"] as JsonObject is { } a ? (JsonObject)a.DeepClone() : null,
						(JsonObject)tool.DeepClone()
					)
				);
			}

			cursor = result["nextCursor"] is JsonValue c && c.TryGetValue<string>(out var next) && next.Length > 0 ? next : null;
			if (cursor is null)
				return new ServerSurface(server, reportedName, version, tools);
		}

		throw new McpInspectException($"MCP server '{server}' kept returning pages of tools; stopped after 100.");
	}

	/// <summary>A JSON-RPC conversation with a server, over whichever transport.</summary>
	internal interface IRpc : IAsyncDisposable
	{
		/// <summary>Sends a request and returns its result.</summary>
		Task<JsonNode?> RequestAsync(string method, JsonNode? parameters, CancellationToken cancellationToken);

		/// <summary>Sends a notification.</summary>
		Task NotifyAsync(string method, CancellationToken cancellationToken);
	}

	private static JsonNode? ResultOf(string server, JsonObject message)
	{
		if (message["error"] is JsonObject error)
			throw new McpInspectException(
				$"MCP server '{server}' answered with an error: {error["message"]?.ToString() ?? "(no message)"} (code {error["code"]?.ToString() ?? "?"})."
			);
		return message["result"];
	}

	private sealed class StdioRpc : IRpc
	{
		private readonly string _server;
		private readonly Process _process;
		private readonly StringBuilder _stderr = new();
		private long _nextId;

		private StdioRpc(string server, Process process)
		{
			_server = server;
			_process = process;
			process.ErrorDataReceived += (_, e) =>
			{
				if (e.Data is not null && _stderr.Length < 2000)
					lock (_stderr)
						_stderr.AppendLine(e.Data);
			};
		}

		public static StdioRpc Start(McpServerSpec spec, string suiteDirectory, Func<string, string?> env)
		{
			if (spec.Command is null)
				throw new McpInspectException($"MCP server '{spec.Name}' is stdio and names no command.");
			var args = spec.Args.Select(a => EnvRefs.Resolve(a, env)).ToList();
			var command = EnvRefs.Resolve(spec.Command, env);
			if (command.StartsWith("./", StringComparison.Ordinal) || command.StartsWith("../", StringComparison.Ordinal))
				command = Path.GetFullPath(command, suiteDirectory);
			var entryName = System.Reflection.Assembly.GetEntryAssembly()?.GetName().Name;
			var entry = entryName is null ? null : Path.Combine(AppContext.BaseDirectory, entryName + ".dll");
			var (resolvedCommand, resolvedArgs) = SelfCommand.Resolve(command, args, Environment.ProcessPath, entry);
			var info = new ProcessStartInfo(resolvedCommand)
			{
				RedirectStandardInput = true,
				RedirectStandardOutput = true,
				RedirectStandardError = true,
				UseShellExecute = false,
				WorkingDirectory = suiteDirectory,
				StandardInputEncoding = new UTF8Encoding(false),
				StandardOutputEncoding = Encoding.UTF8,
			};
			foreach (var a in resolvedArgs)
				info.ArgumentList.Add(a);
			foreach (var (key, value) in spec.Env)
				info.Environment[key] = EnvRefs.Resolve(value, env);
			Process process;
			try
			{
				process = Process.Start(info) ?? throw new McpInspectException($"MCP server '{spec.Name}' did not start.");
			}
			catch (System.ComponentModel.Win32Exception e)
			{
				throw new McpInspectException($"MCP server '{spec.Name}' did not start: {e.Message}");
			}

			var rpc = new StdioRpc(spec.Name, process);
			process.BeginErrorReadLine();
			return rpc;
		}

		public async Task<JsonNode?> RequestAsync(string method, JsonNode? parameters, CancellationToken cancellationToken)
		{
			var id = Interlocked.Increment(ref _nextId);
			await WriteAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = parameters }).ConfigureAwait(false);
			while (await _process.StandardOutput.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
			{
				if (line.Length == 0 || JsonNodeOrNull(line) is not JsonObject message)
					continue; // log output on a stream that should be protocol only
				if (message["id"] is JsonValue v && v.TryGetValue<long>(out var got) && got == id && message["method"] is null)
					return ResultOf(_server, message);
			}

			// its last words arrive on a separate stream: give the process a moment to exit and the stream to drain before reporting
			using (var drain = new CancellationTokenSource(TimeSpan.FromSeconds(2)))
			{
				try
				{
					await _process.WaitForExitAsync(drain.Token).ConfigureAwait(false);
				}
				catch (OperationCanceledException)
				{
					// still running: report what there is
				}
			}

			string stderr;
			lock (_stderr)
				stderr = _stderr.ToString().Trim();
			throw new McpInspectException(
				$"MCP server '{_server}' ended before it answered {method}" + (stderr.Length == 0 ? "." : $"; it wrote to stderr: {Cut(stderr)}")
			);
		}

		public Task NotifyAsync(string method, CancellationToken cancellationToken) => WriteAsync(new JsonObject { ["jsonrpc"] = "2.0", ["method"] = method });

		private async Task WriteAsync(JsonObject message)
		{
			try
			{
				await _process.StandardInput.WriteLineAsync(message.ToJsonString()).ConfigureAwait(false);
				await _process.StandardInput.FlushAsync().ConfigureAwait(false);
			}
			catch (IOException)
			{
				// the server is gone; the read reports it
			}
		}

		public ValueTask DisposeAsync()
		{
			try
			{
				_process.StandardInput.Close();
				if (!_process.WaitForExit(500))
					_process.Kill(entireProcessTree: true);
			}
			catch (Exception e) when (e is InvalidOperationException or IOException)
			{
				// already gone
			}

			_process.Dispose();
			return ValueTask.CompletedTask;
		}
	}

	private sealed class HttpRpc : IRpc
	{
		private readonly string _server;
		private readonly Uri _uri;
		private readonly Dictionary<string, string> _headers;
		private readonly HttpClient _http;
		private string? _session;
		private bool _initialized;
		private long _nextId;

		public HttpRpc(McpServerSpec spec, Func<string, string?> env, HttpMessageHandler? handler)
		{
			_server = spec.Name;
			var url = spec.Url is null ? throw new McpInspectException($"MCP server '{spec.Name}' is http and names no url.") : EnvRefs.Resolve(spec.Url, env);
			_uri = Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https"
				? uri
				: throw new McpInspectException($"MCP server '{spec.Name}' has a url that is not an absolute http or https address.");
			_headers = spec.Headers.ToDictionary(h => h.Key, h => EnvRefs.Resolve(h.Value, env), StringComparer.Ordinal);
			_http = handler is null ? new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false }) : new HttpClient(handler);
			// a server behind a web firewall can refuse a request that names no client (Elastic's answers 403); the name is generic, never a person's
			_http.DefaultRequestHeaders.UserAgent.ParseAdd("silk-lint");
		}

		public async Task<JsonNode?> RequestAsync(string method, JsonNode? parameters, CancellationToken cancellationToken)
		{
			var id = Interlocked.Increment(ref _nextId);
			using var response = await PostAsync(
				new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = parameters },
				cancellationToken
			).ConfigureAwait(false);
			if (response.Headers.TryGetValues("Mcp-Session-Id", out var sessions))
				_session = sessions.FirstOrDefault();
			if (!response.IsSuccessStatusCode)
				throw new McpInspectException($"MCP server '{_server}' answered {method} with HTTP {(int)response.StatusCode}.");
			var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
			var contentType = response.Content.Headers.ContentType?.MediaType;
			foreach (var payload in contentType == "text/event-stream" ? SseData(body) : [body])
			{
				if (JsonNodeOrNull(payload) is not JsonObject message)
					continue;
				if (message["id"] is JsonValue v && v.TryGetValue<long>(out var got) && got == id && message["method"] is null)
				{
					_initialized |= method == "initialize";
					return ResultOf(_server, message);
				}
			}

			throw new McpInspectException($"MCP server '{_server}' did not answer {method} with a JSON-RPC response.");
		}

		public async Task NotifyAsync(string method, CancellationToken cancellationToken)
		{
			using var response = await PostAsync(new JsonObject { ["jsonrpc"] = "2.0", ["method"] = method }, cancellationToken).ConfigureAwait(false);
			if (!response.IsSuccessStatusCode)
				throw new McpInspectException($"MCP server '{_server}' answered {method} with HTTP {(int)response.StatusCode}.");
		}

		private async Task<HttpResponseMessage> PostAsync(JsonObject message, CancellationToken cancellationToken)
		{
			using var request = new HttpRequestMessage(HttpMethod.Post, _uri)
			{
				Content = new StringContent(message.ToJsonString(), Encoding.UTF8, "application/json"),
			};
			request.Headers.TryAddWithoutValidation("Accept", "application/json, text/event-stream");
			foreach (var (key, value) in _headers)
				request.Headers.TryAddWithoutValidation(key, value);
			if (_session is not null)
				request.Headers.TryAddWithoutValidation("Mcp-Session-Id", _session);
			if (_initialized)
				request.Headers.TryAddWithoutValidation("MCP-Protocol-Version", ProtocolVersion);
			try
			{
				return await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
			}
			catch (HttpRequestException e)
			{
				// the exception text can name the address; it never holds a header
				throw new McpInspectException($"MCP server '{_server}' could not be reached: {e.Message}");
			}
		}

		public ValueTask DisposeAsync()
		{
			_http.Dispose();
			return ValueTask.CompletedTask;
		}
	}

	/// <summary>The <c>data:</c> payloads of a server-sent events body, one per event.</summary>
	internal static IEnumerable<string> SseData(string body)
	{
		StringBuilder data = new();
		foreach (var raw in body.ReplaceLineEndings("\n").Split('\n'))
		{
			if (raw.Length == 0)
			{
				if (data.Length > 0)
					yield return data.ToString();
				data.Clear();
			}
			else if (raw.StartsWith("data:", StringComparison.Ordinal))
			{
				if (data.Length > 0)
					data.Append('\n');
				data.Append(raw["data:".Length..].TrimStart());
			}
		}

		if (data.Length > 0)
			yield return data.ToString();
	}

	private static JsonNode? JsonNodeOrNull(string text)
	{
		try
		{
			return JsonNode.Parse(text);
		}
		catch (JsonException)
		{
			return null;
		}
	}

	private static string Cut(string text) => text.Length <= 300 ? text : text[..300] + "…";
}
