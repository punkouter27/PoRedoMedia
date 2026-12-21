# PoRedoMedia — agent guide

Photos and videos become memes, roasts, comics and short movies: Blazor WebAssembly (Radzen) hosted by an ASP.NET
Core API, FFmpeg and several AI providers. Running, deploying and layout: [README.md](README.md).

## Rules
- This repo owns all its code; no cross-repo code sharing. Only `PoShared` Azure resources are shared (`kv-poshared2`, secrets `PoRedoMedia--*`).
- Not an Unreal app: no UNITE models, brains, or training here.
- `master` only; no worktrees. Rebase (`git fetch origin && git rebase --autostash origin/master`) before commit; stage only touched files. Pushing `master` deploys production.
- Radzen components only (Radzen CSS first); feature-module endpoints under `Features/`; Serilog; health checks; warnings as errors.
- Shell: title top-left, email top-right (Entra sign-in), `vYYMMDD` bottom-right in-flow; no overlap/horizontal scroll at 390px. `/login` shows only title and one button.
- `/diag` probes every configured service live.
- Storage uses the real Azure account everywhere, locally too (Key Vault via `az login`), never Azurite. Tests use `stporedomediatest`.
- Test caps: Unit 100, Integration 50, E2E API 25, E2E UI 25. Keep this file under 300 words; no `CLAUDE.md`.
- **Agent rules:** Only run tests related to recently changed functionality — never run ALL tests. Always ask 3 follow-up questions on the work just done. Any answer over 100 words must include a simple TL;DR of 20 words or less.

## Verify
```
dotnet run --project src/PoRedoMedia.Api # restart after changes
dotnet format PoRedoMedia.slnx --verify-no-changes
dotnet build PoRedoMedia.slnx -c Release
dotnet test tests/PoRedoMedia.Unit --filter <changed> -c Release --no-build
pwsh scripts/run-e2e.ps1 -FetchFFmpeg
```

## Deliberate deviations
- Settings gear opens 3-option dialog (Cost estimates, Visual effects, Advanced movie controls).
- Hidden `InputFile`, `<details>` and native `<audio>`/`<video>` are not Radzen.
- Azure names keep the `2` suffix (`app-poredomedia2`, `stporedomedia2`).
- F1 plan: never run test suites against the live site.
