# Publishing Setup (YouTube & TikTok)

PoRedoMedia can export movie packages locally or publish directly to YouTube and TikTok when their OAuth app credentials are configured. When unconfigured, both integrations remain off and display a grey **Off** badge on `/diag`.

## Configuration Keys

Store secrets in Azure Key Vault `kv-poshared2` (resource group `PoShared`) using the `PoRedoMedia--` prefix (`--` maps to `:` in .NET configuration), or in local `appsettings.Development.json` for development:

### YouTube (Google Cloud OAuth 2.0)
- `Publishing:YouTube:ClientId` (`PoRedoMedia--Publishing--YouTube--ClientId`)
- `Publishing:YouTube:ClientSecret` (`PoRedoMedia--Publishing--YouTube--ClientSecret`)
- Authorized redirect URI: `https://<app-host>/api/publishing/youtube/callback`

### TikTok (TikTok for Developers)
- `Publishing:TikTok:ClientKey` (`PoRedoMedia--Publishing--TikTok--ClientKey`)
- `Publishing:TikTok:ClientSecret` (`PoRedoMedia--Publishing--TikTok--ClientSecret`)
- Authorized redirect URI: `https://<app-host>/api/publishing/tiktok/callback`

## Verification

1. Restart the API after setting the keys.
2. Open `/diag` and confirm **YouTube** and/or **TikTok** transition from **Off** to **Healthy**.
3. Sign in, open `/movie`, and use the **Publish** dialog to connect an account and upload a rendered movie.
