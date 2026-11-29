using MegaCrit.Sts2.Core.Events.Custom.CrystalSphereEvent;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Rewards;
using Sts2Headless;

namespace AlphaDefectBridge;

/// <summary>Visible UI metadata not stored directly in RunState. Reset and populate on every capture.</summary>
public static class LiveObservationContext
{
    public static PendingCardChoice? Selection { get; set; }
    public static IReadOnlyList<int> SelectedIndices { get; set; } = Array.Empty<int>();
    public static RewardsSet? Rewards { get; set; }
    public static Reward? ActiveReward { get; set; }
    public static IReadOnlySet<Reward>? AttemptedRewards { get; set; }
    public static CrystalSphereMinigame? CrystalSphere { get; set; }
    public static PotionModel? UsingPotion { get; set; }

    public static void Reset()
    {
        Selection = null;
        SelectedIndices = Array.Empty<int>();
        Rewards = null;
        ActiveReward = null;
        AttemptedRewards = null;
        CrystalSphere = null;
        UsingPotion = null;
    }
}
