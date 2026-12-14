# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Project state

`WinZstdFirst` is a freshly scaffolded Visual Studio solution with no source code yet:

- `WinZstdFirst.sln` — contains one project.
- `WinZstdFirst/WinZstdFirst.csproj` — SDK-style C# **class library** targeting `net9.0`, with `ImplicitUsings` and `Nullable` enabled. No package references, no `OutputType` (so it builds a DLL, not an executable).

There is no test project, README, or lint configuration. Update this file once real architecture exists.

## Commands

Run from the repository root:

```powershell
dotnet build WinZstdFirst.sln            # build
dotnet build WinZstdFirst.sln -c Release # release build
```

If an executable is wanted, add `<OutputType>Exe</OutputType>` (or `WinExe` for a WinForms/WPF app, which also needs `-windows` TFM and `UseWindowsForms`/`UseWPF`) to the csproj, then use `dotnet run --project WinZstdFirst`.

No tests exist yet. If a test project is added (e.g. `dotnet new xunit -o WinZstdFirst.Tests` + `dotnet sln add`), run tests with `dotnet test`, and a single test with `dotnet test --filter "FullyQualifiedName~<TestName>"`.
