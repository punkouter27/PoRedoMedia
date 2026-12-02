# PoRedoMedia Architecture

PoRedoMedia is a .NET 10 Blazor WebAssembly application hosted by an ASP.NET Core Minimal API, with a shared contracts library, a standalone movie rendering engine, and a .NET MAUI mobile client.

## Projects

- **`src/PoRedoMedia.Api`** — ASP.NET Core host: vertical-slice endpoints under `Features/`, run orchestration (`RunDispatcher` / `RunExecutor` + SignalR `RunHub`), Azure Blob/Table storage (`Common/Storage/`), FFmpeg process runner (`Common/FFmpegProcess.cs`), AI providers (`Common/Ai/`), and `/health` + `/api/diag` live service probes (`Common/Health/`).
- **`src/PoRedoMedia.Client`** — Blazor WebAssembly UI built with Radzen components, hosted by the API with interactive WASM rendering (`prerender: false`), SignalR progress updates, and optional on-device AI (`Services/LocalAi/`).
- **`src/PoRedoMedia.Shared`** — Wire DTOs, enums, config keys (`ConfigKeys`), source-generated JSON context (`WireJson`), and shared FluentValidation validators (`Validation/PoRedoMediaValidators.cs`) used identically by the API and Client.
- **`src/PoRedoMedia.Movie`** — Self-contained Create Movie engine (script generation, voice, pictures, and FFmpeg assembly) invoked by the API through delegates.
- **`src/PoRedoMedia.Mobile`** — .NET MAUI Android/iOS companion app for resumable camera-roll uploads and live run tracking.

## Request & Auth Flow

1. **Authentication:** Deny-by-default fallback authorization policy. Browser sessions use Microsoft Entra OIDC backed by an `HttpOnly`, `SameSite=Lax` cookie (`.PoRedoMedia.Auth`); mobile clients authenticate with Entra JWT Bearer tokens. Development/Test environments expose `/dev-login` (404 in Production).
2. **Antiforgery:** Cookie-authenticated writes (`POST`/`PUT`/`PATCH`/`DELETE`) require a double-submit `X-CSRF-TOKEN` header fetched from `/api/antiforgery/token`, enforced via `AntiforgeryValidationFilter`.
3. **Media & Storage:** Browsers upload directly to Azure Blob Storage using short-lived SAS URLs and read results via redirected SAS read links (`BlobDelivery`) to conserve App Service F1 CPU and egress.
4. **Live Diagnostics:** `/health/live` returns liveness + `X-Commit`; `/health` and `/api/diag` (UI at `/diag`) share a 60-second cached live-probe report (`HealthReportCache`).
