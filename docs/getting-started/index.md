# Getting started

Install the tool, a native binary for your platform:

```sh
brew install nullean/tap/silk               # macOS (Apple silicon) and Linux
npm install -g @nullean/silk                # any OS, no .NET needed; once: npx @nullean/silk version
dotnet tool install -g Nullean.Silk.Cli     # any OS; once: dotnet dnx Nullean.Silk.Cli --yes -- version
silk version
```

Debian, Ubuntu, Fedora and RHEL packages and plain archives (with `SHA256SUMS`) are on the
[releases page](https://github.com/nullean/silk/releases/latest). The macOS binary is signed and notarized. winget is coming.

Or build it from source as below. To run the example you need the repository's `examples/hello` suite, the `claude` CLI, logged in, and, to build from source, the .NET 11 SDK
(`mise install` reads it from `global.json`). Nothing else: the
example runs silk's own demo MCP server, which has one tool, `shout`.

```sh
git clone git@github.com:nullean/silk.git && cd silk
mise install
dotnet run --project src/Nullean.Silk.Cli -- list examples/hello/hello.silk.yaml
dotnet run --project src/Nullean.Silk.Cli -- run  examples/hello/hello.silk.yaml     # or: mise run live
```

`list` shows the scenarios and runs no agent. `run` spends real agent and judge calls: two scenarios, one that should use the
tool and one that should not.

## What a run leaves behind

`run` writes a folder (`.silk/runs/<timestamp>` unless you pass `--output`):

| File | What it is |
|---|---|
| `report.md` | The verdict per scenario: each check, each rubric criterion, the evidence quoted. |
| `results.json` | The same, for tools. `silk compare` reads it. |
| `<scenario>.transcript.jsonl` | The normalized transcript: every message and tool call with its input and result. |
| `<scenario>.trial.json` | One trial's facts: usage, outcome-check results, activated skills. |

`silk grade <suite> <run>` grades a saved run again with the suite's current rubric and checks, without running an agent. Change
a criterion, regrade, and see the effect for free.

## Your own suite

Copy `examples/hello/hello.silk.yaml`, point `environment.mcp` at your server and write scenarios. The
[suite file](../reference/suite-file.md) page lists every key.

:::{note}
silk is pre-release.
:::
