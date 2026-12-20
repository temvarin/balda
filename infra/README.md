# Azure Deployment Guide (Azure for Students)

Provisions **Балда** for effectively **\$0.00–\$0.05/month** without consuming a Container Apps Environment slot:

- **Azure App Service Free `F1` (Linux)** — \$0.00/mo compute (native WebSockets, 5 concurrent connections)
- **Azure Storage Account (`Standard_LRS`, Blob Versioning)** — < \$0.05/mo (games, house dictionary, push subscriptions, and persistent Data Protection keys via Managed Identity RBAC — zero storage keys)
- **Existing Microsoft Entra ID tenant** — \$0.00/mo

## 1. Create Entra ID App Registration

1. Open **Microsoft Entra ID → App registrations → New registration**.
2. Name: `Balda PWA`.
3. Supported account types: **Single tenant** (invite your wife's account as a B2B Guest if she uses a different account).
4. Record:
   - **Directory (tenant) ID** → `entraTenantId`
   - **Application (client) ID** → `entraClientId`
5. Record both users' **Object IDs (`oid`)** from **Entra ID → Users**.
6. Under **Authentication**:
   - Enable **ID tokens** (used for implicit/hybrid flow fallback if needed by middleware).
   - After step 3 prints `redirectUri`, add `https://<your-app>.azurewebsites.net/signin-oidc` as a Web Redirect URI and `https://<your-app>.azurewebsites.net/signout-callback-oidc` as Front-channel logout / sign-out URL.

## 2. Generate VAPID Keys (for Web Push on Android & iOS)

Using `npx web-push generate-vapid-keys`:

```bash
npx --yes web-push generate-vapid-keys
```

Store `publicKey` and `privateKey` safely (never commit them to git).

## 3. Provision Azure Infrastructure

```bash
az group create --name rg-balda --location westeurope

az deployment group create \
  --resource-group rg-balda \
  --template-file infra/main.bicep \
  --parameters \
    entraTenantId="<TENANT_ID>" \
    entraClientId="<CLIENT_ID>" \
    player1ObjectId="<YOUR_OID>" \
    player1DisplayName="Артём" \
    player2ObjectId="<WIFE_OID>" \
    player2DisplayName="Львенок" \
    vapidSubject="mailto:<YOUR_EMAIL>" \
    vapidPublicKey="<VAPID_PUBLIC_KEY>" \
    vapidPrivateKey="<VAPID_PRIVATE_KEY>"
```

Copy the output `redirectUri` into your Entra ID App Registration.

## 4. Publish & Zip Deploy

```bash
dotnet publish src/Balda.Server/Balda.Server.csproj -c Release -o ./publish
cd publish && zip -r ../balda.zip . && cd ..

az webapp deploy \
  --resource-group rg-balda \
  --name "<webAppName-from-output>" \
  --src-path balda.zip \
  --type zip
```

## Notes

- **Cold Starts:** Idle App Service `F1` apps sleep and wake in ~3–5s. Because ASP.NET Core Data Protection keys live in Azure Blob Storage (`dataprotection/keys.xml`), login cookies remain valid across restarts.
- **Scaling Beyond 5 WebSockets:** If you ever need >5 concurrent connections, create an **Azure SignalR Service (Free tier, 20 connections, \$0/mo)** and pass its connection string as `azureSignalRConnectionString`. No code changes required.
