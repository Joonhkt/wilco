using Entities.Models;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Three nodes, a running VM on the ZFS pool "tank" of the first one: the second has a pool of the same name (and "small", nearly full), the third only
///     a pool of another name, "other".
/// </summary>
public abstract class ZfsMoveTest
{
    protected const int _Vm = 101;
    protected const string _First = "pve-node-01";
    protected const string _Second = "pve-node-02";
    protected const string _Third = "pve-node-03";

    private protected ApiFactory _Factory = null!;
    private protected HttpClient _Client = null!;
    private protected DatacenterDto _Datacenter = null!;
    private protected FakePveState _State = null!;
    private protected FakeGuest _Guest = null!;

    [SetUp]
    public async Task SetUp()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakePveAsync(o => o with { NodeCount = 3, TaskDuration = TimeSpan.Zero, CopyDuration = TimeSpan.Zero, CephFlags = [], CephRecovery = TimeSpan.Zero }, seed: 1);
        _State = _Factory.FakePveState;
        _State.AddZfsStorage("tank", [_First, _Second]);
        _State.AddZfsStorage("other", [_Third]);
        _State.AddZfsStorage("small", [_Second], 100, 99);
        _State.PutDisksOn(_Vm, "tank");
        _Guest = _State.Guest((string)_State.Resources().First(r => r.GetValueOrDefault("vmid") is _Vm)["node"]!, "qemu", _Vm);
        _Guest.Node = _First;
        _Guest.Status = "running";
        _State.TakeOutOfHa(_Guest.Sid);
        _Client = _Factory.CreateClient();
        _Datacenter = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        await _Client.ArmAsync(_Datacenter.Id);
    }

    [TearDown]
    public async Task TearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }
}
