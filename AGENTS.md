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
- **Fast Loop & Agent Rules:** Skip tests and `dotnet format` completely after code changes; restart the app (`dotnet run --project src/PoRedoMedia.Api`) to review changes. Always ask 3 follow-up questions. Any answer >100 words must include a TL;DR ≤20 words.

## Verify
```
dotnet run --project src/PoRedoMedia.Api # fast loop: edit & restart to review
dotnet build PoRedoMedia.slnx -c Release
```

## Deliberate deviations
- Settings gear opens 3-option dialog (Cost estimates, Visual effects, Advanced movie controls).
- Hidden `InputFile`, `<details>` and native `<audio>`/`<video>` are not Radzen.
- Azure names keep the `2` suffix (`app-poredomedia2`, `stporedomedia2`).
- F1 plan: never run test suites against the live site.
