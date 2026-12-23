using Entities.Models;

namespace Wilco.Shared.Components.Proxmox;

/// <summary>"Add to" offered by <see cref="BackupJobOffer" />: the datacenter, the backups that can take the VMs, and these VMs.</summary>
public sealed record BackupJobOfferChoice(DatacenterRef Datacenter, IReadOnlyList<BackupJobDto> Candidates, IReadOnlyList<GuestSummary> Guests);
