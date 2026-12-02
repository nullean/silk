using Nullean.Argh;
using Nullean.Silk.Cli;

var app = new ArghApp();
app.Map<SilkCommands>();

return await app.RunAsync(args);

namespace Nullean.Silk.Cli
{
	/// <summary>
	/// silk: evaluate MCP servers and agent skills. Exit codes: 0 ok, 1 a gate was breached or a comparison regressed,
	/// 2 usage or an invalid file, 3 an IO error or a failed run.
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
	}
}
