using Nullean.Silk.Yaml;

namespace Nullean.Silk.Model;

/// <summary>Reads a <c>*.silk.yaml</c> suite file.</summary>
public static class SuiteLoader
{
	/// <summary>Reads a suite from a file.</summary>
	/// <param name="path">The suite file.</param>
	/// <exception cref="FormatException">The file is not a valid suite; the message names the line.</exception>
	public static Suite Load(string path)
	{
		try
		{
			return Parse(File.ReadAllText(path));
		}
		catch (FormatException e)
		{
			throw new FormatException($"{path}: {e.Message}", e);
		}
	}

	/// <summary>Reads a suite from YAML text.</summary>
	/// <param name="yaml">The suite's YAML.</param>
	/// <exception cref="FormatException">The text is not a valid suite.</exception>
	public static Suite Parse(string yaml)
	{
		var root = YamlText.Parse(yaml).AsMap("the suite") ?? throw new FormatException("the suite is empty.");
		var name = root["name"].AsString("name") ?? throw new FormatException("the suite needs a name.");
		var environment = root["environment"].AsMap("environment");

		List<McpServerSpec> mcp = [];
		if (environment?["mcp"].AsMap("environment.mcp") is { } servers)
		{
			foreach (var (serverName, node) in servers.Entries)
				mcp.Add(
					ReadServer(serverName, node.AsMap($"environment.mcp.{serverName}") ?? throw new FormatException($"environment.mcp.{serverName} is empty."))
				);
		}

		var hooks = environment?["hooks"].AsMap("environment.hooks");
		var scenarioNodes = root["scenarios"].AsSeq("scenarios") ?? throw new FormatException("the suite needs scenarios.");
		List<Scenario> scenarios = [];
		foreach (var node in scenarioNodes.Items)
			scenarios.Add(ReadScenario(node.AsMap("a scenario") ?? throw new FormatException("a scenario is empty.")));
		if (scenarios.Count == 0)
			throw new FormatException("the suite has no scenarios.");
		var duplicate = scenarios.GroupBy(s => s.Id, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1);
		if (duplicate is not null)
			throw new FormatException($"duplicate scenario id '{duplicate.Key}'.");

		var trials = root["trials"].AsInt("trials") ?? 1;
		if (trials < 1)
			throw new FormatException("trials must be at least 1.");
		var docker = ReadSandbox(environment?["sandbox"]);
		var skills = root["skills"].AsStringList("skills");
		Dictionary<string, IReadOnlyList<string>> arms = [];
		if (root["arms"].AsMap("arms") is { } armMap)
		{
			foreach (var (armName, node) in armMap.Entries)
				arms[armName] = node.AsMap($"arms.{armName}")?["skills"].AsStringList($"arms.{armName}.skills") ?? [];
		}

		foreach (var skill in skills.Concat(arms.Values.SelectMany(a => a)))
		{
			if (string.IsNullOrWhiteSpace(Suite.SkillName(skill)))
				throw new FormatException($"'{skill}' is not a skill folder.");
		}

		return new Suite(
			name,
			mcp,
			hooks?["setup"].AsStringList("hooks.setup") ?? [],
			hooks?["teardown"].AsStringList("hooks.teardown") ?? [],
			root["max_turns"].AsInt("max_turns") ?? 12,
			root["timeout_seconds"].AsInt("timeout_seconds") ?? 300,
			scenarios,
			trials,
			skills,
			arms,
			docker
		);
	}

	/// <summary><c>sandbox: local</c> (the default) or <c>sandbox: {docker: {image, env, network}}</c>.</summary>
	private static DockerSpec? ReadSandbox(YamlNode? node)
	{
		if (node is null)
			return null;
		if (node is YamlScalar)
		{
			var kind = node.AsString("environment.sandbox");
			return kind == "local" ? null : throw new FormatException($"environment.sandbox is '{kind}'; use local, or a map with docker.");
		}

		var map = node.AsMap("environment.sandbox") ?? throw new FormatException("environment.sandbox is empty.");
		var docker = map["docker"].AsMap("environment.sandbox.docker") ??
			throw new FormatException("environment.sandbox needs a docker map (or the word local).");
		var image = docker["image"].AsString("sandbox.docker.image");
		if (string.IsNullOrWhiteSpace(image))
			throw new FormatException("sandbox.docker needs an image.");
		var env = docker["env"].AsStringList("sandbox.docker.env");
		if (env.Any(e => e.Contains('=', StringComparison.Ordinal)))
			throw new FormatException("sandbox.docker.env lists variable names only: a value written here would end up in the suite file.");
		return new DockerSpec(image, env, docker["network"].AsString("sandbox.docker.network"));
	}

	private static McpServerSpec ReadServer(string name, YamlMap map)
	{
		var type = map["type"].AsString($"{name}.type") ?? (map["command"] is null ? "http" : "stdio");
		if (type is not ("http" or "sse" or "stdio"))
			throw new FormatException($"MCP server '{name}' has type '{type}'; it must be http, sse or stdio.");
		var url = map["url"].AsString($"{name}.url");
		var command = map["command"].AsString($"{name}.command");
		if (type == "stdio" && command is null)
			throw new FormatException($"MCP server '{name}' is stdio and needs a command.");
		if (type != "stdio" && url is null)
			throw new FormatException($"MCP server '{name}' is {type} and needs a url.");
		return new McpServerSpec(
			name,
			type,
			url,
			command,
			map["args"].AsStringList($"{name}.args"),
			ReadStrings(map["headers"], $"{name}.headers"),
			ReadStrings(map["env"], $"{name}.env")
		);
	}

	private static Dictionary<string, string> ReadStrings(YamlNode? node, string what)
	{
		Dictionary<string, string> result = [];
		if (node.AsMap(what) is not { } map)
			return result;
		foreach (var (key, value) in map.Entries)
			result[key] = value.AsString($"{what}.{key}") ?? "";
		return result;
	}

	private static Scenario ReadScenario(YamlMap map)
	{
		var id = map["id"].AsString("a scenario's id") ?? throw new FormatException($"a scenario (line {map.Line}) needs an id.");
		var prompt = map["prompt"].AsString($"{id}.prompt");
		if (string.IsNullOrWhiteSpace(prompt))
			throw new FormatException($"scenario '{id}' needs a prompt.");
		var criteria = map["success_criteria"].AsString($"{id}.success_criteria");
		var rubric = map["rubric"].AsStringList($"{id}.rubric");
		if (string.IsNullOrWhiteSpace(criteria) && rubric.Count == 0)
			throw new FormatException($"scenario '{id}' needs success_criteria or a rubric.");
		if (rubric.Any(string.IsNullOrWhiteSpace))
			throw new FormatException($"scenario '{id}' has an empty rubric item.");

		var triggers = map["triggers"].AsString($"{id}.triggers");
		if (triggers is not null && string.IsNullOrWhiteSpace(triggers))
			throw new FormatException($"scenario '{id}' has an empty triggers.");
		List<Check> checks = [];
		foreach (var node in map["checks"].AsSeq($"{id}.checks")?.Items ?? [])
		{
			var check = node.AsMap($"{id}.checks item") ?? throw new FormatException($"{id}.checks has an empty item.");
			if (check.Entries.Count != 1)
				throw new FormatException(
					$"each check in {id} (line {check.Line}) is one key: called, not_called, activated, not_activated, outcome, max_turns, max_tokens or max_cost_usd."
				);
			var (kind, value) = check.Entries[0];
			checks.Add(kind switch
			{
				"called" => new CalledCheck(value.AsString($"{id}.called") ?? throw new FormatException($"{id}: called needs a tool.")),
				"not_called" => new NotCalledCheck(value.AsString($"{id}.not_called") ?? throw new FormatException($"{id}: not_called needs a tool.")),
				"activated" => new ActivatedCheck(value.AsString($"{id}.activated") ?? throw new FormatException($"{id}: activated needs a skill.")),
				"not_activated" =>
					new NotActivatedCheck(value.AsString($"{id}.not_activated") ?? throw new FormatException($"{id}: not_activated needs a skill.")),
				"outcome" => new OutcomeCheck(value.AsString($"{id}.outcome") ?? throw new FormatException($"{id}: outcome needs a command.")),
				"max_cost_usd" => new MaxCostCheck(value.AsDouble($"{id}.max_cost_usd") ?? throw new FormatException($"{id}: max_cost_usd needs a number.")),
				"max_tokens" => new MaxTokensCheck(value.AsInt($"{id}.max_tokens") ?? throw new FormatException($"{id}: max_tokens needs a number.")),
				"max_turns" => new MaxTurnsCheck(value.AsInt($"{id}.max_turns") ?? throw new FormatException($"{id}: max_turns needs a number.")),
				_ =>
					throw new FormatException(
						$"{id} (line {check.Line}): unknown check '{kind}'; use called, not_called, activated, not_activated, outcome, max_turns, max_tokens or max_cost_usd."
					),
			});
		}

		return new Scenario(
			id,
			prompt,
			criteria,
			checks,
			map["setup"].AsStringList($"{id}.setup"),
			map["teardown"].AsStringList($"{id}.teardown"),
			rubric,
			triggers
		);
	}
}
