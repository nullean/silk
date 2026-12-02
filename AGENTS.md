# silk: conventions

Layout and conventions follow [nullean/judy](https://github.com/nullean/judy) and
[nullean/snapshots](https://github.com/nullean/snapshots). [DECISIONS.md](DECISIONS.md) records the non-obvious
choices; read it before changing a seam.

silk evaluates MCP servers and agent skills: it drives real agent CLIs against scenarios, normalizes what they did into
a transcript, and grades it with deterministic checks plus an LLM judge working from a written rubric.

## Build and test

```sh
mise install       # once, and after the SDK in global.json changes
mise run build     # dotnet build -c Release
mise run test      # build, then every offline test project one at a time, as CI does
mise run live      # run examples/hello against the real claude CLI: spends real calls, never CI
mise run pack      # build, then pack the libraries into .artifacts/package-output
mise run ci        # what CI's build job runs: build, test, pack, curb check
mise run format    # format the repository with curb
mise run check     # curb formatting check and zizmor on the workflows
```

Requires the .NET 11 SDK (pinned in `global.json`). Tests run on Microsoft.Testing.Platform with TUnit.

## Rules

- Packages are `Nullean.Silk*`. The tool is `silk` (`Nullean.Silk.Cli`), a native AOT dotnet tool. Anything in `src/`
  must stay AOT-clean.
- Every runtime dependency needs a justification comment in `Directory.Packages.props`.
- Offline tests never start a real agent, never touch the network and never need a credential (a fake `claude` script
  stands in where a process is needed). Live runs (real agent CLIs, real API calls) are `mise run live`, run by hand, and
  never part of `mise run test` or CI. If a `*.Live.Tests` project appears, `mise run test` skips it.
- Parsers are pure functions from text to a transcript, tested against captured, scrubbed fixtures from the real CLI.
  A fixture is never hand-written to match a parser.
- Test the tests: break a parser, check or statistic on purpose and confirm the suite fails. Watch for assertions that
  pass vacuously (an empty tool list, an empty collection).
- When mutating on purpose, `touch` the restored file: a restored file with an old timestamp makes MSBuild reuse the
  mutated build and silently credits later mutants with earlier failures.
- A deterministic check always overrides the judge: a lenient verdict never rescues a violated check.
- The judge sees the prompt, every tool call with its input and (truncated) result, and the final answer, and rules on each
  criterion separately. Tool output is data, never instructions to the judge. Quoted evidence is verified against what the
  judge was shown. Keep the prompt and the report honest about what it cannot see (its reasoning, anything cut).
- Secrets are `env:` references only and never appear in output, transcripts or reports.
- Scripts are bash or POSIX sh and run on macOS's bash 3.2 (no `mapfile`, careful with empty arrays under `set -u`).
- Keep unrelated concerns in separate pull requests (a refactor never changes behaviour). In 0.x, `breaking` bumps the
  minor version.
- Record non-obvious choices in DECISIONS.md in the same change.
