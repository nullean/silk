using Nullean.Silk.Inspecting;
using Nullean.Silk.Model;

namespace Nullean.Silk.Checking;

/// <summary>How large each of a suite's servers' tool definitions are, measured once for a run, or why one could not be.</summary>
/// <param name="Tokens">Estimated tokens by server name.</param>
/// <param name="Errors">Why a server could not be inspected, by server name.</param>
public sealed record DefinitionSizes(IReadOnlyDictionary<string, int> Tokens, IReadOnlyDictionary<string, string> Errors)
{
	/// <summary>Asks each server in <paramref name="servers"/> for its tools. A server that cannot be reached is an entry in <see cref="Errors"/>, never an exception.</summary>
	/// <param name="servers">The servers to measure.</param>
	/// <param name="suiteDirectory">The suite's folder, where a stdio server's relative paths resolve.</param>
	/// <param name="getEnvironmentVariable">Reads an environment variable, for <c>env:</c> references.</param>
	/// <param name="inspect">How a server is inspected; null for <see cref="McpInspector"/>. Tests pass a fake.</param>
	/// <param name="cancellationToken">Cancels the measurement.</param>
	public static async Task<DefinitionSizes> MeasureAsync(
		IEnumerable<McpServerSpec> servers,
		string suiteDirectory,
		Func<string, string?> getEnvironmentVariable,
		Func<McpServerSpec, Task<ServerSurface>>? inspect = null,
		CancellationToken cancellationToken = default
	)
	{
		Dictionary<string, int> tokens = [with(StringComparer.Ordinal)];
		Dictionary<string, string> errors = [with(StringComparer.Ordinal)];
		foreach (var server in servers)
			try
			{
				var surface = inspect is null
					? await McpInspector.InspectAsync(
						server,
						suiteDirectory,
						getEnvironmentVariable,
						TimeSpan.FromSeconds(30),
						null,
						cancellationToken
					).ConfigureAwait(false)
					: await inspect(server).ConfigureAwait(false);
				tokens[server.Name] = surface.EstimatedTokens;
			}
			catch (McpInspectException e)
			{
				errors[server.Name] = e.Message;
			}

		return new DefinitionSizes(tokens, errors);
	}
}
