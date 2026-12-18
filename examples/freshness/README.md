# Freshness example

`skills/elasticsearch-index-basics` is a small demo skill for [`silk freshness`](../../docs/evaluate/pays-off/truth.md). **Some of its
claims are out of date on purpose**, so there is something to find: the default number of primary shards, custom mapping types, the
`/_xpack/security` path, and "index pattern" in Kibana. One cited page has moved. The rest are current.

```sh
silk freshness examples/freshness/skills/elasticsearch-index-basics
```

It checks the skill against Elastic's public documentation MCP server (`https://www.elastic.co/docs/_mcp/`, no credentials, version 9
and later). One agent run, which spends real calls. Do not copy this skill's text as advice.
