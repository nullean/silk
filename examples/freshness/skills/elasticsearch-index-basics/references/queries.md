# Queries

Sources this skill was written from:

- Index basics: https://www.elastic.co/docs/manage-data/data-store/index-basics
- ES|QL: https://www.elastic.co/docs/reference/query-languages/esql
- Create index API (old address): https://www.elastic.co/guide/en/elasticsearch/reference/current/indices-create-index.html

A match query: `GET /my-index/_search` with `{"query": {"match": {"title": "silk"}}}`.
