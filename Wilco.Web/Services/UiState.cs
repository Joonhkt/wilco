namespace Wilco.Services;

/// <summary>Display state of the circuit (sidebar, mobile menu).</summary>
internal sealed class UiState
{
    public bool SidebarCollapsed { get; private set; }
    public bool MobileMenuOpen { get; private set; }

    public event Action? Changed;

    public void ToggleSidebar()
    {
        SidebarCollapsed = !SidebarCollapsed;
        Changed?.Invoke();
    }

    /// <summary>State read back from the browser at the first render (remembered choice).</summary>
    public void SetSidebarCollapsed(bool collapsed)
    {
        if (SidebarCollapsed == collapsed)
            return;
        SidebarCollapsed = collapsed;
        Changed?.Invoke();
    }

    public void SetMobileMenuOpen(bool open)
    {
        MobileMenuOpen = open;
        Changed?.Invoke();
    }

    /// <summary>Opening of the command palette (Ctrl+K or header search field).</summary>
    public event Action? PaletteRequested;

    public void OpenPalette() => PaletteRequested?.Invoke();

    /// <summary>
    ///     Space where the person is: that of the last visited page (set by the sidebar), or that of the open help
    ///     (set by the Help page). Used to keep the sidebar and the help in the same space.
    /// </summary>
    public string? Space { get; private set; }

    public void SetSpace(string? space)
    {
        if (Space == space)
            return;
        Space = space;
        Changed?.Invoke();
    }

    /// <summary>First address opened in this session (set by the sidebar): the default home page only applies to it.</summary>
    private string? _FirstPath;

    private bool _HomeTaken;

    public void NoteFirstPath(string path) => _FirstPath ??= path;

    /// <summary>
    ///     True only once, if the session started on "/": the home page can then redirect to the home space of the main
    ///     role. Coming back to "/" later no longer redirects anywhere.
    /// </summary>
    public bool TakeHome()
    {
        if (_HomeTaken)
            return false;
        _HomeTaken = true;
        return _FirstPath is "/" or "";
    }

    private readonly Dictionary<string, string> _DatacenterNames = new(StringComparer.Ordinal);

    /// <summary>
    ///     Name of a datacenter already read by a page (its page, Ceph page, page of a node): the breadcrumb shows it instead of
    ///     "Datacenter"; null as long as no page has read it.
    /// </summary>
    public string? DatacenterName(string datacenterId) => _DatacenterNames.GetValueOrDefault(datacenterId);

    public void SetDatacenterName(string datacenterId, string name)
    {
        if (_DatacenterNames.TryGetValue(datacenterId, out var known) && known == name)
            return;
        _DatacenterNames[datacenterId] = name;
        Changed?.Invoke();
    }

    private readonly Dictionary<string, string> _PageTitles = new(StringComparer.Ordinal);

    /// <summary>
    ///     Title of a page named after its content (a wall screen), read by the page itself: the breadcrumb shows it instead of the
    ///     address segment; null as long as the page has not read it.
    /// </summary>
    public string? PageTitle(string path) => _PageTitles.GetValueOrDefault(path);

    public void SetPageTitle(string path, string title)
    {
        if (string.IsNullOrWhiteSpace(title) || (_PageTitles.TryGetValue(path, out var known) && known == title))
            return;
        _PageTitles[path] = title;
        Changed?.Invoke();
    }

    private readonly HashSet<string> _OthersLaboEnvironments = new(StringComparer.Ordinal);

    /// <summary>
    ///     Lab environment read by its page and belonging to another person: the sidebar does not highlight "My
    ///     environments" for it.
    /// </summary>
    public bool IsOthersLaboEnvironment(string id) => _OthersLaboEnvironments.Contains(id);

    private readonly Dictionary<string, string> _LaboEnvironmentNames = new(StringComparer.Ordinal);

    /// <summary>Name of a lab environment already read by its page: the breadcrumb shows it; null as long as the page has not read it.</summary>
    public string? LaboEnvironmentName(string id) => _LaboEnvironmentNames.GetValueOrDefault(id);

    /// <summary>Lab environment read by its page: its name (breadcrumb) and whether it belongs to the person (sidebar).</summary>
    public void SetLaboEnvironment(string id, string name, bool mine)
    {
        var changed = mine ? _OthersLaboEnvironments.Remove(id) : _OthersLaboEnvironments.Add(id);
        if (!_LaboEnvironmentNames.TryGetValue(id, out var known) || known != name)
        {
            _LaboEnvironmentNames[id] = name;
            changed = true;
        }

        if (changed)
            Changed?.Invoke();
    }

    private readonly Dictionary<(string, int), string> _GuestNames = [];
    private readonly Dictionary<(string, int), string> _GuestNodes = [];

    /// <summary>Name of a VM already read by its page: the breadcrumb shows it instead of "VM 150011"; null as long as the page has not read it.</summary>
    public string? GuestName(string datacenterId, int vmId) => _GuestNames.GetValueOrDefault((datacenterId, vmId));

    /// <summary>Node of a VM already read by its page: the breadcrumb of the page goes through it; null as long as the page has not read it.</summary>
    public string? GuestNode(string datacenterId, int vmId) => _GuestNodes.GetValueOrDefault((datacenterId, vmId));

    public void SetGuestName(string datacenterId, int vmId, string name, string? node = null)
    {
        var sameNode = node is null || (_GuestNodes.TryGetValue((datacenterId, vmId), out var knownNode) && knownNode == node);
        if (_GuestNames.TryGetValue((datacenterId, vmId), out var known) && known == name && sameNode)
            return;
        _GuestNames[(datacenterId, vmId)] = name;
        if (node is not null)
            _GuestNodes[(datacenterId, vmId)] = node;
        Changed?.Invoke();
    }


    private readonly Dictionary<(string, int), string> _GuestClients = [];

    /// <summary>
    ///     Client of a VM read by its page: its code, "" if the VM belongs to no client, null as long as the page has not read it. The
    ///     breadcrumb only offers "← client" to the client of the VM.
    /// </summary>
    public string? GuestClient(string datacenterId, int vmId) => _GuestClients.GetValueOrDefault((datacenterId, vmId));

    public void SetGuestClient(string datacenterId, int vmId, string code)
    {
        if (_GuestClients.TryGetValue((datacenterId, vmId), out var known) && known == code)
            return;
        _GuestClients[(datacenterId, vmId)] = code;
        Changed?.Invoke();
    }

    private readonly Dictionary<string, string> _ClientNames = new(StringComparer.Ordinal);

    /// <summary>Company name of a client already read by its page: the breadcrumb shows it instead of the code; null as long as the page has not read it.</summary>
    public string? ClientName(string code) => _ClientNames.GetValueOrDefault(code);

    public void SetClientName(string code, string name)
    {
        if (_ClientNames.TryGetValue(code, out var known) && known == name)
            return;
        _ClientNames[code] = name;
        Changed?.Invoke();
    }
}
