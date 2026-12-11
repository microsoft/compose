# Project Compose

> NOTE:
>
> This is a research project released to accompany the paper [`Compose: Orchestrating Coding Agents
> for Large-Scale Multi-Repository Code Migrations`](https://arxiv.org/abs/2612.06202). It is not
> actively maintained and has no Microsoft support. Maintainer responses, reviews, and acceptance
> are not guaranteed.

Project Compose is an agent-first command-line tool and GitHub Copilot plugin for AI-assisted code
migrations across large codebases and multiple repositories. It also provides an interactive canvas
for use with GitHub Copilot.

## Quick start

Install the .NET 10 SDK, CMake, and a C compiler. From the repository root, build Project Compose:

```bash
dotnet build
```

Run the CLI, or ask your agent to run it:

```bash
./bin/Debug/net10.0/compose --help
```

On Windows, use `bin/Debug/net10.0/compose.exe`.

The build does not put `compose` on PATH. If your agent asks for the CLI, give it the absolute
path. From the repository root, print the path with:

```bash
# macOS/Linux
echo "$PWD/bin/Debug/net10.0/compose"
```

```powershell
# Windows
(Resolve-Path .\bin\Debug\net10.0\compose.exe).Path
```

The examples below use `compose` from PATH. If you built from source, replace `compose` with the
quoted absolute path. In PowerShell, prefix the path with `&`, for example
`& "C:\path\to\compose.exe" install`.

## GitHub Copilot CLI plugin

The Project Compose [GitHub Copilot CLI](https://docs.github.com/en/copilot/how-tos/set-up/install-copilot-cli)
plugin includes the `compose-transform` agent for migrations and refactors, the `compose-review` agent
for existing changes, and an interactive canvas.

After `microsoft/compose` is published, register it as a Copilot plugin marketplace and
install Project Compose:

```bash
copilot plugin marketplace add "https://github.com/microsoft/compose"
copilot plugin install compose@compose
```

Build or install the CLI using the instructions below. The **compose-install** skill resolves an existing
executable from PATH or asks for its absolute path. It does not install or update software.
Installing the plugin does not configure your workspace.

Update the plugin after new Project Compose releases with `copilot plugin update --all`.

### Interactive canvas

On supported Copilot hosts, ask to open **Project Compose** to create transforms, review changes,
and monitor progress in the dashboard. The canvas opens before CLI setup and does not require
a .NET SDK. It resolves `compose` from PATH, or uses an absolute executable path supplied through
the optional `cliPath` input. If it cannot find or verify the CLI, the agent asks for its path.
For an open panel, the `set_cli_path` action selects and verifies the executable without opening
another panel. The CLI must match the canvas version exactly. There is no canvas installer,
package feed, download, or managed CLI cache. Copilot authentication for AI operations is separate.

The plugin agents use **compose-install** as their shared setup skill. They use the canvas's
verified executable path for CLI commands, without requiring it on PATH or opening a dashboard
for basic CLI reads. A verified CLI can support saved-state reads even if the dashboard backend
connection is blocked.

To open the dashboard in your browser:

```bash
compose dashboard start --browser
```

The transform picker lists missing workspaces and missing or unreadable saved state under
**Unavailable**, directly above **Incompatible**. Both groups use the same warning color.
These entries do not load transform pages. Saved data and execution status stay unchanged.
Restore the missing workspace or saved state, then reopen the picker to use the transform again.

## Configure a workspace

Use `compose install` to create the workspace settings file in your repository or working directory:

```bash
compose install
```

The generated `.compose.settings.json` is an empty object, so Project Compose uses built-in defaults.
Use this file to set the language model, default parallelism, transform run limits, and optional
Copilot execution settings. Set source filters in each transform contract.

By default, `compose install` detects the Git repository root and creates the file there. If no Git
repository is found, it uses the current working directory. Use `-i|--install` to select a directory:

```bash
compose install -i /path/to/directory
```

The command skips configuration files that already exist.

## Add Tree-sitter grammars

Project Compose includes parsers for C#, C, C++, Java, JavaScript, TypeScript, TSX, Python, Go, Rust,
JSON, XML, and YAML. The XML and YAML grammars are pinned and built locally; installed packages do not
download parser binaries at runtime. To add another language, create `.compose.parsers.json` in the
workspace root:

```json
{
  "languages": [
    {
      "name": "Example",
      "identifier": "example",
      "extensions": [".example"],
      "libraryPath": "./grammars/tree-sitter-example.dylib",
      "functionName": "tree_sitter_example"
    }
  ]
}
```

`libraryPath` can be absolute or relative to `.compose.parsers.json`. Use the platform's native
library extension (`.dll`, `.so`, or `.dylib`). Project Compose finds the nearest configuration
file above the source file. Native grammar libraries are executable code. Only load libraries that
you trust. Invalid configuration reports an error. If a valid grammar library cannot load,
Project Compose uses text parsing for that file.

## Data, privacy, and AI services

Project Compose does not collect or export usage or performance telemetry. No telemetry opt-out
environment variable is required. Transform progress, evidence, recovery records, and errors remain
in local storage. Old metric tables in existing databases are left untouched but are no longer read
or written.

Project Compose disables Copilot session telemetry and does not pass inherited OpenTelemetry
exporter settings to the runtime processes it starts. The pinned Copilot CLI has no client-wide
telemetry-disable switch. Copilot remains an external dependency, and AI requests still use the
GitHub Copilot service. This does not control service-side data handling.

AI operations use the GitHub Copilot SDK and CLI. They require Copilot authentication and access to
the selected model. Project Compose has no built-in embedding client or hard-coded internal
model-service URL.

## Build packages

Build the packages locally. Third-party dependencies restore from public NuGet.org. No private
package source or Microsoft sign-in is required. Set `PackageVersion` to the version to produce.

Build and pack the library and CLI metadata:

```bash
dotnet build Compose.slnx -c Release
dotnet pack src/nuget/Compose.Pack.csproj -c Release -p:PackageVersion=0.1.0
dotnet pack src/nuget/Compose.Cli.Pack.csproj -c Release -p:PackageVersion=0.1.0
```

Build and pack a self-contained CLI for each required runtime. For example, on Apple Silicon:

```bash
dotnet build src/nuget/Compose.Cli.rid.Pack.csproj -c Release -r osx-arm64
dotnet pack src/nuget/Compose.Cli.rid.Pack.csproj -c Release -r osx-arm64 --no-build -p:BuildProjectReferences=false -p:PackageVersion=0.1.0
```

Packages are written to `bin/nuget` as `Compose`, `Compose.Cli`, and
`Compose.Cli.<rid>`. The CLI metadata package supports `win-x64`, `win-arm64`, `linux-x64`,
`linux-arm64`, `osx-x64`, and `osx-arm64`. Keep the matching runtime packages with the metadata
package.

## Install locally built packages

### .NET tool

Keep the CLI metadata package and the matching runtime package in one directory. Install the selected
version as a global .NET tool:

```bash
dotnet tool install --global Compose.Cli --add-source "/absolute/package-directory" --version "<package-version>"
```

This adds the `compose` command globally. Run `compose --version` to check the installation.

To uninstall or update the global tool:

```bash
dotnet tool uninstall --global Compose.Cli
dotnet tool update --global Compose.Cli --add-source "/absolute/package-directory" --version "<package-version>"
```

### Portable package

Use a locally built `Compose.Cli.<rid>` package for your operating system and processor.
Extract its `.nupkg` manually. Run `compose` (`compose.exe` on Windows) from the extracted package
root. Keep the `tools` folder beside it. No .NET SDK or runtime installation is required.
On macOS/Linux, restore execute permissions if needed:

```bash
chmod +x ./compose
./compose --version
```

## Testing

### Run tests

From the repository root, use the built CLI to run all tests:

```bash
./bin/Debug/net10.0/compose test
```

Use `--filter` to run a test or scenario group by name. For example:

```bash
./bin/Debug/net10.0/compose test --filter TransformReviewScenarios
```

On Windows, use `bin/Debug/net10.0/compose.exe`.

### Dashboard tests

The dashboard tests also need Node.js 22 or later:

```bash
npm ci --prefix src/Compose.Cli/dashboard
npm run check --prefix src/Compose.Cli/dashboard
npm run check:canvas --prefix src/Compose.Cli/dashboard
npm run test:canvas --prefix src/Compose.Cli/dashboard
./bin/Debug/net10.0/compose test --filter DashboardScenarios
```

The dashboard uses the public npm registry at `https://registry.npmjs.org/`.

### Update expected scenario results

Update expected results only when the behavior change is intended. Use a filter to limit the
update, review the changed expected results, then rerun the tests without `--update`:

```bash
./bin/Debug/net10.0/compose test --filter <TEST_NAME> --update
./bin/Debug/net10.0/compose test --filter <TEST_NAME>
```

Without a filter, `--update` can change expected results across the test suite.

## Citation

If you use Project Compose in your research, please cite the
[paper](https://arxiv.org/abs/2612.06202):

```bibtex
@misc{deligiannis2026compose,
  title         = {Compose: Orchestrating Coding Agents for Large-Scale Multi-Repository Code Migrations},
  author        = {Deligiannis, Pantazis and Ghosh Peshawaria, Rahee and Martinez Sanchez, Gabriela and Hunt, Galen},
  year          = {2026},
  eprint        = {2612.06202},
  archivePrefix = {arXiv},
  primaryClass  = {cs.SE},
  doi           = {10.48550/arXiv.2612.06202},
  url           = {https://arxiv.org/abs/2612.06202}
}
```

## Contributing

See [CONTRIBUTING.md](CONTRIBUTING.md) for CLA information.

## Support

No official Microsoft support is provided for this research project. GitHub issues are a place
for community feedback, not a support service. Responses, fixes, and future releases are not
guaranteed.

## Code of conduct

Please follow the [Microsoft Open Source Code of Conduct](https://opensource.microsoft.com/codeofconduct/).
See the [Code of Conduct FAQ](https://opensource.microsoft.com/codeofconduct/faq/) for more information.

## License

Project Compose is licensed under the [MIT License](LICENSE).
Third-party components retain their own licenses. Preserve the bundled third-party notices
when redistributing packages.
