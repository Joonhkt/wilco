namespace Entities.Models;

/// <summary>State of the balloon (dynamic RAM) of a QEMU VM.</summary>
public enum BalloonState
{
    /// <summary>Ni VM QEMU ni lisible (conteneur, config non lue).</summary>
    Unknown,

    /// <summary><c>balloon: 0</c>: balloon disabled.</summary>
    Disabled,

    /// <summary>Balloon active but without margin: minimum memory missing or equal to the memory (nothing is given back).</summary>
    NoMargin,

    /// <summary>Running, margin set, but the guest reports no statistics: driver missing (Windows without VirtIO Balloon).</summary>
    NoDriver,

    /// <summary>Margin set and statistics present (or VM stopped).</summary>
    Active
}

/// <summary>Facts read on a VM: <c>memory</c> and <c>balloon</c> from the config (MB), <c>ballooninfo</c> from status/current present or not.</summary>
public sealed record BalloonReading(long MemoryMb, long? BalloonMb, bool HasStats);

/// <summary>Balloon of a VM for its page: state, current minimum, suggested minimum, estimated reclaimable RAM (display only).</summary>
public sealed record GuestBalloonDto(BalloonState State, long MemoryMb, long? MinimumMb, long ProposedMb, long ReclaimableBytes, long? ActualMb,
    int ReadDelaySeconds);

/// <summary>Writes <c>balloon=&lt;Mo&gt;</c>: minimum memory; a value &gt; 0 also enables the balloon if it was disabled.</summary>
public sealed record GuestBalloonRequest(long MinimumMb);

/// <summary>Forces the balloon to <c>TargetMb</c> now (QEMU monitor <c>balloon</c>).</summary>
public sealed record GuestBalloonNowRequest(long TargetMb);
