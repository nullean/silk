using System.Diagnostics;

namespace Nullean.Silk.Running;

/// <summary>What a finished process left behind.</summary>
/// <param name="ExitCode">The exit code, or -1 when the process was killed on timeout.</param>
/// <param name="StdOut">Everything written to standard output.</param>
/// <param name="StdErr">Everything written to standard error.</param>
/// <param name="TimedOut">True when the process was killed because it ran too long.</param>
public sealed record ProcessResult(int ExitCode, string StdOut, string StdErr, bool TimedOut);

/// <summary>Starts a process, closes its stdin so nothing waits for input, and kills the whole process tree on timeout.</summary>
public static class ProcessRunner
{
	/// <summary>Runs a process to completion.</summary>
	/// <param name="fileName">The executable, found on PATH when not a path.</param>
	/// <param name="arguments">The arguments, passed without any shell.</param>
	/// <param name="workingDirectory">The working directory, or null for the current one.</param>
	/// <param name="environment">Environment changes: a value sets a variable, null removes it.</param>
	/// <param name="timeout">How long the process may run.</param>
	/// <param name="cancellationToken">Cancels the run and kills the process.</param>
	/// <param name="sandbox">Runs the command inside this sandbox instead of directly; null runs it on the host.</param>
	/// <exception cref="InvalidOperationException">The executable could not be started.</exception>
	public static async Task<ProcessResult> RunAsync(
		string fileName,
		IEnumerable<string> arguments,
		string? workingDirectory,
		IReadOnlyDictionary<string, string?>? environment,
		TimeSpan timeout,
		CancellationToken cancellationToken,
		ISandbox? sandbox = null
	)
	{
		SandboxedCommand? sandboxed = null;
		if (sandbox is not null)
		{
			sandboxed = sandbox.Wrap(
				fileName,
				[.. arguments],
				workingDirectory ?? Directory.GetCurrentDirectory(),
				environment ?? new Dictionary<string, string?>()
			);
			fileName = sandboxed.FileName;
			arguments = sandboxed.Arguments;
			environment = sandboxed.Environment;
		}

		var info = new ProcessStartInfo(fileName)
		{
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			RedirectStandardInput = true,
			UseShellExecute = false,
		};
		if (workingDirectory is not null)
			info.WorkingDirectory = workingDirectory;
		foreach (var argument in arguments)
			info.ArgumentList.Add(argument);
		foreach (var (key, value) in environment ?? new Dictionary<string, string?>())
		{
			if (value is null)
				info.Environment.Remove(key);
			else
				info.Environment[key] = value;
		}

		Process process;
		try
		{
			process = Process.Start(info) ?? throw new InvalidOperationException($"could not start '{fileName}'.");
		}
		catch (System.ComponentModel.Win32Exception e)
		{
			throw new InvalidOperationException($"could not start '{fileName}' - is it on PATH? ({e.Message})", e);
		}

		using (process)
		{
			process.StandardInput.Close();
			var stdout = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
			var stderr = process.StandardError.ReadToEndAsync(CancellationToken.None);
			using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
			timeoutSource.CancelAfter(timeout);
			var timedOut = false;
			try
			{
				await process.WaitForExitAsync(timeoutSource.Token).ConfigureAwait(false);
			}
			catch (OperationCanceledException)
			{
				try
				{
					process.Kill(entireProcessTree: true);
				}
				catch (InvalidOperationException)
				{
					// it exited between the timeout and the kill
				}

				if (sandboxed is not null)
					await StopSandboxedAsync(sandboxed).ConfigureAwait(false);
				cancellationToken.ThrowIfCancellationRequested();
				timedOut = true;
			}

			return new ProcessResult(timedOut ? -1 : process.ExitCode, await stdout.ConfigureAwait(false), await stderr.ConfigureAwait(false), timedOut);
		}
	}

	/// <summary>Stops what a killed <c>docker run</c> client left running. Best effort: a failure here must not hide the timeout.</summary>
	private static async Task StopSandboxedAsync(SandboxedCommand command)
	{
		try
		{
			await RunAsync(command.CleanupFileName, command.CleanupArguments, null, null, TimeSpan.FromSeconds(30), CancellationToken.None).ConfigureAwait(
				false
			);
		}
		catch (InvalidOperationException)
		{
			// docker is gone or the container already exited
		}
	}
}
