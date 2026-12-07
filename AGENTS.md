# PoRedoMedia — agent guide

Photos and videos become memes, roasts, comics and short movies: Blazor WebAssembly (Radzen) hosted by an ASP.NET
Core API, FFmpeg and several AI providers. Running, deploying and layout: [README.md](README.md).

## Rules
- This repo owns all its code; nothing is generated from or synced with another repo. Only Azure resources in
  `PoShared` are shared (Key Vault `kv-poshared2`, secrets `PoRedoMedia--*`).
- Not an Unreal app: no UNITE models, brains or training here.
- `master` is the only branch; no worktrees. Before committing: `git fetch origin && git rebase --autostash
  origin/master`, stage only your own files. Pushing `master` deploys production.
- Radzen components only (Radzen CSS first); feature-module endpoints under `Features/`; Serilog; health checks;
  warnings are errors.
- Shell: title top-left, email top-right (Entra sign-in), `vYYMMDD` bottom-right in the page flow; no overlap or
  sideways scroll at 390px. `/login` shows only the title and one button.
- `/diag` probes every service the app calls, live.
- Storage is the real Azure account everywhere, locally too (connection string from Key Vault via `az login`),
  never Azurite. Local runs neither resume runs nor sweep. Tests use the account `stporedomediatest`.
- Test caps: Unit 100, Integration 50, E2E API 25, E2E UI 25 (today 87, 46, 13, 19).
- Keep this file under 300 words; no CLAUDE.md.

## Verify
```
dotnet format PoRedoMedia.slnx --verify-no-changes
dotnet build PoRedoMedia.slnx -c Release
dotnet test tests/PoRedoMedia.Unit -c Release --no-build
dotnet test tests/PoRedoMedia.Integration -c Release --no-build   # az login
dotnet test tests/PoRedoMedia.E2EAPI -c Release --no-build
pwsh scripts/run-e2e.ps1 -FetchFFmpeg                              # az login
```

## Deliberate deviations
- No Settings page or gear (owner, 2026-11-20).
- Hidden `InputFile`, `<details>` and native `<audio>`/`<video>` are not Radzen.
- Azure names keep the `2` suffix (`app-poredomedia2`, `stporedomedia2`).
- F1 plan: never run test suites against the live site.
