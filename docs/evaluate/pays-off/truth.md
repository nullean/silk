# Truth: docs freshness

Axis 8 of 11, under [Does it pay off?](index.md).

silk tells you when a skill says something the documentation no longer says, and shows the sentence that proves it.

A skill is written once and the product moves on. An endpoint is renamed, a flag is removed, a limit changes. The agent that loads
the skill keeps following the old text. `silk freshness` finds those claims. It does not take the agent's word for them: every
verdict that matters comes with a quote, and silk looks for that quote itself.

```text
skill folder (SKILL.md, references/)
   |
   |-- cited pages ----------> plain HTTP, no model ----------------------+
   |                                                                      |
   `-- a copy, as plain files                                             |
          |                                                               |
          v                                                               v
   an agent with the docs source:                                   gone, moved,
   reads the skill, extracts claims,                                or unreachable
   searches and reads the documentation                                   |
          |                                                               |
          v                                                               |
   one finding per claim: current / stale / unverifiable + a quote        |
          |                                                               |
          v                                                               |
   silk looks for the quote in what the docs source returned              |
   found: the verdict stands. Not found: unverifiable.                    |
          |                                                               |
          `------------------------------+--------------------------------'
                                         v
        freshness.md, freshness.json, SARIF, annotations, a patch for git apply
```

## How it gets the facts

**From the skill.** silk copies the skill into a scratch folder as plain files, without its `tests/` folder (those are evals, not
content). The agent reads them as data. The skill is deliberately not given to the agent as an activated skill, so it checks the
text instead of being steered by it. The agent looks for claims that can go out of date: REST endpoints and their methods,
parameters and fields, CLI commands and flags, setting and feature names, version or tier availability, limits, and the order of
steps. Opinions and style advice are skipped. A skill with no product claims gives an empty report and a clean exit.

**From the documentation.** The agent is given one documentation source and uses its tools to search, read pages and look up REST
operations. Today a source is a **documentation MCP server**. The default is Elastic's public one,
`https://www.elastic.co/docs/_mcp/`, which needs no credentials; `--docs-url` points at another. The agent decides what to search; silk counts only what that source returned.

**From the pages the skill cites.** silk reads the URLs in `SKILL.md` and `references/*.md`, once each, and requests each with plain
HTTP. No model is involved, and only the URL is sent, never anything from the skill's content. The agent is also told which
elastic.co pages the skill cites, and reads them first, because they are what the skill was written from.

| Page answers | Verdict | Fails the run |
|---|---|---|
| 404 or 410 | stale | yes |
| a redirect to another address | moved | no, a warning |
| a timeout, a network error, a server error | unverifiable | no |
| 405 | fine: the page exists, it just does not serve GET | no |

A trailing slash, a fragment or a different host case is the same page, not a move. URLs with a placeholder such as `{id}` are
left out. `--check-links` chooses the hosts: `elastic` (the default), `all` or `none`.

## What counts as proof

A claim is `current` or `stale` only if the agent gives a **verbatim quote** and silk finds that quote in a result the documentation
source returned.

- The quote must come from the **documentation source** and from a call that did not fail. Results of the agent's other tools do
  not count. Otherwise the agent could "verify" a claim by quoting the skill it just read.
- The quote must be at least **12 characters**. A shorter one proves nothing.
- Comparison ignores whitespace and case, and decodes JSON escapes, typographic quotes and markdown marks, because the source
  returns `Lucene's` and the agent writes `Lucene’s`. The words themselves stay strict: a different number, name or sentence
  does not match.
- A verdict without a usable quote becomes **unverifiable**, with a note saying what the agent claimed and what silk could confirm.

## What you get

| Verdict | Meaning | Fails the run |
|---|---|---|
| `stale` | the documentation says something different, with a quote that proves it | yes |
| `moved` | a cited page now answers at another address | no |
| `current` | the documentation says the same, with a quote | no |
| `unverifiable` | no documentation found, or no quote silk could confirm | no |
| accepted | a stale finding a person looked at and kept (`--accepted`) | no |

Exit codes: 0 nothing stale, 1 a stale claim (or findings that could not be read), 3 the agent run or the documentation source
failed. With several skills the exit code is the worst of them.

Output goes to `.silk/freshness/<skill>/`: `freshness.md`, `freshness.json` and `transcript.json`. Several skills add `summary.md`
and `summary.json`. `--sarif <file>` writes SARIF 2.1.0 for code scanning and editors, with the file and line of every stale claim.
In GitHub Actions silk adds an `::error` annotation per stale claim and the step summary, with no flag.

**Suggested fixes.** For a stale claim whose fix it is sure of, the agent may propose the smallest edit. silk checks it before
believing it: the claim must be verified stale, the file a Markdown file inside the skill, the old text present exactly once. With
`--patch <file>` the edits that pass become a unified diff for `git apply`. silk never changes a skill itself.

## A real run

The repository ships a demo skill, `examples/freshness/skills/elasticsearch-index-basics`, whose claims are partly out of date **on
purpose**. This is `silk freshness` on it against Elastic's public documentation server (silk 0.7.0, Claude Code 2.1.351). Lines left
out are marked `…`; nothing else is edited.

```text
**3 stale**, 1 moved, 5 current, 1 unverifiable (10 claims checked).

## Stale (3)

- **Manage users with the security API under /_xpack/security, e.g. POST /_xpack/security/user/jane** (SKILL.md, Security)
  - The security API lives under /_security, not the old /_xpack/security prefix.
  - docs: "POST /_security/user/{username}" (https://www.elastic.co/docs/api/elasticsearch/operation/operation-security-put-user)
  - suggested edit to SKILL.md: `Manage users and roles with the security API under `/_xpack/security`, for example `POST /_xpack/security/user/jane`.` -> `Manage users and roles with the security API under `/_security`, for example `POST /_security/user/jane`.`
…
## Moved (1)

- **cites the source `https://www.elastic.co/guide/en/elasticsearch/reference/current/indices-create-index.html`** (references/queries.md)
  - the page has moved to https://www.elastic.co/docs/api/elasticsearch/operation/operation-indices-create.
  - note: checked by silk over HTTP, not by the agent.

## Unverifiable (1)

- **An index has 5 primary shards by default; set number_of_shards: 1 to avoid over-sharding** (SKILL.md, Create an index)
  - The create index API documents the default for settings.number_of_shards as 1, not 5.
  - note: the agent said 'stale' but its quote does not appear in any documentation result it received. a suggested edit was dropped: the claim is not verified stale.
```

Look at the last finding. The agent was right: the default is 1. But the quote it gave was not in any result the documentation server
returned, so silk would not call it stale, and dropped its suggested fix. That is the rule working as designed: a correct verdict
with no proof is shown as unverifiable, not believed. The run exited with code 1 because of the three stale claims, and `--patch`
wrote a diff of the two fixes that passed silk's checks.

## What it will not do

- It never trusts a verdict without a quote it has seen.
- It never edits a skill. The patch is for a person, or a pull request.
- It does not check claims that need a running product to answer.
- It does not compare against an older documentation version: the source serves the current one.
- It does not ask whether a cited page is still the best source. That is a judgement with no quote to check.

## Running it

```sh
silk freshness skills/kibana-cases skills/kibana-alerts \
  --parallel 4 --accepted known.json --sarif freshness.sarif --patch fixes.patch
```

`--context <file>` gives the agent facts you already know (`elastic es` is an alias of `elastic stack es`) and what not to report.
Unlike the skill, it is trusted, but it never replaces evidence: a verdict still needs a quote. Every option is in
[Commands](../../reference/commands.md#freshness). To run it in CI, see [In CI](../../workflow/ci.md#reports-for-ci-systems).

## Sources

Today the documentation source is one MCP server. The check is built around that server's answers, not around Elastic: the name
shown to the agent and the cited-page default are Elastic's, and `--docs-url` swaps the server. Other kinds of source, such as a
read-only JSON endpoint or an OpenAPI document looked up without a model, are on the [roadmap](../../reference/roadmap.md). They would
keep the same rule: a verdict needs a quote found in what the source returned.
