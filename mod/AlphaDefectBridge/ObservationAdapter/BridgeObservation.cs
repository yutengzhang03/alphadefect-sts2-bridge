using HarmonyLib;
using MegaCrit.Sts2.Core.Runs;
using Sts2Headless;

namespace AlphaDefectBridge;

/// <summary>Builds each released character policy's observation from a visible single-player game.</summary>
public static class BridgeObservation
{
    // Kept for callers explicitly handling the original Ironclad deployment.
    public const int Format = 28;
    private static bool _initialized;

    // Verified against the fixed upstream release manifests in deployment/character_models.json.
    // Do not use the engine's current per-character defaults: Ironclad now defaults to 29,
    // while the published checkpoint was trained on 28.
    private static readonly IReadOnlyDictionary<string, (int Format, string DisplayName)> CharacterPolicies =
        new Dictionary<string, (int, string)>(StringComparer.Ordinal)
        {
            ["IRONCLAD"] = (28, "铁甲战士"),
            ["SILENT"] = (23, "静默猎手"),
            ["DEFECT"] = (19, "故障机器人"),
            ["REGENT"] = (20, "储君"),
            ["NECROBINDER"] = (28, "亡灵契约师"),
            ["FOOL"] = (27, "愚者"),
        };

    public static bool SupportsCharacter(string character) => CharacterPolicies.ContainsKey(character);

    public static int FormatFor(string character) => CharacterPolicies.TryGetValue(character, out var policy)
        ? policy.Format : throw new NotSupportedException($"No released AlphaDefect policy is configured for {character}.");

    public static string DisplayNameFor(string character) => CharacterPolicies.TryGetValue(character, out var policy)
        ? policy.DisplayName : character;

    public static void Initialize(string vocabPath, Harmony harmony)
    {
        if (_initialized) return;
        if (!File.Exists(vocabPath)) throw new FileNotFoundException("AlphaDefect vocabulary is missing.", vocabPath);
        Vocab.Load(vocabPath);
        if (Vocab.Count < 2557) throw new InvalidDataException($"Unexpected AlphaDefect vocabulary: {Vocab.Count} entries.");
        // v0.114 previews include HP-loss hooks; the encoder handles these itself.
        // This patch only changes calls made inside its thread-local preview scope.
        Observation.RawPreview.Install(harmony);
        // Track only publicly revealed top-of-deck positions. No random outcomes are inspected.
        Observation.DrawTop.Install(harmony);
        LiveSelectionTracker.Install(harmony);
        _initialized = true;
    }

    public static byte[] Encode(RunState state, Decision decision, int steps = 0, bool victory = false)
    {
        if (!_initialized) throw new InvalidOperationException("Initialize the AlphaDefect observation adapter first.");
        if (state.Players.Count != 1) throw new NotSupportedException("AlphaDefect bridge currently supports single-player only.");
        int format = FormatFor(state.Players[0].Character.Id.Entry);
        if (decision.Choices.Count == 0) throw new InvalidOperationException("Cannot infer a decision with no legal candidates.");
        RunSession.State = state;
        Observation.FormatOverride = format;
        Observation.RouteSummary = true;
        Observation.Privileged = false;
        Observation.FutureContent = false;
        Observation.Oracle = false;
        Observation.Stage = Observation.BossPrev = Observation.BossNext = 0;
        var frame = Observation.Build(new RunSession { Steps = steps, IsVictory = victory }, decision, labels: true);
        if (frame.Header[0] != format || frame.NumCands != decision.Choices.Count)
            throw new InvalidDataException("Observation format or legal-candidate count changed during capture.");
        return frame.Serialize();
    }
}
