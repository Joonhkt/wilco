using Entities.Settings;

namespace Wilco.Api.Services;

/// <summary>
///     Secret stored in the vault and bound to the address of the <see cref="Address" /> setting (token of Loki, Prometheus, Grafana): erased by
///     <see cref="SettingsService" /> when the origin of the address changes, otherwise "Test" would send it to the new one.
/// </summary>
/// <param name="Address">Address setting.</param>
/// <param name="Label">Secret name (audit log).</param>
/// <param name="ForgetAsync">Erasure of the secret.</param>
internal sealed record AddressBoundSecret(SettingDefinition Address, string Label, Func<CancellationToken, Task> ForgetAsync);
