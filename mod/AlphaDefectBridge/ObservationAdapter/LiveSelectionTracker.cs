using System.Reflection;
using HarmonyLib;
using MegaCrit.Sts2.Core.CardSelection;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Models;
using Sts2Headless;

namespace AlphaDefectBridge;

/// <summary>
/// Watches public card-selection commands without replacing their tasks or UI.
/// The encoder needs their visible prompt and source, which are not always retained by UI nodes.
/// </summary>
public static class LiveSelectionTracker
{
    private sealed class Invocation
    {
        public required SelectInfo Info;
        public CardSelectorPrefs? Preferences;
        public Invocation? Parent;
        public bool Complete;
    }

    private static readonly object Gate = new();
    private static Invocation? _current;
    private static PotionModel? _potion;
    public static SelectInfo? CurrentInfo { get { lock (Gate) return _current?.Info; } }
    public static CardSelectorPrefs? CurrentPreferences { get { lock (Gate) return _current?.Preferences; } }
    public static PotionModel? UsingPotion { get { lock (Gate) return _potion; } }

    public static void Reset()
    {
        lock (Gate) { _current = null; _potion = null; }
    }

    public static void Install(Harmony harmony)
    {
        foreach (var method in typeof(CardSelectCmd).GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Where(m => !m.ContainsGenericParameters && typeof(Task).IsAssignableFrom(m.ReturnType)
                && (m.GetParameters().Any(p => p.ParameterType == typeof(CardSelectorPrefs)) || m.Name == "FromChooseACardScreen")))
        {
            harmony.Patch(method,
                prefix: new HarmonyMethod(typeof(LiveSelectionTracker), nameof(SelectionStarted)),
                postfix: new HarmonyMethod(typeof(LiveSelectionTracker), nameof(SelectionReturned)),
                finalizer: new HarmonyMethod(typeof(LiveSelectionTracker), nameof(SelectionFailed)));
        }
        harmony.Patch(AccessTools.Method(typeof(PotionModel), nameof(PotionModel.OnUseWrapper)),
            prefix: new HarmonyMethod(typeof(LiveSelectionTracker), nameof(PotionStarted)),
            postfix: new HarmonyMethod(typeof(LiveSelectionTracker), nameof(PotionReturned)));
    }

    private static void SelectionStarted(object[] __args, MethodBase __originalMethod, out Invocation __state)
    {
        var preferences = __args.FirstOrDefault(arg => arg is CardSelectorPrefs) as object;
        CardSelectorPrefs? prefs = preferences is CardSelectorPrefs p ? p : null;
        int sourceIndex = Array.FindIndex(__originalMethod.GetParameters(), p => p.Name == "source");
        var info = new SelectInfo(prefs?.Prompt?.LocTable, prefs?.Prompt?.LocEntryKey, __originalMethod.Name,
            __args.OfType<EnchantmentModel>().FirstOrDefault(),
            sourceIndex >= 0 && sourceIndex < __args.Length ? __args[sourceIndex] as AbstractModel : null);
        lock (Gate)
        {
            __state = new Invocation { Info = info, Preferences = prefs, Parent = _current };
            _current = __state;
        }
    }

    private static void SelectionReturned(object __result, Invocation __state)
    {
        if (__result is Task task)
            _ = task.ContinueWith(_ => Complete(__state), CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        else Complete(__state);
    }

    private static Exception? SelectionFailed(Exception? __exception, Invocation? __state)
    {
        if (__exception != null && __state != null) Complete(__state);
        return __exception;
    }

    private static void Complete(Invocation invocation)
    {
        lock (Gate)
        {
            invocation.Complete = true;
            while (_current is { Complete: true }) _current = _current.Parent;
        }
    }

    private static void PotionStarted(PotionModel __instance) { lock (Gate) _potion = __instance; }

    private static void PotionReturned(PotionModel __instance, Task __result)
    {
        _ = __result.ContinueWith(_ =>
        {
            lock (Gate) if (ReferenceEquals(_potion, __instance)) _potion = null;
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }
}
