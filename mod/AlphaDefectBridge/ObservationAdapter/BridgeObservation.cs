using HarmonyLib;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.Runs;
using Sts2Headless;

namespace AlphaDefectBridge;

/// <summary>Builds the exact published format-28 observation from a visible single-player game.</summary>
public static class BridgeObservation
{
    public const int Format = 28;
    private static bool _initialized;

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
        if (state.Players[0].Character is not Ironclad) throw new NotSupportedException("The installed policy is for Ironclad only.");
        if (decision.Choices.Count == 0) throw new InvalidOperationException("Cannot infer a decision with no legal candidates.");
        RunSession.State = state;
        Observation.FormatOverride = Format;
        Observation.RouteSummary = true;
        Observation.Privileged = false;
        Observation.FutureContent = false;
        Observation.Oracle = false;
        Observation.Stage = Observation.BossPrev = Observation.BossNext = 0;
        var frame = Observation.Build(new RunSession { Steps = steps, IsVictory = victory }, decision, labels: true);
        if (frame.Header[0] != Format || frame.NumCands != decision.Choices.Count)
            throw new InvalidDataException("Observation format or legal-candidate count changed during capture.");
        return frame.Serialize();
    }
}
