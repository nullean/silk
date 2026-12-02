using System.Text.RegularExpressions;

namespace Nullean.Silk.Running;

/// <summary>Resolves <c>env:NAME</c> references. A missing variable is an error naming the variable, never an empty string.</summary>
public static partial class EnvRefs
{
	[GeneratedRegex(@"(?<![A-Za-z0-9_])env:([A-Za-z_][A-Za-z0-9_]*)")]
	private static partial Regex Reference();

	/// <summary>Replaces every <c>env:NAME</c> in <paramref name="value"/> with the variable's value.</summary>
	/// <param name="value">Text that may hold references, such as <c>Bearer env:TOKEN</c>.</param>
	/// <param name="getEnvironmentVariable">Reads an environment variable.</param>
	/// <exception cref="InvalidOperationException">A referenced variable is not set.</exception>
	public static string Resolve(string value, Func<string, string?> getEnvironmentVariable) =>
		Reference().Replace(
			value,
			m => getEnvironmentVariable(m.Groups[1].Value) is { Length: > 0 } resolved
				? resolved
				: throw new InvalidOperationException($"environment variable {m.Groups[1].Value} is not set.")
		);
}
