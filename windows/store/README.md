# The Microsoft Store version

The same app as the EXE, in an MSIX bundle. The Store signs it and updates it. The EXE version keeps its own
updates from GitHub: the names of its files in a release must never change.

## Fill in once

`identity.json`: the three values from Partner Center › Product management › Product identity
(`Package/Identity/Name`, `Package/Identity/Publisher`, `Package/Properties/PublisherDisplayName`). They are not secret.

## Try a package on your PC

```powershell
windows\store\pack.ps1 -Version 1.3.0 -X64 dist\Tavlane-windows-x64 -Out dist\store -Try
```

With Developer Mode on, unpack the `.msix` in `dist\store\packages` (`makeappx unpack`) and register it without a
certificate: `Add-AppxPackage -Register <folder>\AppxManifest.xml`. `Remove-AppxPackage` takes it off again.
**Its first start copies `%APPDATA%\Tavlane` to `%USERPROFILE%\Tavlane`, and from then on every version uses
that copy.** So try it in a Windows account without real projects.

## Each release

1. Push the tag (`v1.3.0`). One run makes the zips, the setup files, and the Store bundle.
2. On an older EXE version, look for updates and let it update itself.
3. Store: download `microsoft-store` from the run's page and upload the bundle in Partner Center, or, once the
   part below is set up, look there whether the run has sent it.
4. The Store reviews each version, so it comes out there later than on GitHub.

The first time, release an EXE that knows the shared data folder (`core/src/location.rs`) before the Store version goes live.

## Sending it from GitHub

Works only after the first version is live, submitted by hand. Microsoft's guide:
<https://learn.microsoft.com/en-us/windows/apps/publish/msstore-dev-cli/github-actions>

1. Partner Center: link a Microsoft Entra directory, and add an Entra application with the Manager role.
2. GitHub › Settings › Environments: make `microsoft-store`, and put in it the secrets `AZURE_AD_TENANT_ID`,
   `AZURE_AD_APPLICATION_CLIENT_ID`, `AZURE_AD_APPLICATION_SECRET`, and `SELLER_ID`. Nowhere else.
3. GitHub › Settings › Secrets and variables › Variables: `STORE_PRODUCT_ID`, the product's id in Partner Center.

Without them the job says so and does nothing. Test versions (a tag with a hyphen) are never sent.
