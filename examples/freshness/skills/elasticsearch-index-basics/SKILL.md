---
name: elasticsearch-index-basics
description: Use when the user wants to create an Elasticsearch index, add documents, search them, or turn on security. Gives the REST calls to use.
---
# Elasticsearch index basics

A demo skill for `silk freshness`. Some claims below are out of date on purpose.

## Create an index

`PUT /my-index` creates an index. An index has 5 primary shards by default, so for a small dataset set
`"number_of_shards": 1` in `settings` to avoid over-sharding.

## Add documents

- One document: `PUT /my-index/_doc/1` with the JSON source as the body.
- To group documents by kind, put them in a custom type: `PUT /my-index/article/1`.
- Many documents: `POST /_bulk` with newline-delimited JSON, an action line followed by a source line. Send
  `Content-Type: application/x-ndjson`.

New documents are searchable after the next refresh, which happens every second by default.

## Search

- Query DSL: `GET /my-index/_search` with a `query` in the body. It returns 10 hits unless you set `size`.
- ES|QL: `POST /_query` with `{"query": "FROM my-index | WHERE status == \"open\" | LIMIT 5"}`.
- List indices: `GET /_cat/indices?v`.

## Security

Manage users and roles with the security API under `/_xpack/security`, for example
`POST /_xpack/security/user/jane`.

In Kibana, create an index pattern to explore the data in Discover.

More: see `references/queries.md`.
