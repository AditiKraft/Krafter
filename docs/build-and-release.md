# Build and release commands

## Application validation

Install the .NET 10 SDK and run the C# build from the repository root on Windows, macOS or Linux.

```bash
dotnet run --project build/_build.csproj -- --configuration Release
```

The default target is `Validate`: restore the selected solution, build it, then run the regression test project. The template repository selects `AditiKraft.Krafter.Dev.slnx` to build both source host compositions. A generated application selects its single `AditiKraft.Krafter.slnx`. `--target Validate` selects the same target explicitly. These commands do not publish images, push packages, invoke deployment webhooks, start Aspire, or run database migrations.

The application GitHub Actions workflow, `.github/workflows/validation.yml`, runs this target on pushes and pull requests with `contents: read`. It provisions a disposable PostgreSQL service with separate MFA/domain and OAuth test databases, supplying `KRAFTER_TEST_POSTGRES` and `KRAFTER_TEST_OAUTH_POSTGRES` so the relational tests run. The generated applications retain this validation workflow. No publishing credentials or application database is used. Local runs still report these cases skipped when the test connection variables are absent.

The shared server HTTP policy retries safe reads on transient failures. POST, PUT, PATCH, DELETE and CONNECT do not retry automatically, including credential exchanges and mutations whose responses may be lost after commit. HTTP 429 remains a per-client throttling response and does not open the shared dependency circuit. HTTP 408/5xx, transport errors and timeouts still contribute to that circuit. Google initiation and provider exchange retain their explicit no-resilience handlers.

## Template-repository releases

These targets live in `build/UpstreamRelease.cs`, which is excluded from generated applications along with its branch-selector helper/tests, `.github/workflows/main.yml` and the packaging project. `PackTemplate` and `ValidateTemplates` use `DefaultTemplateVersion` in `build/Build.cs` unless you pass `--template-version`. Keep `PackageVersion` in `AditiKraft.Krafter.Templates.csproj` in sync for standalone `dotnet pack` and the Windows helper `build\pack-and-install.cmd`. On a push to `main`, CI saves the tested package as the `validated-template` artifact. Publishing still requires an explicit version.

| Target | Work performed |
| --- | --- |
| `PackTemplate` | Validate both source compositions and the tests, then create the exact versioned package under `nupkg/`. |
| `ValidateTemplates` | Run `PackTemplate`, install that package into an isolated hive, generate both applications in a temporary directory, check the root instructions and excluded tools, and run each application's default build and tests. |
| `PublishTemplate` | Run `ValidateTemplates`, then push that exact versioned artifact to NuGet.org. Requires `NuGetPAT`. |
| `BuildAndPublishDockerImage` | Run `Validate`, log into GHCR, and publish upstream Backend/UI images for the `main` or `dev` branch. Requires `PAT`; accepts `ContainerUser` and `ContainerNamespace`. |
| `PublishImageAndMakeCallToWebhook` | Publish the validated images, then invoke `DeploymentWebhookUrl`; a failed HTTP status fails the target. |

For example, validate a candidate template release locally:

```bash
dotnet run --project build/_build.csproj -- --target ValidateTemplates --configuration Release --template-version 1.2.3-preview.1
```

For pull requests, CI sets `KRAFTER_TEST_PASSKEYS=1` so `ValidateTemplates` also exercises each generated Release build in Chromium with and without MFA. To reproduce this on Linux, use the Python environment and disposable PostgreSQL service described in [validation.yml](../.github/workflows/validation.yml). Set `PGPASSWORD` for that service and `PGPORT` if its port differs from 5432. Each browser run creates a fresh database.

This packs and validates locally. Template publication is a separate explicit command:

```bash
# Supply NuGetPAT through the environment or CI secret store.
dotnet run --project build/_build.csproj -- --target PublishTemplate --configuration Release --template-version 1.2.3
```

The `Publish template release` workflow is manual (`workflow_dispatch`) and requires a version input. It retains the existing `main.yml` filename and NuGet trusted-publisher identity; `NUGET_USER` remains its GitHub Actions secret. Its disposable PostgreSQL service also enables the source and generated applications' relational tests. The publication target validates source and generated applications before pushing, and selects `AditiKraft.Krafter.Templates.<version>.nupkg` directly even if older packages exist in the output directory. Existing versions are immutable at NuGet.org; choose a new version for each release.

After a push to `main` passes validation, the upstream `Publish GHCR images` workflow publishes `ghcr.io/aditikraft/krafter.api:latest` and `ghcr.io/aditikraft/krafter.ui.web:latest` for Linux x64 and ARM64. It skips outdated commits. Only the upstream image job gets package write access. NuGet publication and the deployment webhook remain separate manual operations.

Both templates exclude the image publisher. Before publishing your own application images, set `ContainerNamespace` to the intended owner, keep the registry hostname only in `ContainerRegistry`, and use a repository such as `your-org/krafter.api`. Generated single-host applications publish only UI.Web.

The upstream image targets accept only the complete `main` or `dev` branch name (or the corresponding `refs/heads/` form). Feature branches such as `feature/main`, tags and detached HEAD cannot select the release image tags.

## Packaging regression

```bash
python3 tests/operations/verify-template-private-files.py
```

The fixture copies only packaging/build metadata, workflow definitions and the public icon, then creates harmless markers. It tests two successive packs into its own `nupkg/` folder, mixed-case package artifacts in every overlay source, private-file exclusions, retained public examples, and generated application automation from both package and source installations. It does not copy application configuration or private source data and never executes publishing targets.

Use `--revision <commit>` to inspect that revision's metadata. Revisions that predate `Directory.Build.props` receive an empty props file in the disposable fixture; the current build policy is not substituted. A historical run can report the exclusion and automation failures present in that revision.
