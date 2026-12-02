// Ported from elastic/mcp-elastic-co-tests (src/McpElastic.Agentic/McpConfig.cs); see DECISIONS.md.
using System.Text.Json.Nodes;
using Nullean.Silk.Running;

namespace Nullean.Silk.Agents.ClaudeCode;

/// <summary>
/// The scratch <c>.mcp.json</c>-shaped file passed with <c>--strict-mcp-config</c>, so the agent sees only the servers a suite
/// names, not whatever the user's own global or project config has. It holds real credentials: it is written readable by the
/// owner only, and the runner deletes it after the run.
/// </summary>
public static class ClaudeMcpConfig
{
	/// <summary>The config as JSON text.</summary>
	/// <param name="servers">The servers, with every <c>env:</c> reference resolved.</param>
	public static string Render(IReadOnlyList<ResolvedMcpServer> servers)
	{
		var map = new JsonObject();
		foreach (var server in servers)
		{
			var entry = new JsonObject { ["type"] = server.Type };
			if (server.Type == "stdio")
			{
				entry["command"] = server.Command;
				entry["args"] = new JsonArray([.. server.Args.Select(a => (JsonNode?)JsonValue.Create(a))]);
				if (server.Env.Count > 0)
					entry["env"] = ToObject(server.Env);
			}
			else
			{
				entry["url"] = server.Url;
				if (server.Headers.Count > 0)
					entry["headers"] = ToObject(server.Headers);
			}

			map[server.Name] = entry;
		}

		return new JsonObject { ["mcpServers"] = map }.ToJsonString();
	}

	/// <summary>Writes the config to <paramref name="directory"/> and returns its path.</summary>
	/// <param name="directory">A scratch directory.</param>
	/// <param name="servers">The servers, with every <c>env:</c> reference resolved.</param>
	public static string Write(string directory, IReadOnlyList<ResolvedMcpServer> servers)
	{
		var path = Path.Combine(directory, "mcp-config.json");
		File.WriteAllText(path, Render(servers));
		if (!OperatingSystem.IsWindows())
			File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
		return path;
	}

	private static JsonObject ToObject(IReadOnlyDictionary<string, string> values)
	{
		var result = new JsonObject();
		foreach (var (key, value) in values)
			result[key] = value;
		return result;
	}
}
