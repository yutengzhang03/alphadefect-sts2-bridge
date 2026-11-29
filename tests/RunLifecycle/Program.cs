using System.Reflection;
using AlphaDefectBridge;

// Exercise the real Entry controller's state transitions. No Godot engine, saves,
// game process, inference server, or copied implementation is used by this test.
var entry = typeof(Entry);
const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic;
var sync = entry.GetMethod("SynchronizeRunState", flags)!;
var belongs = entry.GetMethod("BelongsToRun", flags)!;
int assertions = 0;
object? Get(string name) => entry.GetField(name, flags)!.GetValue(null);
void Set(string name, object? value) => entry.GetField(name, flags)!.SetValue(null, value);
long Generation() => (long)Get("_runGeneration")!;
bool Update(object? state, bool active = true, bool cleanup = false, bool abandoned = false, bool ended = false) =>
    (bool)sync.Invoke(null, [state, active, cleanup, abandoned, ended])!;
void Check(bool condition, string message)
{
    assertions++;
    if (!condition) throw new Exception(message);
}
void AssertReset(string trigger)
{
    Check((int)Get("_steps")! == 0, trigger + " must reset displayed decisions");
    Check((int)Get("_stepBudget")! == 0 && !(bool)Get("_auto")! && !(bool)Get("_recommend")!, trigger + " must start paused");
    Check(Get("_pending") == null && Get("_reply") == null, trigger + " must detach stale inference and suggestions");
    Check((string)Get("_lastKey")! == "" && (string)Get("_lastExecutedKey")! == "" && (string)Get("_recommendedKey")! == "", trigger + " must clear state keys");
    Check((long)Get("_decisionId")! == 0 && (ulong)Get("_lastExecute")! == 0, trigger + " must clear action timing and numbering");
    Check((string)Get("_lastError")! == "", trigger + " must clear the previous run error");
}
void SeedProgress()
{
    Set("_steps", 137); Set("_stepBudget", 1); Set("_auto", true); Set("_recommend", true);
    Set("_lastKey", "old-state"); Set("_lastExecutedKey", "old-action"); Set("_recommendedKey", "old-suggestion");
    Set("_lastError", "old-error"); Set("_decisionId", 50L); Set("_lastExecute", 123UL);
    var replyType = entry.GetNestedType("PolicyReply", BindingFlags.NonPublic)!;
    Set("_reply", Activator.CreateInstance(replyType, nonPublic: true));
}
object Pending()
{
    var replyType = entry.GetNestedType("PolicyReply", BindingFlags.NonPublic)!;
    var source = Activator.CreateInstance(typeof(TaskCompletionSource<>).MakeGenericType(replyType))!;
    Set("_pending", source.GetType().GetProperty("Task")!.GetValue(source));
    return source;
}

var a = new RunMarker("same-seed");
var b = new RunMarker("same-seed");
Check(a == b && !ReferenceEquals(a, b), "fixture must share a seed but have distinct identities");
Check(!Update(null, active: false), "idle must not create a run");
Check(Update(a), "first run must be detected");
AssertReset("first run");
SeedProgress();
var oldPending = Pending();
long aGeneration = Generation();
long oldEpoch = (long)Get("_epoch")!;
Check(!Update(a), "same run must not reset on each frame, pause, or room transition");
Check((int)Get("_steps")! == 137 && (bool)Get("_auto")!, "same-run progress must survive");
Check(Get("_pending") != null, "same-run inference must not be detached");
Check(Update(b), "direct A -> B must reset even if no menu frame was observed");
AssertReset("same-seed replacement");
Check(Generation() > aGeneration && (long)Get("_epoch")! > oldEpoch, "run generations and cancellation epochs must advance");
Check(!(bool)belongs.Invoke(null, [a, aGeneration])!, "old action callback must not belong to the new run");
Check((bool)belongs.Invoke(null, [b, Generation()])!, "current action callback must remain valid");

Set("_steps", 9); Set("_auto", true);
oldPending.GetType().GetMethod("SetException", [typeof(Exception)])!.Invoke(oldPending, [new Exception("late old-run failure")]);
Check(Get("_pending") == null && (int)Get("_steps")! == 9 && (bool)Get("_auto")!, "late old inference must not mutate or pause the new run");

foreach (var trigger in new[] { "abandon", "cleanup", "game over", "leave to menu" })
{
    Update(new RunMarker(trigger)); SeedProgress(); Pending();
    Check(Update(new RunMarker(trigger), active: trigger != "leave to menu", cleanup: trigger == "cleanup",
        abandoned: trigger == "abandon", ended: trigger == "game over"), trigger + " must end the run");
    AssertReset(trigger);
    long generation = Generation();
    Check(!Update(null, active: false) && Generation() == generation, "idle frames must not repeatedly invalidate commands");
}

Update(a); Set("_decisionId", 1L);
string firstId = (string)entry.GetProperty("CurrentDecisionId", flags)!.GetValue(null)!;
long priorGeneration = Generation();
Update(null, active: false); Update(a); Set("_decisionId", 1L);
string nextId = (string)entry.GetProperty("CurrentDecisionId", flags)!.GetValue(null)!;
Check(firstId != nextId, "reused decision numbers must have different session-prefixed inference IDs");
Check(!(bool)belongs.Invoke(null, [a, priorGeneration])!, "even a reused object must invalidate old callbacks after exit");
Console.WriteLine($"PASS: {assertions} assertions; new run, same run, abandon, cleanup, menu, direct replacement and stale async work.");

sealed record RunMarker(string Seed);
