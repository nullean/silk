#!/bin/bash
# A tiny stdio MCP server for trying silk with no credentials: one tool, `shout`, which upper-cases its text.
# Newline-delimited JSON-RPC on stdin/stdout. Needs jq. Runs on macOS's bash 3.2.
while IFS= read -r line; do
  method=$(printf '%s' "$line" | jq -r '.method // empty')
  case "$method" in
    initialize)
      printf '%s' "$line" | jq -c '{jsonrpc:"2.0", id:.id, result:{protocolVersion:(.params.protocolVersion // "2025-06-18"), capabilities:{tools:{}}, serverInfo:{name:"echo", version:"0.1.0"}}}' ;;
    tools/list)
      printf '%s' "$line" | jq -c '{jsonrpc:"2.0", id:.id, result:{tools:[{name:"shout", description:"Upper-case the given text.", inputSchema:{type:"object", properties:{text:{type:"string"}}, required:["text"]}}]}}' ;;
    tools/call)
      printf '%s' "$line" | jq -c '{jsonrpc:"2.0", id:.id, result:{content:[{type:"text", text:((.params.arguments.text // "") | ascii_upcase)}]}}' ;;
    ping)
      printf '%s' "$line" | jq -c '{jsonrpc:"2.0", id:.id, result:{}}' ;;
    "") ;;
    notifications/*) ;;
    *)
      printf '%s' "$line" | jq -c 'select(.id != null) | {jsonrpc:"2.0", id:.id, error:{code:-32601, message:"method not found"}}' ;;
  esac
done
