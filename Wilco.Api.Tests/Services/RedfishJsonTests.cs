using System.Text.Json;
using Entities.Services;
using Wilco.Connecteur.Bmc;

namespace Wilco.Api.Tests.Services;

/// <summary>Reading Redfish resources in the real format (iDRAC, iLO): links, collections, actions, inventory, tasks, errors.</summary>
[TestFixture]
public sealed class RedfishJsonTests
{
    private static JsonElement Parse(string json) => JsonDocument.Parse(json).RootElement.Clone();

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Task_WhenWaitingForAReset_ShouldSayItAndKeepTheMessage", Task_WhenWaitingForAReset_ShouldSayItAndKeepTheMessage),
            ("Action_WhenResetOffered_ShouldGiveItsTargetAndAllowedValues", Action_WhenResetOffered_ShouldGiveItsTargetAndAllowedValues),
            ("ErrorMessage_WhenRedfishError_ShouldPreferTheExtendedInfo", ErrorMessage_WhenRedfishError_ShouldPreferTheExtendedInfo),
            ("Firmware_WhenUpdateableMissing_ShouldSupposeItIs", Firmware_WhenUpdateableMissing_ShouldSupposeItIs),
            ("Members_WhenCollectionRead_ShouldGiveEachLink", Members_WhenCollectionRead_ShouldGiveEachLink));

        void Task_WhenWaitingForAReset_ShouldSayItAndKeepTheMessage()
        {
            var task = RedfishJson.Task(Parse("""
                { "TaskState": "Pending", "TaskStatus": "OK", "PercentComplete": 100,
                  "Messages": [ { "MessageId": "Base.1.12.ResetRequired", "Message": "A system reset is required." } ] }
                """));

            Assert.That(task?.Outcome, Is.EqualTo(RedfishTaskOutcome.ResetRequired));
            Assert.That(task?.Percent, Is.EqualTo(100));
            Assert.That(task?.Summary, Is.EqualTo("A system reset is required."));
            Assert.That(RedfishJson.Task(Parse("{}")), Is.Null);
        }

        void Action_WhenResetOffered_ShouldGiveItsTargetAndAllowedValues()
        {
            var system = Parse("""
                { "Actions": { "#ComputerSystem.Reset": { "target": "/redfish/v1/Systems/1/Actions/ComputerSystem.Reset",
                  "ResetType@Redfish.AllowableValues": [ "On", "ForceOff" ] } } }
                """);

            var reset = RedfishJson.Action(system, "#ComputerSystem.Reset", "ResetType");

            Assert.That(reset?.Target, Is.EqualTo("/redfish/v1/Systems/1/Actions/ComputerSystem.Reset"));
            Assert.That(reset?.Allowed, Is.EqualTo(new[] { "On", "ForceOff" }));
            Assert.That(RedfishJson.Action(system, "#UpdateService.SimpleUpdate", "TransferProtocol"), Is.Null);
        }

        void ErrorMessage_WhenRedfishError_ShouldPreferTheExtendedInfo()
        {
            var error = Parse("""
                { "error": { "code": "Base.1.12.GeneralError", "message": "A general error has occurred.",
                  "@Message.ExtendedInfo": [ { "MessageId": "IDRAC.2.9.SYS402", "Message": "Server is already powered ON." } ] } }
                """);

            Assert.That(RedfishJson.ErrorMessage(error), Is.EqualTo("Server is already powered ON."));
            Assert.That(RedfishJson.ErrorMessage(Parse("""{ "error": { "message": "Nope" } }""")), Is.EqualTo("Nope"));
            Assert.That(RedfishJson.ErrorMessage(null), Is.Null);
        }

        void Firmware_WhenUpdateableMissing_ShouldSupposeItIs()
        {
            var firmware = RedfishJson.Firmware(Parse("""{ "@odata.id": "/redfish/v1/UpdateService/FirmwareInventory/1", "Name": "iLO 5", "Version": "2.78 Apr 28 2023" }"""));
            var locked = RedfishJson.Firmware(Parse("""{ "@odata.id": "/x/6", "Name": "SPS", "Version": "4.1", "Updateable": false }"""));

            Assert.That(firmware, Is.EqualTo(new FirmwareItem("/redfish/v1/UpdateService/FirmwareInventory/1", "iLO 5", "2.78 Apr 28 2023", true)));
            Assert.That(locked?.Updateable, Is.False);
        }

        void Members_WhenCollectionRead_ShouldGiveEachLink()
        {
            var collection = Parse("""{ "Members": [ { "@odata.id": "/redfish/v1/Systems/System.Embedded.1" } ], "Members@odata.count": 1 }""");

            Assert.That(RedfishJson.Members(collection), Is.EqualTo(new[] { "/redfish/v1/Systems/System.Embedded.1" }));
            Assert.That(RedfishJson.Members(Parse("{}")), Is.Empty);
        }
    }
}
