using System.Text;
using Nullean.Silk.Running;

namespace Nullean.Silk.Agents.Codex;

/// <summary>
/// The MCP servers of a suite as Codex <c>-c key=value</c> overrides, plus the environment variables that carry their secrets.
/// A header value never goes on the command line (where <c>ps</c> would show it): Codex reads it from an environment variable
/// the config only names. Used with <c>--ignore-user-config</c>, so the agent sees these servers and none of the user's own.
/// </summary>
public static class CodexConfig
{
	/// <summary>The overrides and environment for a set of servers.</summary>
	/// <param name="Overrides">The <c>key=value</c> strings, each the argument of one <c>-c</c>.</param>
	/// <param name="Environment">Environment variables the overrides refer to by name.</param>
	public sealed record Result(IReadOnlyList<string> Overrides, IReadOnlyDictionary<string, string> Environment);

	/// <summary>Builds the overrides for <paramref name="servers"/>.</summary>
	/// <param name="servers">The servers, with every <c>env:</c> reference resolved.</param>
	/// <exception cref="InvalidOperationException">A server has a name or type Codex cannot take.</exception>
	public static Result Build(IReadOnlyList<ResolvedMcpServer> servers)
	{
		List<string> overrides = [];
		Dictionary<string, string> environment = [];
		foreach (var server in servers)
		{
			if (server.Name.Length == 0 || !server.Name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-'))
				throw new InvalidOperationException($"MCP server name '{server.Name}' cannot be used with Codex: use only letters, digits, '_' and '-'.");
			var prefix = $"mcp_servers.{server.Name}";
			switch (server.Type)
			{
				case "stdio":
					overrides.Add($"{prefix}.command={Toml(server.Command ?? "")}");
					overrides.Add($"{prefix}.args=[{string.Join(", ", server.Args.Select(Toml))}]");
					if (server.Env.Count > 0)
						overrides.Add($"{prefix}.env={{{string.Join(", ", server.Env.Select(e => $"{Toml(e.Key)} = {Toml(e.Value)}"))}}}");
					break;
				case "http":
					overrides.Add($"{prefix}.url={Toml(server.Url ?? "")}");
					if (server.Headers.Count > 0)
					{
						List<string> headers = [];
						foreach (var (name, value) in server.Headers)
						{
							var variable = "SILK_MCP_" + Sanitize(server.Name) + "_" + Sanitize(name);
							environment[variable] = value;
							headers.Add($"{Toml(name)} = {Toml(variable)}");
						}

						overrides.Add($"{prefix}.env_http_headers={{{string.Join(", ", headers)}}}");
					}

					break;
				default:
					throw new InvalidOperationException(
						$"MCP server '{server.Name}' is {server.Type}, which Codex does not support: it takes stdio and streamable http servers."
					);
			}

			// the eval observes the model's own judgment on these servers' tools, as the Claude runner does with bypassPermissions:
			// without this, non-interactive Codex cancels every MCP call ("user cancelled MCP tool call")
			overrides.Add($"{prefix}.default_tools_approval_mode=\"approve\"");
		}

		return new Result(overrides, environment);
	}

	/// <summary>A TOML basic string: quoted, with backslash, quote and control characters escaped.</summary>
	/// <param name="value">The text.</param>
	public static string Toml(string value)
	{
		var sb = new StringBuilder("\"");
		foreach (var c in value)
		{
			switch (c)
			{
				case '\\':
					sb.Append("\\\\");
					break;
				case '"':
					sb.Append("\\\"");
					break;
				case '\n':
					sb.Append("\\n");
					break;
				case '\r':
					sb.Append("\\r");
					break;
				case '\t':
					sb.Append("\\t");
					break;
				case < ' ' or '\u007f':
					sb.Append("\\u").Append(((int)c).ToString("x4", System.Globalization.CultureInfo.InvariantCulture));
					break;
				default:
					sb.Append(c);
					break;
			}
		}

		return sb.Append('"').ToString();
	}

	private static string Sanitize(string name) => new([.. name.Select(c => char.IsAsciiLetterOrDigit(c) ? char.ToUpperInvariant(c) : '_')]);
}
