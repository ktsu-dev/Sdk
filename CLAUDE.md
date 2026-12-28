# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Overview

This is an MSBuild SDK package (`ktsu.Sdk`) that provides standardized configuration, metadata management, and build workflows for .NET projects. The SDK automatically discovers solution structures, generates namespaces from directory paths, and manages project metadata through markdown files.

## Build Commands

### Building the Solution
```powershell
dotnet build --configuration Release --verbosity normal --no-incremental
```

### Testing
```powershell
dotnet test -m:1 --configuration Release --verbosity normal --no-build
```

### Packaging
```powershell
dotnet pack --configuration Release --output ./staging
```

### Publishing Applications
```powershell
dotnet publish <project>.csproj --no-build --configuration Release --framework net10.0 --output ./output/<project>
```

## Version Management

Version management for this repository is handled by standalone PowerShell scripts in `scripts/`, each
invoked directly from `.github/workflows/dotnet-sdk.yml`:

- **make-version.ps1**: Calculates semantic version from git history
- **make-license.ps1**: Generates LICENSE.md from template
- **make-changelog.ps1**: Generates CHANGELOG.md from git commits
- **commit-metadata.ps1**: Commits metadata changes with proper attribution

Version calculation rules:
- `[major]` tag in commit: major version increment (breaking changes)
- `[minor]` tag or source file changes: minor version increment
- `[patch]` tag or docs/metadata/CI-only changes: patch version increment
- `[pre]` tag or no qualifying commits: prerelease increment

With no marker present, `make-version.ps1` picks the increment from *which* files changed in the
commit range rather than from the content of the diff: any commit touching files outside the
markdown, text, solution, project, url, build, PowerShell and CI exclusion lists gives a minor bump,
any other qualifying commit gives a patch, and neither gives a prerelease bump.

The PSBuild PowerShell module that used to drive all of this has been removed. This repository uses
the standalone scripts above, and consuming repositories build with `ktsu.KtsuBuild.Tool`
(`ktsubuild`), which replaced the module.

## Project Structure

The SDK consists of multiple sub-SDKs:

- **Sdk/**: Core SDK with MSBuild props and targets (all project types)
  - `Sdk.props`: Hierarchical solution discovery, metadata file loading, namespace generation, package configuration
  - `Sdk.targets`: Project type detection, automatic references, package inclusion logic

- **Sdk.Tasks/**: Compiled MSBuild tasks used by `Sdk/Sdk.targets`, packed into `ktsu.Sdk` at
  `tasks/ktsu.Sdk.Tasks.dll`. Not a package of its own (`IsPackable=false`). Currently holds
  `KtsuSyncStyleConfigFiles`, which was previously an inline `RoslynCodeTaskFactory` fragment —
  recompiled by every MSBuild node of every consumer build, and impossible to unit test, debug or
  analyze. Two rules govern this project and both are easy to break by accident:
  - **`netstandard2.0` is mandatory.** A task assembly is loaded by whichever MSBuild is running:
    .NET Framework MSBuild inside Visual Studio, or .NET MSBuild under `dotnet build`.
    `netstandard2.0` is the only TFM both hosts load, so one DLL serves both. Retargeting to
    `net10.0` would make the task fail to load in Visual Studio.
  - **No runtime dependencies.** MSBuild does not resolve NuGet dependencies for task assemblies,
    so anything needed at run time must already be in the host. `Microsoft.Build.Utilities.Core` is
    referenced with `ExcludeAssets="runtime"` (compile against it, satisfied by the host's copy) and
    the task code stays on the BCL. An ordinary `PackageReference` here produces a task that throws
    `FileNotFoundException` in consumer builds.
  - **The MSBuild reference stays at its floor (17.3.2).** It is compile-time only, and a newer one
    lets the task use APIs that Visual Studio 2022 and older SDK bands lack, failing at run time.
    Dependabot ignores it and `MSBuildTaskFloorTests` fails if it moves (ktsu-dev/Sdk#125).

  The cross-process lock lives in `StyleConfigLock`, also free of MSBuild types and covered by
  `StyleConfigLockTests`. A lock recovered from a dead node (`AbandonedMutexException`) is owned by
  the recovering thread and must be released, or every other node waits out the 120 s timeout (#65).

  The pure logic lives in `StyleConfigContent` (no MSBuild types), which
  `test/Sdk.Examples.Tests/StyleConfigContentTests.cs` covers directly — 14 cases in ~30s, against
  the end-to-end parallel-sync test that was previously the only coverage. That test used to take
  ~15 minutes; almost all of it was the harness waiting out MSBuild node reuse rather than building,
  and with `MSBUILDDISABLENODEREUSE` set in `Cli.Run` it is ~25s. Covering the logic directly is
  still worth it, but the end-to-end tests are no longer expensive enough to avoid. The end-to-end
  tests still cover file-system and locking behaviour.

  `Sdk/Sdk.csproj` resolves the assembly via `GetTargetPath` on the referenced project rather than a
  guessed `bin` path, and errors (KTSU1002) if it is missing, because packing without it yields an
  SDK whose sync target fails at task resolution in every consumer build. The `tasks/` package path
  and the `$(MSBuildThisFileDirectory)../tasks/` lookup in `Sdk.targets` have to move together.

- **Sdk.ConsoleApp/**: Console application SDK
  - Sets `OutputType=Exe` and `TargetFramework=net10.0`

- **Sdk.App/**: GUI application SDK (ImGui/Windows apps)
  - Sets `OutputType=WinExe` on Windows, `Exe` on other platforms
  - Sets `TargetFramework=net10.0`
  - Configures runtime identifiers for cross-platform GUI support

- **Sdk.Tool/**: .NET tool SDK (`dotnet tool install`)
  - Sets `PackAsTool=true`, `OutputType=Exe`, `TargetFramework=net10.0`
  - Clears `RuntimeIdentifiers`: under `PackAsTool` the .NET 10 SDK turns each RID in the
    inherited desktop list into a separate RID-specific tool package, so one `dotnet pack`
    emits seven packages racing over a single intermediate output directory. Tools here are
    framework-dependent and RID-agnostic — consumers need the .NET 10 runtime.
  - Derives `ToolCommandName` from the lowercased solution name (stripping a trailing
    `.tool`/`.cli`), because the default would be `AssemblyName`, which the core SDK forces to
    the fully-qualified namespace (`ktsu.KtsuBuild.Tool`). Derived in `Sdk.props`, not
    `Sdk.targets`, so the value is set before Microsoft.NET.Sdk defaults it.
  - Disables package validation and `IncludeSource`, which are library-oriented
  - Sets `IsPublishable=true` **in `Sdk.props`**. `PackAsTool` builds the `tools/` payload from a
    publish, which is gated on `IsPublishable`; without it the package contains only
    `DotnetToolSettings.xml` and none of the assemblies it points at — it installs, then fails at
    run time. The core SDK's `Sdk.targets` flip (false in props, true for `OutputType=Exe` in
    targets) is too late, for the same import-ordering reason as `ToolCommandName`. Tool projects
    stay out of CI's RID zip publishing by project *selection* (KtsuBuild scans the csproj text),
    not by this property.
  - Errors (KTSU1001) if `TargetFrameworks` is set: a tool package cannot multi-target

- **Sdk.Web/**: ASP.NET Core web application SDK
  - `TargetFramework=net10.0`, `OutputType=Exe`, `IsWebProject=true`
  - The only SDK here whose outer SDK is not `Microsoft.NET.Sdk`. An `<Sdk Name="..." />`
    element extends the base rather than replacing it, so this SDK cannot supply the
    ASP.NET Core framework reference: the consumer uses `Microsoft.NET.Sdk.Web`, or adds
    `<FrameworkReference Include="Microsoft.AspNetCore.App" />` and writes its own usings.
  - Suppresses `CS1591` while leaving `GenerateDocumentationFile` on. The core SDK pairs
    documentation generation with `TreatWarningsAsErrors`, so the first undocumented public
    type fails the build. Correct for a library, whose public types are its product; wrong
    for a service, whose public types are payload shapes with no external consumer. The
    documentation file survives because OpenAPI generators read it.
  - Disables package validation, `ApiCompatValidateAssemblies` and `IncludeSource`, as
    Sdk.Tool does: the artifact is a container image or a published directory, not a package.
  - Leaves `RuntimeIdentifiers` as the core desktop list. Unlike packing (Sdk.Tool) or engine
    export (Sdk.Godot), publishing does not turn each entry into work, so the list is a set of
    permitted values and narrowing it would reject a legitimate `-r win-x64`.
  - Errors (KTSU1004) if `TargetFrameworks` is set: ASP.NET Core publishes no netstandard
    surface, and the failure without the guard is CS0234 inside generated global usings.
  - Errors (KTSU1005) when neither `UsingMicrosoftNETSdkWeb` nor a `Microsoft.AspNetCore.App`
    `FrameworkReference` is present. Hooked `BeforeTargets="CoreCompile"`, not `Build`: a
    target's `DependsOnTargets` are already satisfied when its `BeforeTargets` hooks run, so
    on a single-framework project a `Build` hook fires after the compile it means to pre-empt.
    KTSU1001 and KTSU1004 escape this because a set `TargetFrameworks` implies an outer build,
    which dispatches inner builds from `Build` itself.
  - KTSU1001, KTSU1004 and KTSU1005 are asserted by `test/Sdk.Examples.Tests/SdkGuardErrorTests.cs`.
    The KTSU1005 test also asserts that no compiler error appears, which is what fails if the
    hook is moved to `Build`.

- **Sdk.Windows/**, **Sdk.Linux/**, **Sdk.macOS/**: Desktop per-OS app SDKs
  - RID-based presets on the base `net10.0` runtime (no extra prerequisites)
  - Narrow `RuntimeIdentifiers` to the target OS and default `RuntimeIdentifier`
  - Windows uses `OutputType=WinExe`; Linux/macOS use `Exe`

- **Sdk.iOS/**, **Sdk.Android/**: Mobile app SDKs (TFM + workload based)
  - Set `TargetFramework=net10.0-ios` / `net10.0-android` plus `SupportedOSPlatformVersion`
  - Consuming projects require the `ios`/`android` workloads
    (`dotnet workload install android ios maui`); iOS additionally needs a macOS host
  - The SDK packages themselves carry no workload dependency and pack on any host

- **Sdk.Unity/**: Unity managed plug-in SDK
  - `TargetFramework=netstandard2.1`, `OutputType=Library`, cleared `RuntimeIdentifiers`
  - netstandard2.1 is not a stylistic choice. Unity's scripting runtime is Mono or IL2CPP,
    and both API Compatibility Levels it offers (".NET Standard 2.1", the default, and
    ".NET Framework") implement netstandard2.1 — a `netX.0` assembly does not import at all.
  - The packaged `.gitignore` negates two of its own generic rules for Unity, because both eat
    Unity *source*: `**/[Pp]ackages/*` (written for a NuGet restore folder; Unity's `Packages/`
    holds the manifest and lock file) and `*.meta` (written for the Visual Studio C++ artifact;
    Unity generates one `.meta` per asset carrying the GUID scenes and prefabs reference). Both
    negations are scoped to the asset tree so the artifacts they were written for stay ignored.
    Unity's generated caches (`Library/`, `Temp/`, `Logs/`) are deliberately *not* added: the
    names are only caches beside an `Assets/` folder, and `Library/` repo-wide would catch this
    repository's own `examples/demos/Library`. They belong in the Unity project's `.gitignore`.
  - A negation at the repository root does **not** reach `examples/`. `examples/.gitignore` is
    generated by `_KtsuSyncStyleConfigFiles` from whichever published ktsu.Sdk version
    `examples/global.json` pins, and for a given path the deeper file's matching rule wins - so a
    stale copy of `**/[Pp]ackages/*` there beats a negation at the root. The Unity demo carries
    its own `UnityProject/.gitignore` for that reason. A brand-new rule with no counterpart in the
    published copy, like Godot's `.godot/`, does reach `examples/` and needs no workaround. Never
    hand-edit `examples/.gitignore`: it is an output, and the next example build reverts it.
  - Errors (KTSU1003) when the resolved `TargetFramework` is not `.NETStandard` or
    `.NETFramework`. The guard is per inner build (`'$(TargetFramework)' != ''`), so a
    consumer is still free to multi-target `netstandard2.0;netstandard2.1`; without it the
    project builds clean and the failure only appears in the Unity console.

- **Sdk.Godot/**: Godot 4 game assembly SDK
  - `TargetFramework=net10.0`, `OutputType=Library`, `EnableDynamicLoading=true`,
    cleared `RuntimeIdentifiers`
  - Composes with `Godot.NET.Sdk` as the outer SDK (`<Project Sdk="Godot.NET.Sdk/4.x">`),
    which brings the GodotSharp bindings, the source generators, the `Debug;ExportDebug;
    ExportRelease` configurations and the `.godot/mono/temp` output layout, and which
    deliberately sets no `TargetFramework` of its own.
  - `EnableDynamicLoading` produces the runtimeconfig.json Godot needs to load the assembly
    into a collectible load context, which is what makes editor assembly reloading work.
    The Godot project template sets it per project; setting it here is the point of the SDK.
  - Two properties are put back **only under `'$(UsingGodotNETSdk)' == 'true'`**, because
    each is a contract with the engine rather than with .NET:
    - `AppendTargetFrameworkToOutputPath=false`. Godot.NET.Sdk sets this so the assembly
      lands in `.godot/mono/temp/bin/$(Configuration)/`; the core SDK's `Sdk.props` sets it
      back to `true`, which moves the output one directory deeper and leaves the editor
      reporting a missing assembly.
    - `AssemblyName=$(MSBuildProjectName)`. `project.godot` resolves the assembly by the
      name in `dotnet/project/assembly_name`, which Godot writes as the project name; the
      core SDK sets `AssemblyName` to the fully-qualified namespace. `PackageId`, `Title`
      and `Product` were already computed from the old value and keep it, which is correct:
      they are package identity, not the file name Godot loads.
  - Neither engine SDK needs its engine installed to build, so both demos are full build
    tests rather than property-evaluation-only ones. The demos under `examples/demos/{Unity,Godot}`
    carry the engine-side files as well (a Unity project with `Assets/Plugins` + a MonoBehaviour,
    an openable Godot project with `project.godot` and a scene), because what is worth showing
    about either SDK is a contract with the engine rather than a property value.
    `EngineDemoWorkflowTests` asserts the artifacts: that the assembly named in `project.godot`
    exists where Godot loads it from, and that the Unity plug-in reaches `Assets/Plugins`. The
    Godot demo's `AUTHORS.md` is load-bearing — without an authors namespace the core SDK's
    derived assembly name equals the project name and the assertion is vacuous.

## Key SDK Features

### Hierarchical Solution Discovery

The SDK searches up to 5 directory levels from the project directory to find solution files. This enables nested project structures without manual configuration.

When the directory found holds several solution files, `Sdk.props` takes the one named after the
directory, otherwise the ordinally first. `Directory.GetFiles` guarantees no order (NTFS lists
alphabetically, ext4 by hash), and `SolutionName` drives project-type detection, `ToolCommandName`
and package identity, so taking its first entry built the same commit differently on Linux and
Windows (#92). MSBuild property functions cannot sort, so the ordinal minimum is unrolled over the
first ten candidates. **KTSU1006** (warning, `Sdk.targets`) fires when the pick was not the
directory-named solution and `SolutionName` was not already set. `SolutionDiscoveryTests` covers it.

### Path-Based Namespace Generation

Namespaces are automatically generated from directory structure:
```
MySolution/src/Core/Utils/MyProject.csproj
→ ProjectNamespace: src.Core.Utils.MyProject
→ RootNamespace: {AuthorsNamespace}.src.Core.Utils.MyProject
```

The SDK intelligently handles cases where the directory name matches the project name to avoid duplication.

### Project Type Detection

The SDK automatically detects project types based on naming conventions:
- **Primary Project**: `{SolutionName}` or `{SolutionName}.Core`
- **Console Projects**: `{SolutionName}.CLI`, `{SolutionName}.Cli`, `{SolutionName}Cli`, `{SolutionName}CLI`, `{SolutionName}.ConsoleApp`, `{SolutionName}.Console`
- **GUI Projects**: `{SolutionName}.App`, `{SolutionName}App`, `{SolutionName}.WinApp`, `{SolutionName}WinApp`, `{SolutionName}.ImGuiApp`, `{SolutionName}ImGuiApp`
- **iOS Projects**: `{SolutionName}.iOS`, `{SolutionName}iOS`, `{SolutionName}.Ios`
- **Android Projects**: `{SolutionName}.Android`, `{SolutionName}Android`, `{SolutionName}.Droid`
- **Windows Projects**: `{SolutionName}.Windows`, `{SolutionName}Windows`, `{SolutionName}.Win`
- **Linux Projects**: `{SolutionName}.Linux`, `{SolutionName}Linux`
- **macOS Projects**: `{SolutionName}.macOS`, `{SolutionName}.MacOS`, `{SolutionName}.Mac`
- **Unity Projects**: `{SolutionName}.Unity`, `{SolutionName}Unity`
- **Godot Projects**: `{SolutionName}.Godot`, `{SolutionName}Godot`
- **Tool Projects**: `{SolutionName}.Tool`, `{SolutionName}Tool` — deliberately *not* `.CLI`, so no existing console project silently starts publishing itself as a tool package
- **Test Projects**: `{SolutionName}.Test`, `{SolutionName}.Tests`, `{SolutionName}Test`, `{SolutionName}Tests`

Properties set based on detection: `IsPrimaryProject`, `IsCliProject`, `IsAppProject`, `IsToolProject`, `IsIosProject`, `IsAndroidProject`, `IsWindowsProject`, `IsLinuxProject`, `IsMacProject`, `IsUnityProject`, `IsGodotProject`, `IsTestProject`

### Analyzer-Enforced Requirements

The SDK automatically includes the `ktsu.Sdk.Analyzers` package (with version synchronization via `{version}` placeholder) to enforce proper project configuration:

The reference is `Version="{version}"` with `IsImplicitlyDefined="true"`, the way the .NET SDK adds its own implicit packages, so Central Package Management needs no `PackageVersion` for it. It was `VersionOverride="{version}"`, which NuGet refuses with NU1013 in a repository that sets `CentralPackageVersionOverrideEnabled=false` (ktsu-dev/Sdk#105). `CentralPackageManagementTests` builds with that switch on and off.

- **KTSU0001 (Error)**: Projects must include required standard packages (Polyfill, System.Memory, System.Threading.Tasks.Extensions). Requirements vary based on project type and target framework. SourceLink is intentionally **not** required: the .NET 8+ SDK bundles SourceLink and enables it implicitly, and an explicit `Microsoft.SourceLink.*` `PackageReference` re-enables the noisy "Source control information is not available" warning for any build without a usable remote. Consumers should not reference SourceLink packages directly. Like KTSU0002 and KTSU0007, the diagnostic is anchored to a project-owned source file via the shared `ProjectSourceLocation` helper rather than to the compilation's first syntax tree. With Polyfill referenced, that first tree is a Polyfill source file marked as generated code, and a diagnostic located in generated code is discarded under `GeneratedCodeAnalysisFlags.None` — which silently dropped the `System.Memory` / `System.Threading.Tasks.Extensions` checks on exactly the target frameworks (netstandard2.0, .NET Framework) that require them. The Polyfill check itself was unaffected, and so was the existing test, because when Polyfill is missing the first tree is user code.
  - `ProjectSourceLocation`, which anchors KTSU0001 and KTSU0002, also skips generated files the project owns, such as a resx designer at `Properties/Resources.Designer.cs`. MSBuild lists subfolder files first, so the designer used to be picked and both diagnostics were silently dropped (ktsu-dev/Sdk#111). `ProjectSourceLocation.IsGenerated` follows Roslyn's rules: a `generated_code` setting, then the file name (`.designer.cs`, `.g.cs`, `.generated.cs`, ...) or an `<auto-generated` header comment. A generated file is chosen only when the project has nothing else.
- **KTSU0002 (Error)**: Projects must expose internals to test projects using `[assembly: InternalsVisibleTo(...)]`. A code fixer is available to automatically add this attribute. The diagnostic is anchored to a project-owned source file (under `ProjectDir`, excluding `obj`), not to the compilation's first syntax tree. With a source-embedding package such as Polyfill the first tree is a package file marked as generated code, and a diagnostic located in generated code is discarded under `GeneratedCodeAnalysisFlags.None`. That was the real cause of the intermittent behavior tracked in ktsu-dev/Sdk#12 / #8 / #11, and it is also why the code fix now always lands in a file the user owns.
- **KTSU0003 (Error)**: Use `Ensure.NotNull()` over `ArgumentNullException.ThrowIfNull()` for better framework compatibility. A code fixer is available to automatically replace the invocation. It writes the arguments positionally, in parameter order: `ThrowIfNull` names its second parameter `paramName` and Polyfill's `Ensure.NotNull` names it `name`, so a copied `paramName:` label failed to compile (CS1739). `CodeFixTests` applies the fix in-process through `CodeFixHarness` and compiles the result, which the example builds in `AnalyzerTriggerTests` never do.
- **KTSU0004 (Error)**: Use `Ensure.NotNull()` instead of manual null checks with ArgumentNullException. Detects patterns like `if (x == null) throw new ArgumentNullException(...)`, `if (x is null) throw ...`, and `x ?? throw ...`. A code fixer is available.
  - Only a check that `Ensure.NotNull(<expr>)` reproduces exactly is reported: the exception is created with no arguments, or with a single `paramName` whose constant value is the checked expression's text (`nameof(value)`, `"value"`), which is the name `Ensure.NotNull` reports. A message, an inner exception, an initializer, or a `paramName` that names something else (`if (options.Path is null) throw new ArgumentNullException(nameof(options))`) is left alone, because the fix would change the exception's `Message` or `ParamName` (ktsu-dev/Sdk#107). `ManualNullCheckAnalyzerTests` runs the analyzer in-process through `CodeFixHarness.AnalyzeAsync`.
  - A check of a value not known to be a reference type (an unconstrained, `struct` or `notnull` type parameter, or a `Nullable<T>`) is not reported, by KTSU0004 or by KTSU0003: Polyfill's `Ensure.NotNull<T>` is constrained `where T : class`, so the fix would not compile (CS0452). `EnsureNotNullTarget.Accepts` holds the rule for both analyzers, and `EnsureNotNullReferenceTypeTests` covers it (ktsu-dev/Sdk#79).
  - A `==` comparison that binds to a user-defined `operator ==` is not reported. Such a type (UnityEngine.Object, for `ktsu.Sdk.Unity` projects) can compare equal to null while the reference is not null, and `Ensure.NotNull` checks only the reference, so the fix would stop rejecting those values (ktsu-dev/Sdk#113). `x is null` and `??` are still reported, since neither calls the operator.
- **KTSU0005 (Error)**: Orphaned `PackageVersion` entries. Flags `PackageVersion` entries in `Directory.Packages.props` (Central Package Management) that no project governed by that file references via `PackageReference`/`GlobalPackageReference`. The file is the one NuGet imports (`$(DirectoryPackagesPropsPath)`, the nearest above the project), not one assumed to be in the solution directory, and the sibling scan starts from that file's directory, so a CPM file above the solution is honoured (ktsu-dev/Sdk#123). `DirectoryPackagesPropsFilePath` stays as the SDK's name for it. A code fixer removes the orphaned entry. Both the diagnostic location and the fix find the element with `PackageVersionElementLocator`, which reads the file as XML: attributes wrapped across lines, an element with a body, and a commented-out copy ahead of the live entry are all handled, and the whole element is removed. No fix is offered when the file is not well-formed or the package is declared more than once, because a partial edit leaves `Directory.Packages.props` unloadable for every project (MSB4025). The locator is BCL-only and unit tested by `PackageVersionElementLocatorTests`. Disable with `<KtsuEnableOrphanedPackageVersionAnalysis>false</KtsuEnableOrphanedPackageVersionAnalysis>`. An ignore list (`Sdk.targets`) keeps SDK-governed packages from being flagged even without a direct `PackageReference`: the KTSU0001 standard packages (`Polyfill`, `System.Memory`, `System.Threading.Tasks.Extensions`) and the `Microsoft.Testing.Extensions.*` runner family that test SDKs (e.g. `MSTest.Sdk`) inject into test projects (which the scan skips). Consumers can extend it via `<KtsuOrphanedPackageVersionIgnore Include="..." />`.
- **KTSU0006 (Error)**: Transitive package used directly. Flags use of a type or member that originates from a transitive package dependency when the project does not declare a direct `PackageReference` to it. A code fixer adds the `PackageReference` (and, under Central Package Management, a matching `PackageVersion`). Disable with `<KtsuEnableTransitivePackageAnalysis>false</KtsuEnableTransitivePackageAnalysis>`. Usages are collected during syntax-node analysis but reported from a `CompilationEnd` action, one per package, anchored at the lexicographically first usage (by file path, then position). Reporting inline from the node action meant the winner of a race between parallel document analyses decided which usage got flagged, so the location moved between builds of identical source, and in the IDE — which analyzes per document — the per-package dedup could suppress the diagnostic in whichever document lost.
- **KTSU0007 (Error)**: Build-time package reference is not private. Requires `PrivateAssets="all"` on the `Polyfill` reference in non-test projects. Polyfill embeds source at build time and has no runtime assembly, and NuGet only omits a dependency from the produced package when *every* asset kind is private, so a partial `PrivateAssets` value still leaks Polyfill into every downstream consumer's graph. Satisfied by `all` or by a value naming every one of NuGet's seven include flags (`compile;runtime;build;contentFiles;analyzers;native;buildTransitive`; `buildMultitargeting` is a package folder, not a flag). The value reaches the analyzer through the generated `.editorconfig`, where `;` starts a comment, so `Sdk.targets` turns its separators into commas first (#84). Deliberately scoped to Polyfill: the other KTSU0001 standard packages (`System.Memory`, `System.Threading.Tasks.Extensions`) are genuine runtime dependencies that must flow transitively. A code fixer sets the attribute, rewriting an existing `PrivateAssets` attribute or child element in place. No fix is offered when the reference is declared outside the project file (e.g. in a `Directory.Build.props`), since only the project file is supplied as an `AdditionalDocument`. The diagnostic still reports in that case. The diagnostic is reported at the `PackageReference` line in the project file rather than at a syntax-tree location: package compile items are prepended to the compilation, so the first syntax tree is usually a Polyfill source file, and a diagnostic located in generated code is dropped under `GeneratedCodeAnalysisFlags.None`.

- **KTSU0008 (Error)**: Package reference overrides the shared framework. Flags a fully private `PackageReference` to a package the target framework's shared framework also supplies (`System.Text.Json`, `System.Memory`, and the rest of the targeting pack's `PackageOverrides.txt`) at a version above what that framework ships. Such a reference is not pruned, so it resolves a real compile assembly and the project binds against the higher assembly version; `PrivateAssets="all"` then keeps the dependency out of the produced package, so a consumer on that framework resolves nothing and fails with `FileNotFoundException` — binds roll forward but never backward. Invisible in the producing build and in its nuspec; it surfaces only when something consumes the packed artifact. This is a hazard **KTSU0006's own code fix creates**: it writes the reference at whatever version the analyzer observed, which for a framework-supplied package can be the higher one. See ktsu-dev/Sdk#44.
  - Three conditions must hold together, and each rules out a case that is not actually broken: the package is framework-supplied; it resolved a real compile assembly above the framework's version (at or below it NuGet prunes the reference, so there is nothing to bind against); and the reference is *fully private*, meaning the dependency is absent from the produced package. A reference that still flows carries the higher version to the consumer and resolves there, so it is not reported. "Fully private" is the same notion KTSU0007 enforces, and both now read it from the shared `PrivateAssets` helper. Two other helpers were extracted at the same time, for the same reason — SonarCloud's duplication gate on #50 caught that each rule had grown its own copy: `BuildFileLookup` now owns finding a build-generated input in `AdditionalFiles` by name (which KTSU0005, KTSU0006 and KTSU0008 each had a byte-identical copy of), finding the project file, matching a line that declares a package, and turning that line into a diagnostic `Location` (which KTSU0007 and KTSU0008 each spelled slightly differently). Adding a fourth package-graph rule should reach for these rather than copy them again.
  - The check is per target framework by construction, which is what makes "the lowest supported framework" fall out for free: the `net10.0` inner build of a `net10.0;net9.0` project sees the reference pruned and stays silent, while the `net9.0` one sees the override and reports. No cross-framework reasoning is needed in the analyzer.
  - A code fixer pins the version to what the framework ships — in `Directory.Packages.props` under central package management, otherwise on the `PackageReference` — and adds `NoWarn="NU1510"` to the item. The `NoWarn` is not incidental: once pinned to the floor the reference becomes prunable and NuGet reports NU1510 ("provided by the framework, remove it"), which is the opposite of what KTSU0006 demands, so the two rules can only be satisfied together with that scoped suppression.
  - The diagnostic is reported at the declaring line in `Directory.Packages.props` (preferred, since that is where a centrally managed version has to change) or else in the project file, not at a syntax-tree location — same generated-code drop that KTSU0001/KTSU0002/KTSU0007 were each fixed for.
  - Disable with `<KtsuEnableFrameworkOverrideAnalysis>false</KtsuEnableFrameworkOverrideAnalysis>`.

These properties are passed to analyzers via `CompilerVisibleProperty`: `IsTestProject`, `TestProjectExists`, `TestProjectNamespace`, `TargetFramework`, `TargetFrameworkIdentifier`, `HasPolyfill`, `HasSystemMemory`, `HasSystemThreadingTasksExtensions`, `PolyfillPrivateAssets`, `ManagePackageVersionsCentrally`.

**Package-graph analyzer inputs**: KTSU0005, KTSU0006 and KTSU0008 require solution-wide / post-restore facts that a per-project Roslyn analyzer cannot observe on its own. The SDK targets `_KtsuGenerateOrphanedPackageVersionInputs`, `_KtsuGenerateTransitivePackageInputs` and `_KtsuGenerateFrameworkOverrideInputs` (in `Sdk/Sdk.targets`) compute these facts at build time and surface them to the analyzers as `AdditionalFiles` (orphan list, assembly→package map, direct-package set, framework-supplied package list, per-TFM resolution facts), alongside the `Directory.Packages.props` that the KTSU0005/KTSU0006/KTSU0008 fixers edit via `AdditionalDocuments`. The project file is added to `AdditionalFiles` by a static `ItemGroup` rather than by any of the targets, so disabling one analyzer does not take another's code fix (or KTSU0007's) with it.

KTSU0008's two inputs come from MSBuild state that only exists after `ResolveReferences`: `@(PackageConflictOverrides)`, whose `OverriddenPackages` metadata *is* the targeting pack's `PackageOverrides.txt` (`packageId|version` entries), and `@(ResolvedCompileFileDefinitions)`, which carries a package's real compile assembly only when that package beat the framework. The overrides metadata keeps its embedded newlines through an MSBuild transform, so it is written out verbatim and tokenized on semicolons *and* newlines by the analyzer rather than reshaped in MSBuild — that is deliberate, and a reshaping "cleanup" there would silently produce one unparseable line.

**Polyfill Configuration**: For non-test projects, the SDK automatically sets:

- `PolyEnsure=true` - Enables ensure/guard clause polyfills
- `PolyNullability=true` - Enables nullability-related polyfills
- `PolyArgumentExceptions=true` - Enables argument exception polyfills
- `PolyStringInterpolation=true` - Enables string interpolation polyfills

### Metadata File Integration

The SDK reads markdown files from the solution root and uses them to populate package metadata:
- `AUTHORS.md` → Authors, Company, AuthorsNamespace. `Authors` is the file with markdown heading
  lines, list markers and `<email>` suffixes dropped, one name per line joined with `;`, so a
  heading over a contributor list publishes `Jane Doe;John Smith` rather than the markdown and the
  addresses (#90). `Company` defaults to the same names joined with `, `. A single-line file comes
  through as written. `AuthorsNamespace` still reads the raw text. `AuthorsMetadataTests` covers it.
- `VERSION.md` → Version, PackageVersion
- `DESCRIPTION.md` → Description, PackageDescription (checked in project directory first, then solution directory)
- `CHANGELOG.md` → PackageReleaseNotes (see below)
- `TAGS.md` → Tags, PackageTags (checked in project directory first, then solution directory)
- `LICENSE.md` → PackageLicenseFile
- `README.md` → PackageReadmeFile (checked in project directory first, then solution directory)
- `COPYRIGHT.md` → Copyright
- `PROJECT.url`, falling back to `PROJECT_URL.url` → ProjectUrl, PackageProjectUrl. Both names are
  accepted because `scripts/make-license.ps1` (and KtsuBuild) generate `PROJECT_URL.url` while the
  documented name has always been `PROJECT.url`. Reading only the latter is why every ktsu.Sdk
  package up to 2.26.1 shipped with no `<projectUrl>` in its nuspec.
- `AUTHORS.url` → AuthorsUrl
- `icon.png` → PackageIcon

All metadata files are automatically included in NuGet packages.

A metadata file only sets its package property when it yields a value. With no `DESCRIPTION.md`,
`TAGS.md` or `PROJECT.url`, a `PackageDescription`, `PackageTags` or `PackageProjectUrl` set in
`Directory.Build.props` survives. `ContinuousIntegrationBuild` is likewise only defaulted (true on
GitHub Actions or Azure Pipelines, false elsewhere) when the consumer left it empty (#91).
`ConsumerMetadataOverrideTests` covers both.

### Release Notes

`PackageReleaseNotes` is resolved in this order, in `Sdk/Sdk.props` for consuming projects and in
`Sdk.Common.PackageProperties.props` for this repository's own SDK packages:

1. A value the project already set wins.
2. `PackageReleaseNotesFile`, if set and the file exists. A relative path resolves against the
   solution directory; an absolute path is used as given. KtsuBuild's pack step
   (`DotNetService.PackAsync` in `ktsu.KtsuBuild.Tool`) points this at the `LATEST_CHANGELOG.md` it
   generates, so a package carries only the notes for the version being released. The property is not
   an MSBuild or NuGet built-in, and the SDK is the only thing that gives it meaning, so the two sides
   have to stay in step.
3. The full `CHANGELOG.md`.

The result is capped at 34000 characters plus a truncation marker. nuget.org rejects a push with
`400 (A nuget package's ReleaseNotes property may not be more than 35000 characters long.)`, and a
repository only hits that at publish time, after the build, pack and release commit have all
succeeded. The changelog grows with every release, so every project needs the cap. Because
`CHANGELOG.md` is newest-first, truncation keeps the entries that matter. `ReleaseNotesTests` in
`test/Sdk.Examples.Tests` covers both code paths.

This repository is not built by KtsuBuild - its workflow runs `scripts/make-changelog.ps1` and
`dotnet pack` directly, and nothing generates a `LATEST_CHANGELOG.md` - so the SDK's own packages
always take the third path and carry a capped `CHANGELOG.md`. KtsuBuild also truncates the file it
writes, at 35000, so for consuming repositories the cap here is a second line of defense rather than
the only one.

## Important MSBuild Properties

### Multi-Targeting
Default: `net10.0;net9.0;net8.0;netstandard2.0;netstandard2.1`

Frameworks follow the .NET support lifecycle: one enters the list when it ships and leaves when it
goes out of support. .NET Standard 2.0/2.1 stay as the fallback, so a consumer on an older
framework resolves the netstandard2.1 asset rather than being stranded. Next scheduled change:
2026-11-10.

Every extension SDK overrides `TargetFrameworks` to pin a single framework: net10.0 for the
app, tool, desktop and Godot SDKs, the platform TFM for iOS/Android, and netstandard2.1 for
Unity — the one profile Unity's scripting runtime can load.

A test project single-targets the pinned framework by default: `Sdk.props` sets `TargetFramework`
for it and `Sdk.targets` clears the matching `TargetFrameworks` default. A test project whose body
sets only `<TargetFrameworks>`, as the README shows, gets a real matrix: `Sdk/Sdk.BeforeMicrosoftNETSdk.targets`
clears the SDK's `TargetFramework` pin so MSBuild fans out. That file is imported through
`BeforeMicrosoftNETSdkTargets`, because Microsoft.NET.Sdk decides `IsCrossTargetingBuild` before
this SDK's `Sdk.targets` is imported, so clearing the pin there kept the list but built only the
pinned leg (ktsu-dev/Sdk#55). `TargetFrameworkPolicyTests` asserts `IsCrossTargetingBuild`.

### Code Quality
- `LangVersion=latest`
- `Nullable=enable`
- `TreatWarningsAsErrors=true`
- `AnalysisLevel=10.0-all` — pinned, not `latest-all`. With `TreatWarningsAsErrors` on, `latest`
  turns every rule added by a .NET SDK update into a build break across every consuming repository
  the day the runner image moves. Bump this deliberately. Consumers can still opt into
  `latest-all` in their own project.
- `EnforceCodeStyleInBuild=true`

### Package Validation
- `EnablePackageValidation=true`
- `ApiCompatValidateAssemblies=true`
- `EnableStrictModeForBaselineValidation=true` — governs how strict a comparison against a published
  baseline would be, if one runs. No `PackageValidationBaselineVersion` is set here or in any consumer,
  so baseline validation does not currently run.
- `EnableStrictModeForCompatibleFrameworksInPackage=false` and `EnableStrictModeForCompatibleTfms=false` — strict cross-TFM validation is intentionally off. This SDK mandates Polyfill + broad multi-targeting, and Polyfill source-embeds framework shim types whose shape legitimately differs per TFM; strict mode reports those as false-positive breaking changes (CP0002/CP0014/CP0015/CP0016). Baseline validation stays on, and package consumers are unaffected (validation is producer-side only). Repos capture any residual non-strict compatible-framework diffs in a regenerable `CompatibilitySuppressions.xml` (`dotnet pack -p:ApiCompatGenerateSuppressionFile=true`).

### Runtime Identifiers
Default RIDs: `win-x64;win-x86;win-arm64;osx-x64;linux-x64;osx-arm64;linux-arm64`

## CI/CD Workflow

The GitHub Actions workflow (`.github/workflows/dotnet-sdk.yml`) runs on:
- Push to `main` or `develop` branches
- Pull requests
- Nightly schedule (11 PM UTC)
- Manual workflow dispatch

The workflow uses .NET SDK 10.0.

Release process (only on main branch, non-fork):
1. Generate VERSION.md, LICENSE.md, CHANGELOG.md from git history
2. Update analyzer releases with `make-analyzer-releases.ps1`
3. Commit metadata changes with bot attribution
4. Commit Sdk.props/Sdk.targets version updates
5. Build all projects
6. Run tests
7. Create NuGet packages
8. Publish to GitHub Packages, NuGet.org, and ktsu.dev package feeds
9. Create GitHub release with artifacts

## Common Development Tasks

### Adding a New SDK Sub-Project

1. Create directory: `Sdk.{Name}/`
2. Create `Sdk.{Name}.csproj` with appropriate `TargetFrameworks`
3. Create `Sdk.props` with project-type-specific property overrides
4. Create `Sdk.targets` if custom build logic needed
5. Package structure: SDK packages must include `Sdk/Sdk.props` and `Sdk/Sdk.targets` in the package
6. Import `..\Sdk.Common.MSBuildSdkPackage.props` after the `Microsoft.NET.Sdk` props import, so the
   new package gets the same single-TFM, no-`lib/` shape as the others

### Adding a New MSBuild Task

Add the class to `Sdk.Tasks/` — do not reintroduce an inline `RoslynCodeTaskFactory` fragment. Keep
the project on `netstandard2.0` with no runtime dependencies (see **Sdk.Tasks/** above for why both
are load-bearing), put the decision logic in a plain class with no MSBuild types so it can be unit
tested, and register it with a `UsingTask` in `Sdk/Sdk.targets` using the fully-qualified task name
and `AssemblyFile="$(_KtsuTasksAssembly)"`. Guard the invoking target on
`Exists('$(_KtsuTasksAssembly)')` so a package missing the assembly skips the work instead of failing
the consumer's build with MSB4036.

### Modifying Core SDK Logic

Located by the comment banner that heads each block, not by line number — the line numbers that used
to be here had drifted out of date and silently pointed at the wrong code.

In `Sdk/Sdk.props`:
- **Solution/project discovery**: `<!-- Find solution directory by searching up the hierarchy -->`
- **Project type detection**: the
  `{Cli,App,Ios,Android,Windows,Linux,Mac,Unity,Godot,Tool,Test,Primary}ProjectName`
  probe chains, ending at the `Is*Project` flags
- **Metadata file loading**: `<!-- Descriptive properties -->`
- **Namespace generation**: `<!-- Namespace properties -->`
- **Package configuration**: `<!-- Package properties -->`

In `Sdk/Sdk.targets`:
- **Package reference detection**: `<Target Name="SetPackageReferenceProperties">`
- **Analyzer inputs (KTSU0005/0006)**: `<Target Name="_KtsuGenerateOrphanedPackageVersionInputs">`
  and `<Target Name="_KtsuGenerateTransitivePackageInputs">`
- **Polyfill configuration**: `<!-- Configure Polyfill source generators for non-test projects -->`
- **Style/config sync**: `<Target Name="_KtsuSyncStyleConfigFiles">`; the task itself is in
  `Sdk.Tasks/`

### Testing SDK Changes Locally

1. Build the SDK: `dotnet build --configuration Release`
2. Pack the SDK: `dotnet pack --configuration Release --output ./local-packages`
3. In consuming project, add local package source:
   ```xml
   <PropertyGroup>
     <RestoreAdditionalProjectSources>C:\dev\ktsu-dev\Sdk\local-packages</RestoreAdditionalProjectSources>
   </PropertyGroup>
   ```
4. Reference the local version in consuming project's csproj or global.json

## Architecture Notes

### Modular Structure

The SDK projects (Sdk, Sdk.ConsoleApp, Sdk.App) use a modular architecture with shared configuration files:
- **Sdk.Common.SolutionDiscovery.props**: Shared solution/project discovery logic
- **Sdk.Common.MetadataFiles.props**: Shared metadata file loading logic
- **Sdk.Common.PackageProperties.props**: Shared package configuration
- **Sdk.Common.SdkContent.targets**: Shared SDK content packaging logic
- **Sdk.Common.PackageContent.targets**: Shared package content inclusion logic

Each SDK project imports these modular files to avoid code duplication and ensure consistency.

### MSBuild Evaluation Order

The SDK uses careful property evaluation to ensure correct values:
1. Early evaluation: Solution discovery, file path resolution
2. Mid evaluation: Metadata file reading, namespace calculation
3. Late evaluation: Derived properties (IsExecutable, IsPackable, etc.)

Properties are set conditionally to avoid overwriting user-specified values.

### Safe Array Operations

The SDK includes robust null/empty checks to prevent MSBuild failures:
- Solution file array access uses `.Split(';')[0]` with validation
- String operations check for null/empty before manipulation
- File existence validated before `File.ReadAllText()` calls

### Package Type and SDK package shape

There is no `Directory.Build.props`/`.targets` in this repository. Every MSBuild SDK packaging
project (`Sdk`, `Sdk.App`, `Sdk.ConsoleApp`, `Sdk.Tool`, and the five platform SDKs) imports
`Sdk.Common.MSBuildSdkPackage.props`, which sets `PackageType=MSBuildSdk` — required for MSBuild SDK
packaging — along with the rest of the packaging shape. `Sdk.Common.SdkContent.targets` puts
`Sdk.props`/`Sdk.targets` into the package under `Sdk/`, and `Sdk.Common.PackageContent.targets`
adds the metadata and `_PackageData` files.

These projects contain **no source**. Their entire payload is the packaged `Sdk/Sdk.props` and
`Sdk/Sdk.targets`; consumers resolve them through `msbuild-sdks` in `global.json` and never
reference the compiled assembly. They are therefore single-TFM (`netstandard2.0`) with
`IncludeBuildOutput=false`, so no `lib/` is produced at all. They previously multi-targeted eight
frameworks, which built eight identical empty assemblies per package and made the whole repository
build and pack about eight times slower for no consumer-visible difference.

`Sdk.Analyzers` is the exception: it is a real `netstandard2.0` Roslyn component with its own
packaging settings, packed under `analyzers/dotnet/cs`.
