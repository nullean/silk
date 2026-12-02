using Nullean.Argh;
using Nullean.Silk.Agents;
using Nullean.Silk.Agents.ClaudeCode;
using Nullean.Silk.Cli;

var app = new ArghApp();
app.Map<SilkCommands>();

return await app.RunAsync(args);

namespace Nullean.Silk.Cli
{
	/// <summary>
	/// silk: evaluate MCP servers and agent skills. Exit codes: 0 ok, 1 a scenario failed, 2 usage or an invalid suite,
	/// 3 an IO error or an agent run that itself failed.
	/// </summary>
	internal sealed class SilkCommands
	{
		/// <summary>Print the version of silk.</summary>
		public static int Version() => Version(Console.Out);

		internal static int Version(TextWriter output)
		{
			var version = typeof(SilkCommands)
				.Assembly
				.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
				.OfType<System.Reflection.AssemblyInformationalVersionAttribute>()
				.FirstOrDefault()?.InformationalVersion ?? "unknown";
			output.WriteLine($"{SilkInfo.CommandName} {version}");
			return 0;
		}

		/// <summary>List the scenarios in a suite.</summary>
		/// <param name="suite">The suite file, *.silk.yaml.</param>
		public static int List([Argument] string suite) => Cli().List(suite);

		/// <summary>
		/// Run a suite against a real agent CLI, grade each scenario with an LLM judge and the suite's deterministic checks, and
		/// write report.md and the raw transcripts. A violated check fails a scenario whatever the judge says. Spends real agent
		/// and judge calls.
		/// </summary>
		/// <param name="suite">The suite file, *.silk.yaml.</param>
		/// <param name="agent">The agent to run: claude or codex.</param>
		/// <param name="scenario">Run only this scenario id.</param>
		/// <param name="output">The folder for the report. Defaults to .silk/runs/{timestamp}.</param>
		public static async Task<int> Run([Argument] string suite, string agent = "claude", string? scenario = null, string? output = null) =>
			await Cli().RunAsync(suite, agent, scenario, output, CancellationToken.None).ConfigureAwait(false);

		private static SilkCli Cli() =>
			new(
				Console.Out,
				Console.Error,
				Directory.GetCurrentDirectory(),
				Environment.GetEnvironmentVariable,
				AgentRegistry.Create,
				() => new ClaudeCliJudge()
			);
	}
}
