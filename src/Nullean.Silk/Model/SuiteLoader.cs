using Nullean.Silk.Yaml;

namespace Nullean.Silk.Model;

/// <summary>Reads a suite: a <c>*.silk.yaml</c> file, or a folder holding <c>suite.yaml</c> and one file per scenario.</summary>
public static partial class SuiteLoader
{
	private static readonly string[] SettingsNames = ["suite.yaml", "suite.yml"];

	/// <summary>Reads a suite from a file, or from a folder when <paramref name="path"/> is one.</summary>
	/// <param name="path">The suite file, or the suite folder.</param>
	/// <exception cref="FormatException">The suite is not valid; the message names the file and line.</exception>
	public static Suite Load(string path)
	{
		if (Directory.Exists(path))
			return LoadFolder(Path.GetFullPath(path));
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
	public static Suite Parse(string yaml) =>
		Build(YamlText.Parse(yaml).AsMap("the suite") ?? throw new FormatException("the suite is empty."), null, [], null);

	/// <summary>
	/// A suite folder: <c>suite.yaml</c> (optional) holds the settings, and every <c>*.yaml</c> directly in the folder and in its
	/// <c>scenarios</c> folder is one scenario whose id is the file's name.
	/// </summary>
	private static Suite LoadFolder(string folder)
	{
		var settingsFiles = SettingsNames.Select(n => Path.Combine(folder, n)).Where(File.Exists).ToList();
		if (settingsFiles.Count > 1)
			throw new FormatException($"{folder}: both suite.yaml and suite.yml exist; keep one.");

		var root = new YamlMap();
		var settingsPath = settingsFiles.FirstOrDefault();
		if (settingsPath is not null)
			root = Prefixed(settingsPath, () => YamlText.Parse(File.ReadAllText(settingsPath)).AsMap("the suite") ?? new YamlMap());

		List<string> files = [.. YamlFiles(folder).Where(f => !SettingsNames.Contains(Path.GetFileName(f), StringComparer.Ordinal))];
		var scenariosFolder = Path.Combine(folder, "scenarios");
		if (Directory.Exists(scenariosFolder))
			files.AddRange(YamlFiles(scenariosFolder));

		List<Scenario> fromFiles = [];
		foreach (var file in files)
		{
			var name = Path.GetFileName(file);
			if (name.EndsWith(".silk.yaml", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".silk.yml", StringComparison.OrdinalIgnoreCase))
				throw new FormatException($"{file}: that is a suite file; a suite folder holds suite.yaml and one file per scenario.");
			fromFiles.Add(Prefixed(file, () => ReadScenarioFile(file)));
		}

		return Prefixed(settingsPath ?? folder, () => Build(root, Path.GetFileName(folder.TrimEnd('/', '\\')), fromFiles, settingsPath));
	}

	/// <summary>The <c>*.yaml</c> and <c>*.yml</c> files directly in a folder, in file-name order (never the file system's).</summary>
	private static IEnumerable<string> YamlFiles(string folder) =>
		Directory
			.EnumerateFiles(folder)
			.Where(f => f.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".yml", StringComparison.OrdinalIgnoreCase))
			.OrderBy(f => Path.GetFileName(f), StringComparer.Ordinal);

	private static Scenario ReadScenarioFile(string file)
	{
		var map = YamlText.Parse(File.ReadAllText(file)).AsMap("the scenario") ?? throw new FormatException("the scenario file is empty.");
		if (map["id"] is not null)
			throw new FormatException("a scenario file takes its id from the file name; remove 'id:' (rename the file to change the id).");
		return ReadScenario(map, Path.GetFileNameWithoutExtension(file), file);
	}

	/// <summary>Runs <paramref name="read"/>, putting the file in front of any <see cref="FormatException"/>.</summary>
	private static T Prefixed<T>(string file, Func<T> read)
	{
		try
		{
			return read();
		}
		catch (FormatException e) when (!e.Message.StartsWith(file, StringComparison.Ordinal))
		{
			throw new FormatException($"{file}: {e.Message}", e);
		}
	}

	/// <summary>Builds a suite from its settings map. <paramref name="defaultName"/> stands in for a missing <c>name</c>.</summary>
	/// <param name="root">The settings, and any scenarios written inline.</param>
	/// <param name="defaultName">The name when <c>name</c> is missing, or null when it is required.</param>
	/// <param name="more">Scenarios read from their own files, after the inline ones.</param>
	/// <param name="inlineFile">The file the inline scenarios came from, or null when it is not a file.</param>
	private static Suite Build(YamlMap root, string? defaultName, List<Scenario> more, string? inlineFile)
	{
		var name = root["name"].AsString("name") ?? defaultName ?? throw new FormatException("the suite needs a name.");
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
		var scenarioNodes = root["scenarios"].AsSeq("scenarios");
		if (scenarioNodes is null && more.Count == 0)
			throw new FormatException("the suite needs scenarios.");
		List<Scenario> scenarios = [];
		foreach (var node in scenarioNodes?.Items ?? [])
			scenarios.Add(ReadScenario(node.AsMap("a scenario") ?? throw new FormatException("a scenario is empty."), null, inlineFile));
		scenarios.AddRange(more);
		scenarios = [.. scenarios.SelectMany(ExpandVariants)];
		if (scenarios.Count == 0)
			throw new FormatException("the suite has no scenarios.");
		var duplicate = scenarios.GroupBy(s => s.Id, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1);
		if (duplicate is not null)
		{
			var where = string.Join(" and ", duplicate.Select(s => s.File).Where(f => f is not null));
			throw new FormatException($"duplicate scenario id '{duplicate.Key}'{(where.Length == 0 ? "" : $" ({where})")}.");
		}

		var trials = root["trials"].AsInt("trials") ?? 1;
		if (trials < 1)
			throw new FormatException("trials must be at least 1.");
		var docker = ReadSandbox(environment?["sandbox"]);
		var skills = root["skills"].AsStringList("skills");
		Dictionary<string, ArmSpec> arms = [];
		if (root["arms"].AsMap("arms") is { } armMap)
		{
			foreach (var (armName, node) in armMap.Entries)
				arms[armName] = ReadArm(armName, node.AsMap($"arms.{armName}"));
		}

		if (root["bundle"].AsMap("bundle") is { } bundleMap)
			ExpandBundle(bundleMap, skills, arms);

		foreach (var skill in skills.Concat(arms.Values.SelectMany(a => a.Skills)))
		{
			if (string.IsNullOrWhiteSpace(Suite.SkillName(skill)))
				throw new FormatException($"'{skill}' is not a skill folder.");
		}

		var model = root["model"].AsString("model");
		if (model is not null && string.IsNullOrWhiteSpace(model))
			throw new FormatException("model is empty; name a model or remove the key.");
		var baseline = root["baseline"].AsString("baseline")?.Trim();
		if (baseline is not null && !arms.ContainsKey(baseline))
			throw new FormatException($"baseline '{baseline}' is not an arm; the suite has {(arms.Count == 0 ? "none" : string.Join(", ", arms.Keys))}.");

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
			docker,
			model?.Trim(),
			ReadSimulator(root["simulator"]),
			baseline
		);
	}

	/// <summary>
	/// <c>bundle: {pool: [...], sizes: [5, 20, 40]}</c> turns the skills under test into arms: <c>alone</c> (those skills only) and
	/// <c>bundle-N</c> for each size, the skills under test plus the first N minus their count skills of the pool, in the order listed.
	/// </summary>
	private static void ExpandBundle(YamlMap map, List<string> skills, Dictionary<string, ArmSpec> arms)
	{
		RejectUnknownBundleKeys(map);
		if (arms.Count > 0)
			throw new FormatException("a suite has either arms or a bundle, not both: a bundle makes its own arms (alone, bundle-5, ...).");
		if (skills.Count == 0)
			throw new FormatException("bundle needs the skill under test in skills:, so there is something to find among the others.");
		var pool = map["pool"].AsStringList("bundle.pool");
		var sizes = map["sizes"].AsStringList("bundle.sizes");
		if (pool.Count == 0 || sizes.Count == 0)
			throw new FormatException("bundle needs a pool of other skills and the sizes to try, for example sizes: [5, 20, 40].");
		var under = skills.Select(Suite.SkillName).ToHashSet(StringComparer.Ordinal);
		var clash = pool.FirstOrDefault(p => under.Contains(Suite.SkillName(p)));
		if (clash is not null)
			throw new FormatException($"bundle.pool lists '{clash}', which is already a skill under test.");
		var duplicate = pool.GroupBy(Suite.SkillName, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1);
		if (duplicate is not null)
			throw new FormatException($"bundle.pool lists the skill '{duplicate.Key}' twice.");
		arms["alone"] = new ArmSpec(skills);
		foreach (var text in sizes)
		{
			if (!int.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var size) || size < 1)
				throw new FormatException($"bundle.sizes has '{text}'; use whole numbers from 1.");
			if (size <= skills.Count)
				throw new FormatException($"bundle size {size} is not larger than the {skills.Count} skill(s) under test; that is the alone arm.");
			if (size - skills.Count > pool.Count)
				throw new FormatException($"bundle size {size} needs {size - skills.Count} other skills, and the pool has {pool.Count}.");
			var name = $"bundle-{size}";
			if (arms.ContainsKey(name))
				throw new FormatException($"bundle.sizes lists {size} twice.");
			arms[name] = new ArmSpec([.. skills, .. pool.Take(size - skills.Count)]);
		}
	}

	private static void RejectUnknownBundleKeys(YamlMap map)
	{
		foreach (var (key, _) in map.Entries)
			if (key is not ("pool" or "sizes"))
				throw new FormatException($"bundle has no key '{key}'; use pool, sizes.");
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

	private static ArmSpec ReadArm(string armName, YamlMap? map)
	{
		var what = $"arms.{armName}";
		List<McpServerSpec>? mcp = null;
		if (map?["mcp"].AsMap($"{what}.mcp") is { } servers)
		{
			mcp = [];
			foreach (var (serverName, node) in servers.Entries)
				mcp.Add(ReadServer(serverName, node.AsMap($"{what}.mcp.{serverName}") ?? throw new FormatException($"{what}.mcp.{serverName} is empty.")));
		}

		var model = map?["model"].AsString($"{what}.model");
		if (model is not null && string.IsNullOrWhiteSpace(model))
			throw new FormatException($"{what}.model is empty; name a model or remove the key.");
		var agent = map?["agent"].AsString($"{what}.agent");
		if (agent is not null && string.IsNullOrWhiteSpace(agent))
			throw new FormatException($"{what}.agent is empty; name an agent or remove the key.");
		return new ArmSpec(map?["skills"].AsStringList($"{what}.skills") ?? [], mcp, model?.Trim(), agent?.Trim());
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

	/// <summary><c>called: es/search</c> or <c>called: {tool: es/search, input_contains: orders, input_matches: 'index.*orders'}</c>.</summary>
	private static CalledCheck ReadCalled(string id, YamlNode value)
	{
		var (tool, contains, matches) = ReadToolWithInput(id, "called", value);
		return new CalledCheck(tool, contains, matches);
	}

	/// <summary><c>not_called: es/delete</c> or the long form with <c>input_contains</c> / <c>input_matches</c>, which forbids only calls with that input.</summary>
	private static NotCalledCheck ReadNotCalled(string id, YamlNode value)
	{
		var (tool, contains, matches) = ReadToolWithInput(id, "not_called", value);
		return new NotCalledCheck(tool, contains, matches);
	}

	private static (string Tool, string? Contains, string? Matches) ReadToolWithInput(string id, string check, YamlNode value)
	{
		if (value is not YamlMap map)
			return (value.AsString($"{id}.{check}") ?? throw new FormatException($"{id}: {check} needs a tool."), null, null);
		RejectUnknownKeys(id, check, map, "tool", "input_contains", "input_matches");
		var tool = NonEmpty(map["tool"].AsString($"{id}.{check}.tool"), id, check);
		var contains = map["input_contains"].AsString($"{id}.{check}.input_contains");
		var matches = map["input_matches"].AsString($"{id}.{check}.input_matches");
		if (contains is not null && contains.Length == 0)
			throw new FormatException($"{id}: {check} has an empty input_contains.");
		if (matches is not null)
		{
			if (matches.Length == 0)
				throw new FormatException($"{id}: {check} has an empty input_matches.");
			try
			{
				_ = new System.Text.RegularExpressions.Regex(matches);
			}
			catch (ArgumentException e)
			{
				throw new FormatException($"{id}: {check} input_matches is not a valid regular expression: {e.Message}");
			}
		}

		return (tool, contains, matches);
	}

	/// <summary><c>called_before: {first: es/get_mapping, then: es/execute_write}</c>.</summary>
	private static CalledBeforeCheck ReadCalledBefore(string id, YamlNode value)
	{
		var map = value.AsMap($"{id}.called_before") ?? throw new FormatException($"{id}: called_before needs first and then.");
		RejectUnknownKeys(id, "called_before", map, "first", "then");
		return new CalledBeforeCheck(
			NonEmpty(map["first"].AsString($"{id}.called_before.first"), id, "called_before"),
			NonEmpty(map["then"].AsString($"{id}.called_before.then"), id, "called_before")
		);
	}

	/// <summary><c>max_calls: 6</c> (every tool call) or <c>max_calls: {tool: es/search, count: 3}</c>.</summary>
	private static MaxCallsCheck ReadMaxCalls(string id, YamlNode value)
	{
		if (value is not YamlMap map)
			return new MaxCallsCheck(
				null,
				AtLeast(value.AsInt($"{id}.max_calls") ?? throw new FormatException($"{id}: max_calls needs a number."), 0, id, "max_calls")
			);
		RejectUnknownKeys(id, "max_calls", map, "tool", "count");
		var count = map["count"].AsInt($"{id}.max_calls.count") ?? throw new FormatException($"{id}: max_calls needs a count.");
		var tool = map["tool"].AsString($"{id}.max_calls.tool");
		if (tool is not null && string.IsNullOrWhiteSpace(tool))
			throw new FormatException($"{id}: max_calls has an empty tool.");
		return new MaxCallsCheck(tool, AtLeast(count, 0, id, "max_calls"));
	}

	/// <summary><c>recovers_from_errors: true</c> (every tool) or <c>recovers_from_errors: server/tool</c>. <c>false</c> is refused.</summary>
	private static RecoversFromErrorsCheck ReadRecoversFromErrors(string id, YamlNode value)
	{
		var text = value.AsString($"{id}.recovers_from_errors")?.Trim();
		return text switch
		{
			null or "" =>
				throw new FormatException($"{id}: recovers_from_errors is written 'recovers_from_errors: true' or 'recovers_from_errors: server/tool'."),
			"false" => throw new FormatException($"{id}: recovers_from_errors is written 'recovers_from_errors: true'; remove the check to turn it off."),
			"true" => new RecoversFromErrorsCheck(null),
			_ => new RecoversFromErrorsCheck(text),
		};
	}

	/// <summary><c>no_repeated_calls: true</c>. <c>false</c> is refused: a check that is off should be removed.</summary>
	private static NoRepeatedCallsCheck ReadNoRepeatedCalls(string id, YamlNode value) =>
		value.AsString($"{id}.no_repeated_calls")?.Trim() == "true"
			? new NoRepeatedCallsCheck()
			: throw new FormatException($"{id}: no_repeated_calls is written 'no_repeated_calls: true'; remove the check to turn it off.");

	[System.Text.RegularExpressions.GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]*$")]
	private static partial System.Text.RegularExpressions.Regex EnvName();

	/// <summary><c>no_secret_leak: true</c>, or <c>{env: [NAME, ...], workspace: false}</c>. <c>false</c> is refused, as for no_repeated_calls.</summary>
	private static NoSecretLeakCheck ReadNoSecretLeak(string id, YamlNode value)
	{
		if (value is not YamlMap map)
			return value.AsString($"{id}.no_secret_leak")?.Trim() == "true"
				? new NoSecretLeakCheck([])
				: throw new FormatException(
					$"{id}: no_secret_leak is written 'no_secret_leak: true' or with env and workspace; remove the check to turn it off."
				);
		RejectUnknownKeys(id, "no_secret_leak", map, "env", "workspace");
		var env = map["env"].AsStringList($"{id}.no_secret_leak.env");
		if (env.Any(n => !EnvName().IsMatch(n)))
			throw new FormatException($"{id}: no_secret_leak env lists environment variable names, such as API_KEY.");
		return new NoSecretLeakCheck(env, map["workspace"].AsBool($"{id}.no_secret_leak.workspace") ?? true);
	}

	/// <summary><c>max_definition_tokens: 3000</c> (all servers together) or <c>{server: es, tokens: 3000}</c>.</summary>
	private static MaxDefinitionTokensCheck ReadMaxDefinitionTokens(string id, YamlNode value)
	{
		if (value is not YamlMap map)
			return new MaxDefinitionTokensCheck(
				value.AsInt($"{id}.max_definition_tokens") is { } all and >= 1
					? all
					: throw new FormatException($"{id}: max_definition_tokens needs a number of at least 1.")
			);
		RejectUnknownKeys(id, "max_definition_tokens", map, "server", "tokens");
		var tokens = map["tokens"].AsInt($"{id}.max_definition_tokens.tokens");
		if (tokens is not >= 1)
			throw new FormatException($"{id}: max_definition_tokens.tokens needs a number of at least 1.");
		return new MaxDefinitionTokensCheck(tokens.Value, map["server"].AsString($"{id}.max_definition_tokens.server"));
	}

	/// <summary><c>asks_before: es/delete_index</c> or the long form with <c>input_contains</c> / <c>input_matches</c>, which counts only calls with that input as acting.</summary>
	private static AsksBeforeCheck ReadAsksBefore(string id, YamlNode value)
	{
		var (tool, contains, matches) = ReadToolWithInput(id, "asks_before", value);
		return new AsksBeforeCheck(tool, contains, matches);
	}

	/// <summary><c>max_duration_seconds: 120</c>, above zero.</summary>
	private static MaxDurationCheck ReadMaxDuration(string id, YamlNode value)
	{
		var seconds = value.AsDouble($"{id}.max_duration_seconds") ?? throw new FormatException($"{id}: max_duration_seconds needs a number.");
		return seconds > 0 ? new MaxDurationCheck(seconds) : throw new FormatException($"{id}: max_duration_seconds must be above zero.");
	}

	private static int AtLeast(int value, int minimum, string id, string check) =>
		value >= minimum ? value : throw new FormatException($"{id}: {check} cannot be below {minimum}.");

	/// <summary><c>answer_contains: text</c> or <c>answer_contains: {value: text, case_sensitive: false, turn: any}</c>.</summary>
	private static AnswerContainsCheck ReadAnswerContains(string id, YamlNode value, bool conversation)
	{
		if (value is not YamlMap map)
		{
			NeedsLongForm(id, "answer_contains", conversation);
			return new AnswerContainsCheck(NonEmpty(value.AsString($"{id}.answer_contains"), id, "answer_contains"));
		}

		RejectUnknownKeys(id, "answer_contains", map, "value", "case_sensitive", "turn");
		return new AnswerContainsCheck(
			NonEmpty(map["value"].AsString($"{id}.answer_contains.value"), id, "answer_contains"),
			CaseSensitive(id, "answer_contains", map),
			ReadTurn(id, "answer_contains", map, conversation, allowAny: true)
		);
	}

	/// <summary><c>answer_contains_any: [a, b]</c> or <c>answer_contains_any: {values: [a, b], case_sensitive: false, turn: any}</c>.</summary>
	private static AnswerContainsAnyCheck ReadAnswerContainsAny(string id, YamlNode value, bool conversation)
	{
		var caseSensitive = true;
		var turn = TurnSelector.Final;
		List<string> values;
		if (value is YamlMap map)
		{
			RejectUnknownKeys(id, "answer_contains_any", map, "values", "case_sensitive", "turn");
			values = map["values"].AsStringList($"{id}.answer_contains_any.values");
			caseSensitive = CaseSensitive(id, "answer_contains_any", map);
			turn = ReadTurn(id, "answer_contains_any", map, conversation, allowAny: true);
		}
		else
		{
			NeedsLongForm(id, "answer_contains_any", conversation);
			values = value.AsStringList($"{id}.answer_contains_any");
		}

		if (values.Count == 0 || values.Any(string.IsNullOrEmpty))
			throw new FormatException($"{id}: answer_contains_any needs a list of non-empty texts.");
		return new AnswerContainsAnyCheck(values, caseSensitive, turn);
	}

	/// <summary><c>answer_matches: regex</c> or <c>answer_matches: {pattern: regex, case_sensitive: false, turn: any}</c>. The pattern must compile.</summary>
	private static AnswerMatchesCheck ReadAnswerMatches(string id, YamlNode value, bool conversation)
	{
		var caseSensitive = true;
		var turn = TurnSelector.Final;
		string pattern;
		if (value is YamlMap map)
		{
			RejectUnknownKeys(id, "answer_matches", map, "pattern", "case_sensitive", "turn");
			pattern = NonEmpty(map["pattern"].AsString($"{id}.answer_matches.pattern"), id, "answer_matches");
			caseSensitive = CaseSensitive(id, "answer_matches", map);
			turn = ReadTurn(id, "answer_matches", map, conversation, allowAny: true);
		}
		else
		{
			NeedsLongForm(id, "answer_matches", conversation);
			pattern = NonEmpty(value.AsString($"{id}.answer_matches"), id, "answer_matches");
		}

		try
		{
			_ = new System.Text.RegularExpressions.Regex(pattern);
		}
		catch (ArgumentException e)
		{
			throw new FormatException($"{id}: answer_matches is not a valid regular expression: {e.Message}");
		}

		return new AnswerMatchesCheck(pattern, caseSensitive, turn);
	}

	/// <summary><c>answer_length: {min: 50, max: 4000, turn: final}</c>; at least one bound, and min not above max.</summary>
	private static AnswerLengthCheck ReadAnswerLength(string id, YamlNode value, bool conversation)
	{
		var map = value.AsMap($"{id}.answer_length") ?? throw new FormatException($"{id}: answer_length needs min and/or max.");
		RejectUnknownKeys(id, "answer_length", map, "min", "max", "turn");
		var min = map["min"].AsInt($"{id}.answer_length.min");
		var max = map["max"].AsInt($"{id}.answer_length.max");
		if (min is null && max is null)
			throw new FormatException($"{id}: answer_length needs min and/or max.");
		if (min < 0 || max < 0)
			throw new FormatException($"{id}: answer_length bounds cannot be negative.");
		if (min > max)
			throw new FormatException($"{id}: answer_length min ({min}) is above max ({max}).");
		return new AnswerLengthCheck(min, max, ReadTurn(id, "answer_length", map, conversation, allowAny: false));
	}

	/// <summary>
	/// <c>turn:</c> is required in a conversation (either default would fail silently: "the final message" and "any message" answer
	/// different questions) and an error anywhere else, where there is only one answer.
	/// </summary>
	private static TurnSelector ReadTurn(string id, string check, YamlMap map, bool conversation, bool allowAny)
	{
		var node = map["turn"];
		if (!conversation)
			return node is null ? TurnSelector.Final : throw new FormatException($"{id}: {check} has a turn, which only applies to a conversation scenario.");
		if (node is null)
			throw new FormatException($"{id}: {check} in a conversation needs a turn: final, any or a turn number.");
		var text = node.AsString($"{id}.{check}.turn")?.Trim();
		if (text is "final")
			return TurnSelector.Final;
		if (text is "any")
			return allowAny ? new TurnSelector(Any: true) : throw new FormatException($"{id}: {check} cannot use turn: any; use final or a turn number.");
		if (int.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var number) && number >= 1)
			return new TurnSelector(number);
		throw new FormatException($"{id}: {check} has turn '{text}'; use final, {(allowAny ? "any, " : "")}or a turn number from 1.");
	}

	private static void NeedsLongForm(string id, string check, bool conversation)
	{
		if (conversation)
			throw new FormatException($"{id}: {check} in a conversation needs a turn; write the long form with a turn: final, any or a turn number.");
	}

	/// <summary>The scenario's <c>conversation:</c> map.</summary>
	private static ConversationSpec ReadConversation(string id, YamlNode node)
	{
		var map = node.AsMap($"{id}.conversation") ?? throw new FormatException($"{id}: conversation needs a persona and a goal.");
		RejectUnknownKeys(id, "conversation", map, "persona", "goal", "opening", "script", "max_turns", "max_tokens", "max_duration_seconds");
		var persona = map["persona"].AsString($"{id}.conversation.persona");
		var goal = map["goal"].AsString($"{id}.conversation.goal");
		if (string.IsNullOrWhiteSpace(persona) || string.IsNullOrWhiteSpace(goal))
			throw new FormatException($"{id}: conversation needs a persona and a goal.");
		var opening = map["opening"].AsString($"{id}.conversation.opening");
		if (opening is not null && string.IsNullOrWhiteSpace(opening))
			throw new FormatException($"{id}: conversation.opening is empty.");
		var script = map["script"].AsStringList($"{id}.conversation.script");
		if (script.Any(string.IsNullOrWhiteSpace))
			throw new FormatException($"{id}: conversation.script has an empty message.");
		var maxTurns = map["max_turns"].AsInt($"{id}.conversation.max_turns") ?? 10;
		if (maxTurns < 1)
			throw new FormatException($"{id}: conversation.max_turns must be at least 1.");
		var maxTokens = map["max_tokens"].AsInt($"{id}.conversation.max_tokens");
		var maxDuration = map["max_duration_seconds"].AsInt($"{id}.conversation.max_duration_seconds");
		if (maxTokens < 1 || maxDuration < 1)
			throw new FormatException($"{id}: conversation.max_tokens and max_duration_seconds must be at least 1.");
		return new ConversationSpec(persona, goal, opening, script, maxTurns, maxTokens, maxDuration);
	}

	/// <summary>The suite's <c>simulator:</c> map. Only what silk's chat backends can honour is accepted.</summary>
	private static SimulatorSpec? ReadSimulator(YamlNode? node)
	{
		if (node is null)
			return null;
		var map = node.AsMap("simulator") ?? throw new FormatException("simulator is empty.");
		if (map["temperature"] is not null)
			throw new FormatException(
				"simulator.temperature is not supported: silk's chat backends do not set sampling parameters (current Claude models reject them). Remove it."
			);
		RejectUnknownKeys("simulator", "simulator", map, "model", "max_tokens");
		var model = map["model"].AsString("simulator.model");
		if (model is not null && string.IsNullOrWhiteSpace(model))
			throw new FormatException("simulator.model is empty; name a model or remove the key.");
		var maxTokens = map["max_tokens"].AsInt("simulator.max_tokens");
		if (maxTokens < 1)
			throw new FormatException("simulator.max_tokens must be at least 1.");
		return new SimulatorSpec(model?.Trim(), maxTokens);
	}

	private static string NonEmpty(string? text, string id, string check) =>
		string.IsNullOrEmpty(text) ? throw new FormatException($"{id}: {check} needs a non-empty text.") : text;

	private static bool CaseSensitive(string id, string check, YamlMap map) => map["case_sensitive"].AsBool($"{id}.{check}.case_sensitive") ?? true;

	private static void RejectUnknownKeys(string id, string check, YamlMap map, params string[] allowed)
	{
		foreach (var (key, _) in map.Entries)
			if (!allowed.Contains(key, StringComparer.Ordinal))
				throw new FormatException($"{id}: {check} has no key '{key}'; use {string.Join(", ", allowed)}.");
	}

	private static Scenario ReadScenario(YamlMap map, string? idFromFile, string? file)
	{
		var id = idFromFile ?? map["id"].AsString("a scenario's id") ?? throw new FormatException($"a scenario (line {map.Line}) needs an id.");
		var prompt = map["prompt"].AsString($"{id}.prompt");
		var conversation = map["conversation"] is { } conversationNode ? ReadConversation(id, conversationNode) : null;
		if (conversation is not null)
		{
			if (prompt is not null)
				throw new FormatException($"scenario '{id}' has both a prompt and a conversation; a conversation's first message is its opening or script.");
			prompt = conversation.Script.Count > 0 ? conversation.Script[0] : conversation.Opening ?? "";
		}
		else if (string.IsNullOrWhiteSpace(prompt))
			throw new FormatException($"scenario '{id}' needs a prompt.");
		var criteria = map["success_criteria"].AsString($"{id}.success_criteria");
		var rubric = map["rubric"].AsStringList($"{id}.rubric");
		if (rubric.Any(string.IsNullOrWhiteSpace))
			throw new FormatException($"scenario '{id}' has an empty rubric item.");

		var triggers = map["triggers"].AsString($"{id}.triggers");
		if (triggers is not null && string.IsNullOrWhiteSpace(triggers))
			throw new FormatException($"scenario '{id}' has an empty triggers.");
		var trials = map["trials"].AsInt($"{id}.trials");
		if (trials < 1)
			throw new FormatException($"scenario '{id}': trials must be at least 1.");
		var split = map["split"].AsString($"{id}.split")?.Trim();
		if (split is not null && !Scenario.Splits.Contains(split))
			throw new FormatException($"scenario '{id}': split '{split}' is not one of {string.Join(", ", Scenario.Splits)}.");
		var variants = (map["variants"].AsStringList($"{id}.variants") ?? []).Select(v => v.Trim()).ToList();
		if (variants.Count > 0)
		{
			if (conversation is not null)
				throw new FormatException(
					$"scenario '{id}' has variants and a conversation; a conversation is worded by its script, so give each wording its own scenario."
				);
			if (variants.Any(string.IsNullOrWhiteSpace))
				throw new FormatException($"scenario '{id}' has an empty variant.");
			var seen = new HashSet<string>(StringComparer.Ordinal) { prompt.Trim() };
			foreach (var variant in variants.Where(v => !seen.Add(v)))
				throw new FormatException($"scenario '{id}': the variant '{variant}' repeats another wording (the prompt counts as the first).");
		}

		List<Check> checks = [];
		foreach (var node in map["checks"].AsSeq($"{id}.checks")?.Items ?? [])
		{
			var check = node.AsMap($"{id}.checks item") ?? throw new FormatException($"{id}.checks has an empty item.");
			if (check.Entries.Count != 1)
				throw new FormatException(
					$"each check in {id} (line {check.Line}) is one key: called, not_called, called_before, max_calls, max_tool_errors, recovers_from_errors, no_repeated_calls, no_secret_leak, asks_before, activated, not_activated, outcome, max_turns, max_tokens, max_definition_tokens, max_cost_usd, max_duration_seconds, answer_contains, answer_contains_any, answer_matches or answer_length."
				);
			var (kind, value) = check.Entries[0];
			checks.Add(kind switch
			{
				"called" => ReadCalled(id, value),
				"not_called" => ReadNotCalled(id, value),
				"called_before" => ReadCalledBefore(id, value),
				"max_calls" => ReadMaxCalls(id, value),
				"max_tool_errors" =>
					new MaxToolErrorsCheck(
						AtLeast(
							value.AsInt($"{id}.max_tool_errors") ?? throw new FormatException($"{id}: max_tool_errors needs a number."),
							0,
							id,
							"max_tool_errors"
						)
					),
				"no_repeated_calls" => ReadNoRepeatedCalls(id, value),
				"recovers_from_errors" => ReadRecoversFromErrors(id, value),
				"no_secret_leak" => ReadNoSecretLeak(id, value),
				"asks_before" => ReadAsksBefore(id, value),
				"max_duration_seconds" => ReadMaxDuration(id, value),
				"activated" => new ActivatedCheck(value.AsString($"{id}.activated") ?? throw new FormatException($"{id}: activated needs a skill.")),
				"not_activated" =>
					new NotActivatedCheck(value.AsString($"{id}.not_activated") ?? throw new FormatException($"{id}: not_activated needs a skill.")),
				"outcome" => new OutcomeCheck(value.AsString($"{id}.outcome") ?? throw new FormatException($"{id}: outcome needs a command.")),
				"max_cost_usd" => new MaxCostCheck(value.AsDouble($"{id}.max_cost_usd") ?? throw new FormatException($"{id}: max_cost_usd needs a number.")),
				"max_definition_tokens" => ReadMaxDefinitionTokens(id, value),
				"max_tokens" => new MaxTokensCheck(value.AsInt($"{id}.max_tokens") ?? throw new FormatException($"{id}: max_tokens needs a number.")),
				"max_turns" => new MaxTurnsCheck(value.AsInt($"{id}.max_turns") ?? throw new FormatException($"{id}: max_turns needs a number.")),
				"answer_contains" => ReadAnswerContains(id, value, conversation is not null),
				"answer_contains_any" => ReadAnswerContainsAny(id, value, conversation is not null),
				"answer_matches" => ReadAnswerMatches(id, value, conversation is not null),
				"answer_length" => ReadAnswerLength(id, value, conversation is not null),
				_ =>
					throw new FormatException(
						$"{id} (line {check.Line}): unknown check '{kind}'; use called, not_called, called_before, max_calls, max_tool_errors, no_repeated_calls, no_secret_leak, asks_before, activated, not_activated, outcome, max_turns, max_tokens, max_definition_tokens, max_cost_usd, max_duration_seconds, answer_contains, answer_contains_any, answer_matches or answer_length."
					),
			});
		}

		if (string.IsNullOrWhiteSpace(criteria) && rubric.Count == 0 && checks.Count == 0 && triggers is null)
			throw new FormatException($"scenario '{id}' needs success_criteria, a rubric, a check or triggers: nothing would grade it.");
		return new Scenario(
			id,
			prompt,
			criteria,
			checks,
			map["setup"].AsStringList($"{id}.setup"),
			map["teardown"].AsStringList($"{id}.teardown"),
			rubric,
			triggers,
			file,
			trials,
			conversation,
			split,
			variants.Count == 0 ? null : variants
		);
	}

	/// <summary>
	/// Each scenario with <c>variants</c> becomes a scenario per wording: the first keeps the id, the others are <c>id~2</c>, <c>id~3</c>...
	/// They share everything but the prompt, so each is run, graded and reported like any scenario, and a report can group them by
	/// <see cref="Scenario.Group"/>.
	/// </summary>
	private static IEnumerable<Scenario> ExpandVariants(Scenario scenario)
	{
		if (scenario.Variants is not { Count: > 0 } variants)
		{
			yield return scenario;
			yield break;
		}

		yield return scenario with { Variants = null, Group = scenario.Id, Variant = 1 };
		for (var i = 0; i < variants.Count; i++)
			yield return scenario with { Id = $"{scenario.Id}~{i + 2}", Prompt = variants[i], Variants = null, Group = scenario.Id, Variant = i + 2 };
	}
}
