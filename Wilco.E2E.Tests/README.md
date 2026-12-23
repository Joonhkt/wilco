# Wilco.E2E.Tests

End-to-end tests (Playwright .NET + NUnit) against the local stack. Without a running stack, the tests are skipped.

```sh
dotnet run --project Wilco.FakePve                       # simulated Proxmox, http://localhost:8006
dotnet run --project Wilco.Api --launch-profile http     # API, http://localhost:5078 (/swagger)
dotnet run --project Wilco.Web --launch-profile http     # web interface, http://localhost:5222
dotnet test Wilco.E2E.Tests                              # another address: WILCO_E2E_URL=http://host:5222
```

Browser: after the build, `pwsh <output>/playwright.ps1 install chromium`, or `node <output>/.playwright/package/cli.js install chromium`.
Screenshots of failures: `bin/Debug/net10.0/e2e-captures/`. Categories `E2E` and `Slow`: quick test runs skip them.
