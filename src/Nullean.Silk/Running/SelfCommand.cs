namespace Nullean.Silk.Running;

/// <summary>
/// Lets a suite name silk itself as an MCP server's command (<c>command: silk, args: [demo-mcp]</c>), whatever way silk was started:
/// as the native <c>silk</c> executable it is that file; run with <c>dotnet run</c> or <c>dotnet silk.dll</c> it is the dotnet host
/// with silk's assembly as the first argument. Otherwise a <c>silk</c> on PATH would be needed, and there is none in a source checkout.
/// </summary>
public static class SelfCommand
{
	/// <summary>The word a suite writes for silk itself.</summary>
	public const string Name = "silk";

	/// <summary>Rewrites <paramref name="command"/> when it is <see cref="Name"/>; otherwise returns it unchanged.</summary>
	/// <param name="command">The suite's command.</param>
	/// <param name="args">The suite's arguments.</param>
	/// <param name="processPath">The running process's executable (<see cref="Environment.ProcessPath"/>).</param>
	/// <param name="entryAssembly">The path of silk's own assembly, or null/empty when it is a native executable.</param>
	public static (string Command, IReadOnlyList<string> Args) Resolve(string command, IReadOnlyList<string> args, string? processPath, string? entryAssembly)
	{
		if (command != Name || string.IsNullOrEmpty(processPath))
			return (command, args);
		var file = Path.GetFileNameWithoutExtension(processPath);
		if (string.Equals(file, "dotnet", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(entryAssembly))
			return (processPath, [entryAssembly, .. args]);
		return string.Equals(file, Name, StringComparison.OrdinalIgnoreCase) ? (processPath, args) : (command, args);
	}
}
