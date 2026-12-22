# Contributing to csix-mcp

Bug reports, fixes and documentation improvements are welcome.

## Reporting a problem

[Open an issue](../../issues/new/choose). Include the csix version, CSI product and version, and your client. Remove private model paths and project data from logs.

## Setting up

You need 64-bit Windows with the .NET 8 and .NET 10 SDKs. The checks below run without a CSI application.

```powershell
dotnet build CSiBridge.Mcp/CSiBridge.Mcp.csproj -c Release
dotnet run --project RegressionTests -c Release -- --plugin-build
dotnet run --project RegressionTests -c Release
dotnet run --project RegressionTests -c Release --no-build -- --verify-matrix docs/verification-data
```

## Sending a change

1. Fork the repository and create a branch from `main`.
2. Keep each pull request to one change. For anything large, open an issue first.
3. Run the commands above. GitHub Actions also checks every pull request.
4. Describe what you changed and how you tested it.

## Project notes

- Do not commit CSI libraries, help files or private models.
- Test tools that change a model on a copy. State the CSI product and version you used.
- If you add or remove a tool, update [docs/tools.md](docs/tools.md) and the tool counts in `.github/workflows/build.yml`.
- See [build and verification](docs/verification.md) for live checks.
