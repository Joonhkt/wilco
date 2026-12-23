using Entities.Resources;
using Entities.Services;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Demo without a key: "Explain" gives an answer specific to each major alert family, no longer the same one for all.</summary>
[TestFixture]
public sealed class DemoAiAnswersTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Topic_ShouldFollowTheCheckAndTheKindOfObject", Topic_ShouldFollowTheCheckAndTheKindOfObject),
            ("Text_WhenATopicIsExplained_ShouldGiveADistinctAnswerOfTwoSentencesAtMost", Text_WhenATopicIsExplained_ShouldGiveADistinctAnswerOfTwoSentencesAtMost),
            ("For_WhenTheFailedTasksAlertIsExplained_ShouldTalkAboutTasksNotCapacity", For_WhenTheFailedTasksAlertIsExplained_ShouldTalkAboutTasksNotCapacity));

        void Topic_ShouldFollowTheCheckAndTheKindOfObject()
        {
            (string? check, string? kind, DemoAiTopic expected)[] cases =
            [
                ("tasks-failed", "Tâches", DemoAiTopic.TaskFailed),
                ("Mise à jour d'un nœud", "Tâche", DemoAiTopic.TaskFailed),
                ("backups-missing", "Sauvegardes", DemoAiTopic.Backup),
                ("pbs-datastore-full", "PBS", DemoAiTopic.Backup),
                ("ceph.pg_degraded", "Ceph", DemoAiTopic.Ceph),
                ("ceph-osd", "Ceph", DemoAiTopic.Ceph),
                ("node-ram-assigned", "Capacité", DemoAiTopic.Capacity),
                ("capacity-n1", "Capacité", DemoAiTopic.Capacity),
                ("storage-full", "Stockage", DemoAiTopic.Capacity),
                ("node-offline", "Nœuds", DemoAiTopic.NodeOffline),
                ("dc-unreachable", "Datacenter", DemoAiTopic.NodeOffline),
                ("certificate", "Certificats", DemoAiTopic.Certificate),
                ("governor", "Optimisations", DemoAiTopic.Default),
                (null, null, DemoAiTopic.Default),
            ];
            var fautes = new List<string>();
            foreach (var (check, kind, expected) in cases)
            {
                var obtenu = DemoAiAnswers.Topic(check, kind);
                if (!Equals(obtenu, expected))
                    fautes.Add($"({check}, {kind}) : attendu {expected}, obtenu {obtenu}");
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void Text_WhenATopicIsExplained_ShouldGiveADistinctAnswerOfTwoSentencesAtMost()
        {
            var answers = Enum.GetValues<DemoAiTopic>().Select(DemoAiAnswers.Text).ToList();

            Assert.Multiple(() =>
            {
                Assert.That(answers, Is.Unique);
                foreach (var answer in answers)
                    Assert.That(AiExplainRules.Clean(answer), Is.EqualTo(answer), "déjà au format d'une réponse : deux phrases au plus");
            });
        }

        void For_WhenTheFailedTasksAlertIsExplained_ShouldTalkAboutTasksNotCapacity()
        {
            var answer = DemoAiAnswers.For(AiExplainRules.UserPrompt("tasks-failed", "Tâches", "3 tâches en échec en 24 h"));

            Assert.Multiple(() =>
            {
                Assert.That(answer, Does.StartWith(Messages.Ai_Demo_TaskFailed + "\nCOMMANDE: "), "l'explication, puis une commande de lecture");
                Assert.That(answer, Does.Contain("Tâches"));
            });
        }
    }

    [Test]
    public void LoadAdvice_InEnglish_ShouldBeEnglish()
    {
        var axes = Enum.GetValues<global::Entities.Models.LoadRecAxis>().ToList();
        string french, english, capacityFrench;
        using (new CultureScope("fr"))
            (french, capacityFrench) = (DemoAiAnswers.LoadAdvice(axes), DemoAiAnswers.CapacityAdvice(global::Entities.Models.LoadAxis.Cpu));
        string capacityEnglish;
        using (new CultureScope("en"))
            (english, capacityEnglish) = (DemoAiAnswers.LoadAdvice(axes), DemoAiAnswers.CapacityAdvice(global::Entities.Models.LoadAxis.Cpu));

        Assert.Multiple(() =>
        {
            Assert.That(english, Is.Not.EqualTo(french));
            Assert.That(english, Does.Not.Contain("Réduire").And.Not.Contain("Passer la RAM").And.Not.Contain("Ajouter des OSD"));
            Assert.That(capacityEnglish, Is.Not.EqualTo(capacityFrench));
            Assert.That(capacityEnglish, Does.Not.Contain("Rééquilibrer"));
            Assert.That(LoadAdviceRules.Parse(english, axes).Count, Is.EqualTo(axes.Count), "même forme « ## Axe » puis « - », l'analyse lit la version anglaise");
        });
    }
}
