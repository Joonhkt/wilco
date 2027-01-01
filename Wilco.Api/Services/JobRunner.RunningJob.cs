using System.Collections.Concurrent;
using Entities.Models;
using Entities.Services;
using Wilco.Api.Auth;
using Wilco.Api.Data;

namespace Wilco.Api.Services;

/// <summary>Running job in memory.</summary>
internal sealed partial class JobRunner
{
    private sealed class RunningJob(JobDto snapshot, DatacenterRecord datacenter, AppUser user, IReadOnlyList<JobPhase> definitions)
    {
        private readonly ConcurrentDictionary<int, List<string>> _Outputs = new();
        private readonly ConcurrentDictionary<int, List<JobJournalEvent>> _Events = new();

        /// <summary>Maximum events kept per step: a wait of several days does not grow memory endlessly.</summary>
        private const int MaxEventsPerStep = 300;

        public Lock Lock { get; } = new();

        /// <summary>Database writes of the job, one at a time: an old snapshot never overwrites a step written after it.</summary>
        public SemaphoreSlim Writes { get; } = new(1, 1);
        /// <summary>
        ///     State of the job, each text kept in each language as soon as it changes (read in each reader's own); a job re-read from the database at
        ///     startup keeps its texts as they are.
        /// </summary>
        public JobDto Snapshot { get; set => field = JobTexts.InEachLanguage(value); } = snapshot;
        public CancellationTokenSource Cancellation { get; } = new();
        public DatacenterRecord Datacenter { get; } = datacenter;
        public AppUser User { get; } = user;

        /// <summary>Code of the ID given at start, null: that of the tool.</summary>
        public OperationCode? Code { get; init; }

        /// <summary>False: re-reading of a report, read only, without audit entry (<see cref="RunReadAsync" />).</summary>
        public bool Audited { get; init; } = true;

        /// <summary>Write job started by a person (arming checked at start): tied to their signed scope in passkey mode.</summary>
        public bool BindsPasskeyScope { get; init; }

        /// <summary>Passkey scope already tied at start: <see cref="RunAsync" /> does not tie it a second time.</summary>
        public bool PasskeyScopeBound { get; set; }

        /// <summary>Declared subtasks (empty: job without subtask, or re-read from the database).</summary>
        public IReadOnlyList<JobPhase> Definitions { get; } = definitions;

        /// <summary>Steps to run, by number (known when their subtask is planned).</summary>
        public ConcurrentDictionary<int, JobStep> StepDefs { get; } = new();

        /// <summary>Steps skipped by their own choice (<see cref="JobStepSkippedException" />): a precondition skipped this way stops its subtask.</summary>
        public ConcurrentDictionary<int, bool> SkippedByChoice { get; } = new();

        /// <summary>Pending manual actions, by step number.</summary>
        public ConcurrentDictionary<int, TaskCompletionSource<(JobManualResolution Resolution, AppUser By)>> Manual { get; } = new();

        /// <summary>Choice made for a multiple-choice question, by step number (set by the answer, read by the step that was waiting).</summary>
        public ConcurrentDictionary<int, string> ManualChoice { get; } = new();

        /// <summary>Observation of the pending manual actions that can be observed, by step number (re-read on "Done").</summary>
        public ConcurrentDictionary<int, Func<CancellationToken, Task<bool>>> ManualDetect { get; } = new();

        /// <summary>Reason to refuse "Done" for now (<see cref="JobManualAction.NotYet" />), by step number.</summary>
        public ConcurrentDictionary<int, Func<string?>> ManualNotYet { get; } = new();

        /// <summary>Choices reserved to a set of roles (<see cref="JobManualAction.ChoiceRoles" />), re-checked for the person answering.</summary>
        public ConcurrentDictionary<int, IReadOnlyDictionary<string, string>> ManualRoles { get; } = new();

        /// <summary>Turn of each step: "Skip" on a waiting step and its start never cross (see <see cref="PassStepAsync" />).</summary>
        public SemaphoreSlim PassGate { get; } = new(1, 1);

        /// <summary>Steps skipped before their start ("Skip"), by number: the step is already finished, the sequencer does not start it.</summary>
        public ConcurrentDictionary<int, AppUser> PassedBeforeStart { get; } = new();

        /// <summary>Running steps that can be skipped: what is needed to cut their wait, and the context of their writes.</summary>
        public ConcurrentDictionary<int, PassableStep> Passable { get; } = new();

        /// <summary>Steps skipped while running, by number, with the person: the cancellation of the step comes from "Skip".</summary>
        public ConcurrentDictionary<int, AppUser> PassedWhileRunning { get; } = new();

        /// <summary>Running step that can be skipped.</summary>
        public sealed record PassableStep(CancellationTokenSource Cancel, JobStepContext Context);

        /// <summary>Decision expected after the failure of a blocking subtask.</summary>
        public TaskCompletionSource<AppUser>? Decision { get; set; }

        /// <summary>
        ///     "Continue anyway" and "Retry" do not both pass: under this lock, one takes the decision, the other the retry, and
        ///     a decision already taken (the rest resumes) no longer allows retrying (otherwise the same steps would run twice).
        /// </summary>
        public Lock DecisionGate { get; } = new();

        /// <summary>Takes the retry ("Retry"): false if another is running; null if the expected decision has just been taken.</summary>
        public bool? TryStartRetry(bool needsDecision)
        {
            lock (DecisionGate)
            {
                if (needsDecision && Decision is not { Task.IsCompleted: false })
                    return null;
                return Interlocked.CompareExchange(ref Retrying, 1, 0) == 0;
            }
        }

        /// <summary>Takes the decision ("Continue anyway"): false if a retry is running; null if the decision is already taken.</summary>
        public bool? TryDecide(TaskCompletionSource<AppUser> decision, AppUser by)
        {
            lock (DecisionGate)
            {
                if (Retrying != 0)
                    return false;
                return decision.TrySetResult(by) ? true : null;
            }
        }

        /// <summary>Interrupted for lack of an answer from a person within the configured maximum wait.</summary>
        public bool WaitTimedOut { get; set; }

        /// <summary>Retried step running (1): only one at a time, "continue anyway" waits for its outcome.</summary>
        public int Retrying;

        /// <summary>Last retry started ("Retry" of a step or subtask): awaited when it is only writing its end.</summary>
        public Task Replay { get; set; } = Task.CompletedTask;

        /// <summary>Expected decision lifted by a step retried successfully (not by "continue anyway").</summary>
        public bool ClearedByRetry { get; set; }

        /// <summary>Rights of the person who started (or resumed) the job, taken from their request; null: started without a person.</summary>
        public EffectiveAccessDto? Launcher { get; set; }

        /// <summary>Adds lines (last <paramref name="max" /> kept); true on the first output of the step.</summary>
        public bool Append(int index, IReadOnlyList<string> lines, int max)
        {
            var first = false;
            var output = _Outputs.GetOrAdd(index, _ =>
            {
                first = true;
                return [];
            });
            lock (output)
            {
                output.AddRange(lines);
                if (output.Count > max)
                    output.RemoveRange(0, output.Count - max);
            }

            return first;
        }

        /// <summary>Adds an event to the step log; false (nothing added) if it repeats the last one or if the step reached its cap.</summary>
        public bool AddEvent(JobJournalEvent entry)
        {
            var events = _Events.GetOrAdd(entry.Step, _ => []);
            lock (events)
            {
                if (events.Count >= MaxEventsPerStep || JobJournalRules.IsRepeat(events, entry))
                    return false;
                events.Add(entry);
                return true;
            }
        }

        /// <summary>Resume: loads into memory the log already written (events, and outputs of which the last <paramref name="max" /> lines are kept).</summary>
        public void Seed(IReadOnlyDictionary<int, IReadOnlyList<JobJournalEvent>> events, IReadOnlyDictionary<int, IReadOnlyList<string>> outputs, int max)
        {
            foreach (var (index, stored) in events)
                _Events[index] = [.. JobJournalMerge.Events(stored, EventsOf(index), MaxEventsPerStep)];
            foreach (var (index, stored) in outputs)
                _Outputs[index] = [.. JobJournalMerge.Output(stored, OutputOf(index), max)];
        }

        public IReadOnlyList<JobJournalEvent> EventsOf(int index)
        {
            if (!_Events.TryGetValue(index, out var events))
                return [];
            lock (events)
                return [.. events];
        }

        public IReadOnlyList<string> OutputOf(int index)
        {
            if (!_Outputs.TryGetValue(index, out var output))
                return [];
            lock (output)
                return [.. output];
        }
    }
}
