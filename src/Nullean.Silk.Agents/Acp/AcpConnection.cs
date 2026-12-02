using System.Text.Json;
using System.Text.Json.Nodes;

namespace Nullean.Silk.Agents.Acp;

/// <summary>One JSON-RPC message of an ACP conversation, with who sent it.</summary>
/// <param name="FromAgent">True when the agent sent it, false when silk did.</param>
/// <param name="Message">The message.</param>
public sealed record AcpMessage(bool FromAgent, JsonObject Message);

/// <summary>The agent answered a request with a JSON-RPC error.</summary>
/// <param name="code">The error code.</param>
/// <param name="message">The error message.</param>
public sealed class AcpException(int code, string message) : Exception(message)
{
	/// <summary>The JSON-RPC error code. -32000 is what ACP agents use for "authentication required".</summary>
	public int Code { get; } = code;
}

/// <summary>
/// The client end of an Agent Client Protocol conversation: newline-delimited JSON-RPC 2.0 over a reader and a writer (an agent's
/// standard output and input). It correlates requests with responses, keeps the whole conversation as a log, and answers the
/// agent's own requests: a permission request is allowed (the eval observes the agent's judgment, not a human's), and anything else
/// is refused, because silk advertises no file system or terminal capability.
/// </summary>
public sealed class AcpConnection : IDisposable
{
	private readonly TextReader _fromAgent;
	private readonly TextWriter _toAgent;
	private readonly Lock _lock = new();
	private readonly Dictionary<long, TaskCompletionSource<JsonNode?>> _pending = [];
	private readonly List<AcpMessage> _log = [];
	private readonly CancellationTokenSource _stop = new();
	private readonly Task _reader;
	private long _nextId;

	/// <summary>Starts reading from <paramref name="fromAgent"/>.</summary>
	/// <param name="fromAgent">What the agent writes: one JSON message per line.</param>
	/// <param name="toAgent">What the agent reads.</param>
	public AcpConnection(TextReader fromAgent, TextWriter toAgent)
	{
		_fromAgent = fromAgent;
		_toAgent = toAgent;
		_reader = Task.Run(ReadLoopAsync);
	}

	/// <summary>Every message so far, in order.</summary>
	public IReadOnlyList<AcpMessage> Log
	{
		get
		{
			lock (_lock)
				return [.. _log];
		}
	}

	/// <summary>Lines the agent wrote that were not JSON (log output on a stream that should be protocol only).</summary>
	public IReadOnlyList<string> Noise
	{
		get
		{
			lock (_lock)
				return [.. _noise];
		}
	}

	private readonly List<string> _noise = [];

	/// <summary>Sends a request and waits for its result.</summary>
	/// <param name="method">The method name.</param>
	/// <param name="parameters">The parameters.</param>
	/// <param name="cancellationToken">Cancels the wait.</param>
	/// <exception cref="AcpException">The agent answered with an error.</exception>
	/// <exception cref="InvalidOperationException">The agent's output ended before it answered.</exception>
	public async Task<JsonNode?> RequestAsync(string method, JsonNode? parameters, CancellationToken cancellationToken)
	{
		var id = Interlocked.Increment(ref _nextId);
		var completion = new TaskCompletionSource<JsonNode?>(TaskCreationOptions.RunContinuationsAsynchronously);
		lock (_lock)
			_pending[id] = completion;
		await SendAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = parameters }).ConfigureAwait(false);
		return await completion.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
	}

	/// <summary>Sends a notification (a request nobody answers).</summary>
	/// <param name="method">The method name.</param>
	/// <param name="parameters">The parameters.</param>
	public Task NotifyAsync(string method, JsonNode? parameters) =>
		SendAsync(new JsonObject { ["jsonrpc"] = "2.0", ["method"] = method, ["params"] = parameters });

	private async Task SendAsync(JsonObject message)
	{
		var line = message.ToJsonString();
		lock (_lock)
			_log.Add(new AcpMessage(false, message));
		try
		{
			await _toAgent.WriteLineAsync(line).ConfigureAwait(false);
			await _toAgent.FlushAsync().ConfigureAwait(false);
		}
		catch (IOException)
		{
			// the agent is gone; the pending request is failed by the read loop when its output ends
		}
	}

	private async Task ReadLoopAsync()
	{
		try
		{
			string? line;
			while (!_stop.IsCancellationRequested && (line = await _fromAgent.ReadLineAsync(_stop.Token).ConfigureAwait(false)) is not null)
			{
				if (line.Length == 0)
					continue;
				JsonObject? message;
				try
				{
					message = JsonNode.Parse(line) as JsonObject;
				}
				catch (JsonException)
				{
					message = null;
				}

				if (message is null)
				{
					lock (_lock)
						_noise.Add(line);
					continue;
				}

				lock (_lock)
					_log.Add(new AcpMessage(true, message));
				await HandleAsync(message).ConfigureAwait(false);
			}
		}
		catch (Exception e) when (e is OperationCanceledException or IOException or ObjectDisposedException)
		{
			// shutting down
		}
		finally
		{
			FailPending(new InvalidOperationException("the agent's output ended before it answered."));
		}
	}

	private async Task HandleAsync(JsonObject message)
	{
		var method = message["method"]?.GetValue<string>();
		var hasId = message.TryGetPropertyValue("id", out var id) && id is not null;
		if (method is null)
		{
			if (hasId && TryTake(id!, out var completion))
			{
				if (message["error"] is JsonObject error)
					completion.TrySetException(new AcpException(error["code"]?.GetValue<int>() ?? 0, error["message"]?.GetValue<string>() ?? "error"));
				else
					completion.TrySetResult(message["result"]?.DeepClone());
			}

			return;
		}

		if (!hasId)
			return; // a notification: it is in the log, the transcript builder reads it there

		// the agent is asking the client for something
		if (method == "session/request_permission")
		{
			var optionId = ChooseOption(message["params"]?["options"] as JsonArray);
			var outcome = optionId is null
				? new JsonObject { ["outcome"] = "cancelled" }
				: new JsonObject { ["outcome"] = "selected", ["optionId"] = optionId };
			await SendAsync(new JsonObject
			{
				["jsonrpc"] = "2.0",
				["id"] = id!.DeepClone(),
				["result"] = new JsonObject { ["outcome"] = outcome }
			}).ConfigureAwait(false);
			return;
		}

		await SendAsync(new JsonObject
		{
			["jsonrpc"] = "2.0",
			["id"] = id!.DeepClone(),
			["error"] = new JsonObject { ["code"] = -32601, ["message"] = $"silk does not support {method}" },
		}).ConfigureAwait(false);
	}

	/// <summary>The option to answer a permission request with: allow once if offered, otherwise any allow, otherwise none.</summary>
	/// <param name="options">The agent's options.</param>
	public static string? ChooseOption(JsonArray? options)
	{
		var all = (options ?? []).OfType<JsonObject>().ToList();
		var chosen = all.FirstOrDefault(o => o["kind"]?.GetValue<string>() == "allow_once") ?? all.FirstOrDefault(
			o => o["kind"]?.GetValue<string>() is { } k && k.StartsWith("allow", StringComparison.Ordinal)
		);
		return chosen?["optionId"]?.GetValue<string>();
	}

	private bool TryTake(JsonNode id, out TaskCompletionSource<JsonNode?> completion)
	{
		completion = null!;
		if (!id.AsValue().TryGetValue<long>(out var key))
			return false;
		lock (_lock)
		{
			if (!_pending.Remove(key, out var found))
				return false;
			completion = found;
			return true;
		}
	}

	private void FailPending(Exception e)
	{
		List<TaskCompletionSource<JsonNode?>> all;
		lock (_lock)
		{
			all = [.. _pending.Values];
			_pending.Clear();
		}

		foreach (var c in all)
			c.TrySetException(e);
	}

	/// <summary>Stops reading.</summary>
	public void Dispose()
	{
		_stop.Cancel();
		try
		{
			_reader.Wait(TimeSpan.FromSeconds(2));
		}
		catch (AggregateException)
		{
			// the loop already reported
		}

		_stop.Dispose();
	}
}
