namespace Nullean.Silk.Running;

/// <summary>A command rewritten to run somewhere else, and how to stop it there.</summary>
/// <param name="FileName">The program to start on the host.</param>
/// <param name="Arguments">Its arguments.</param>
/// <param name="Environment">The host environment for it.</param>
/// <param name="CleanupFileName">A program that stops what <paramref name="FileName"/> started, run when the run times out or is cancelled; killing the host process alone does not stop a container.</param>
/// <param name="CleanupArguments">Its arguments.</param>
public sealed record SandboxedCommand(
	string FileName,
	IReadOnlyList<string> Arguments,
	IReadOnlyDictionary<string, string?> Environment,
	string CleanupFileName,
	IReadOnlyList<string> CleanupArguments
);

/// <summary>Runs an agent somewhere other than directly on the host.</summary>
public interface ISandbox
{
	/// <summary>Rewrites an agent command so it runs inside the sandbox.</summary>
	/// <param name="fileName">The agent executable, as it is called inside the sandbox.</param>
	/// <param name="arguments">Its arguments.</param>
	/// <param name="workingDirectory">The trial's workspace on the host.</param>
	/// <param name="environment">The environment the agent should get. A null value removes a variable.</param>
	SandboxedCommand Wrap(string fileName, IReadOnlyList<string> arguments, string workingDirectory, IReadOnlyDictionary<string, string?> environment);
}

/// <summary>
/// Runs the agent in a Docker container: <c>docker run --rm</c> with the workspace mounted at the same path (so the paths in the
/// prompt, the MCP config and the transcript stay true), the container's working directory set to it, and only the environment
/// variables the suite names passed through by name, so a value never appears in a process listing. The image must contain the agent
/// CLI and be able to log in (an API key variable passed through, for instance). Stdio MCP servers named by a host path do not exist
/// in the image: use http servers, or put the server in the image.
/// </summary>
/// <param name="image">The image to run.</param>
/// <param name="passEnvironment">The names of host environment variables to pass in, besides the trial's own.</param>
/// <param name="network">A Docker network mode (<c>none</c>, <c>bridge</c>, <c>host</c>), or null for Docker's default.</param>
/// <param name="docker">The docker executable. Tests point it at a fake.</param>
public sealed class DockerSandbox(string image, IReadOnlyList<string> passEnvironment, string? network = null, string docker = "docker") : ISandbox
{
	/// <inheritdoc />
	public SandboxedCommand Wrap(string fileName, IReadOnlyList<string> arguments, string workingDirectory, IReadOnlyDictionary<string, string?> environment)
	{
		var name = "silk-" + Guid.NewGuid().ToString("N")[..12];
		List<string> args = ["run", "--rm", "--init", "--name", name, "-v", $"{workingDirectory}:{workingDirectory}", "-w", workingDirectory];
		if (network is not null)
		{
			args.Add("--network");
			args.Add(network);
		}

		// -e NAME (no value) takes the value from the docker client's own environment, which is set below
		Dictionary<string, string?> hostEnvironment = [];
		foreach (var (key, value) in environment)
		{
			if (value is null)
				continue;
			args.Add("-e");
			args.Add(key);
			hostEnvironment[key] = value;
		}

		foreach (var key in passEnvironment)
		{
			if (hostEnvironment.ContainsKey(key))
				continue;
			args.Add("-e");
			args.Add(key);
		}

		args.Add(image);
		args.Add(fileName);
		args.AddRange(arguments);
		return new SandboxedCommand(docker, args, hostEnvironment, docker, ["kill", name]);
	}
}
