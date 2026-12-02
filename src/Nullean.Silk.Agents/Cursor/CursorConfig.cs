using System.Text.Json.Nodes;
using Nullean.Silk.Running;

namespace Nullean.Silk.Agents.Cursor;

/// <summary>The MCP servers of a suite as a Cursor <c>.cursor/mcp.json</c> file (project level, in the agent's workspace).</summary>
public static class CursorConfig
{
	/// <summary>Builds the file's JSON.</summary>
	/// <param name="servers">The servers, with every <c>env:</c> reference resolved.</param>
	/// <exception cref="InvalidOperationException">A server has a type Cursor cannot take.</exception>
	public static JsonObject Build(IReadOnlyList<ResolvedMcpServer> servers)
	{
		var map = new JsonObject();
		foreach (var server in servers)
		{
			switch (server.Type)
			{
				case "stdio":
					{
						var entry = new JsonObject
						{
							["command"] = server.Command,
							["args"] = new JsonArray([.. server.Args.Select(a => JsonValue.Create(a))])
						};
						if (server.Env.Count > 0)
							entry["env"] = new JsonObject(server.Env.Select(e => new KeyValuePair<string, JsonNode?>(e.Key, e.Value)));
						map[server.Name] = entry;
						break;
					}
				case "http" or "sse":
					{
						var entry = new JsonObject { ["url"] = server.Url };
						if (server.Headers.Count > 0)
							entry["headers"] = new JsonObject(server.Headers.Select(h => new KeyValuePair<string, JsonNode?>(h.Key, h.Value)));
						map[server.Name] = entry;
						break;
					}
				default:
					throw new InvalidOperationException(
						$"MCP server '{server.Name}' is {server.Type}, which Cursor does not support: it takes stdio, http and sse."
					);
			}
		}

		return new JsonObject { ["mcpServers"] = map };
	}
}
