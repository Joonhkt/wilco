using Entities.Settings;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class SettingSectionsTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Section_WhenGroupIsKnown_ShouldGiveItsSection", Section_WhenGroupIsKnown_ShouldGiveItsSection),
            ("Section_WhenAnyGroup_ShouldBelongToOneOfTheThreeListedSections", Section_WhenAnyGroup_ShouldBelongToOneOfTheThreeListedSections));

        void Section_WhenGroupIsKnown_ShouldGiveItsSection()
        {
            (string group, SettingSection expected)[] table =
            [
                (SettingGroups.Security, SettingSection.Users),
                (SettingGroups.Clients, SettingSection.Users),
                (SettingGroups.Labo, SettingSection.Users),
                (SettingGroups.Pilotage, SettingSection.Users),
                (SettingGroups.Operations, SettingSection.Operations),
                (SettingGroups.Jobs, SettingSection.Operations),
                (SettingGroups.Proxmox, SettingSection.Operations),
                (SettingGroups.Health, SettingSection.Operations),
                (SettingGroups.Backups, SettingSection.Operations),
                (SettingGroups.Notifications, SettingSection.Operations),
                (SettingGroups.Interface, SettingSection.Design),
                (SettingGroups.Brand, SettingSection.Design),
            ];
            var fautes = new List<string>();
            foreach (var (group, expected) in table)
                try { Section_WhenGroupIsKnown_ShouldGiveItsSectionCas(group, expected); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({group}, {expected}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void Section_WhenAnyGroup_ShouldBelongToOneOfTheThreeListedSections() =>
            Assert.That(SettingGroups.All.Select(SettingGroups.Section).Distinct(), Is.SubsetOf(SettingGroups.Sections));
    }

    private static void Section_WhenGroupIsKnown_ShouldGiveItsSectionCas(string group, SettingSection expected) =>
        Assert.That(SettingGroups.Section(group), Is.EqualTo(expected));
}
