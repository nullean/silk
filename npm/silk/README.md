# @nullean/silk

silk evaluates MCP servers and agent skills. It drives real agent CLIs against scenarios and grades what they did. This
package installs the native `silk` binary. It needs no .NET runtime.

```sh
npx @nullean/silk version
npm install -g @nullean/silk   # then use `silk`
```

The package picks one binary through `optionalDependencies`, as esbuild and Biome do: `@nullean/silk-darwin-arm64`,
`@nullean/silk-linux-x64`, `@nullean/silk-linux-arm64`, `@nullean/silk-win32-x64` and `@nullean/silk-win32-arm64`. Linux
needs glibc. Documentation: https://silk.nullean.net
