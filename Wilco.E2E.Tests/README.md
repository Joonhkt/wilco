# Wilco.E2E.Tests

End-to-end tests (Playwright .NET + NUnit) against the local stack. Without a running stack, the tests are skipped.

```sh
dotnet run --project Wilco.FakePve                       # simulated Proxmox, http://localhost:8006
dotnet run --project Wilco.Api --launch-profile http     # API, http://localhost:5078 (/swagger)
dotnet run --project Wilco.Web --launch-profile http     # web interface, http://localhost:5222
dotnet test Wilco.E2E.Tests                              # another address: WILCO_E2E_URL=http://host:5222
```

What the stack must hold: one production datacenter with VMs 101, 102 and 103 (the `pve-paris` demo cluster) and a second production one for the
clients (`pve-metz`). The tests look for them by their VMs, not by their names; a running stack without them fails, it is not skipped. The API needs
`Wilco__Sortant__BouclageAutorise=true` when the simulated services (Semaphore, Guacamole…) answer on the loopback.

A page that crashes (`#blazor-error-ui`) fails its test, whatever the test looked at. `Onglets/OngletsTests` opens every tab of every page that has some.

A few tests need another state of the stack and say so when they are skipped:

| Test | State |
|---|---|
| `EnvironmentPage_WhenOpened` | a lab environment owned by the person of the stack |
| `Pages_WhenAccountIsReadOnly`, `Jobs_WhenTheCallerOnlyReads` | API and web with `Authentication__DevRoles=Support`, tests with `WILCO_E2E_READONLY=1` |
| `DroitsPlafondTests` | API and web with `Authentication__DevRoles=Wilco.RightsManage` |
| `WilcoState_WhenTheAuditChainHasBreaks` | an audit row changed by hand in the test database |
| `Pages_WhenProxmoxIsDown` | simulated Proxmox stopped, tests with `WILCO_E2E_FAKEPVE_DOWN=1` |

`WILCO_E2E_PILE` and `WILCO_E2E_PSQL`: the scripts that restart the stack and open its database, for the tests that need them.

Browser: after the build, `pwsh <output>/playwright.ps1 install chromium`, or `node <output>/.playwright/package/cli.js install chromium`.
Screenshots of failures: `bin/Debug/net10.0/e2e-captures/`. Categories `E2E` and `Slow`: quick test runs skip them.
