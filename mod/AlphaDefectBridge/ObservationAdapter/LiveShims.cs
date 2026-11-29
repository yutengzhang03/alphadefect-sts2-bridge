// Narrow live-game views for AlphaDefect's unchanged observation encoder.
// No headless bootstrap, fake UI, test selector, or game-rule replacement is installed.
using AlphaDefectBridge;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.RestSite;
using MegaCrit.Sts2.Core.Events.Custom.CrystalSphereEvent;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Rewards;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;

namespace Sts2Headless;

public sealed record SelectInfo(string? PromptTable, string? PromptKey, string Method,
    EnchantmentModel? Enchantment, AbstractModel? Source = null);

public sealed class PendingCardChoice(IReadOnlyList<CardModel> options, int min, int max,
    bool cancelable, SelectInfo? info = null)
{
    public IReadOnlyList<CardModel> Options { get; } = options;
    public int Min { get; } = min;
    public int Max { get; } = max;
    public bool Cancelable { get; } = cancelable;
    public SelectInfo? Info { get; } = info;
}

public static class AgentCardSelector
{
    public static PotionModel? UsingPotion => LiveObservationContext.UsingPotion ?? LiveSelectionTracker.UsingPotion;
}

public sealed class RunSession
{
    public static RunState State { get; internal set; } = null!;
    public PendingCardChoice? Selecting => LiveObservationContext.Selection;
    public IReadOnlyList<int> SelectedIndices => LiveObservationContext.SelectedIndices;
    public bool CombatOnly => false;
    public bool IsVictory { get; init; }
    public int Steps { get; init; }

    // Same calculation as the upstream engine: public rest-site preview only.
    internal static (int actual, int nominal, int extra) RestHealInfo(Player p)
    {
        int nominal = (int)HealRestSiteOption.GetHealAmount(p);
        int actual = Math.Clamp(nominal, 0, Math.Max(0, p.Creature.MaxHp - p.Creature.CurrentHp));
        int extra = 0;
        foreach (var m in p.RunState.IterateHookListeners(null))
        {
            int n = m.ModifyExtraRestSiteHealText(p, Array.Empty<MegaCrit.Sts2.Core.Localization.LocString>()).Count;
            if (n > 0 && m.ModifyRestSiteHealAmount(p.Creature, 100m) == 100m) extra += n;
        }
        return (actual, nominal, extra);
    }
}

public static class FakeScreens
{
    public static CrystalSphereMinigame? CrystalSphere => LiveObservationContext.CrystalSphere;
}

public sealed class PendingRewards(RewardsSet set, IReadOnlySet<Reward>? attempted)
{
    public RewardsSet Set { get; } = set;
    public List<Reward> Available => Set.Rewards
        .Where(r => !r.SuccessfullySelected && (attempted == null || !attempted.Contains(r)))
        .Where(r => r is not PotionReward || Set.Player.HasOpenPotionSlots).ToList();
}

public static class RewardsFlow
{
    public static PendingRewards? Pending => LiveObservationContext.Rewards is { } set
        && LiveObservationContext.ActiveReward == null ? new PendingRewards(set, ActiveAttempted) : null;
    public static RewardsSet? ActiveSet => LiveObservationContext.Rewards;
    public static Reward? ActiveChoice => LiveObservationContext.ActiveReward;
    public static IReadOnlySet<Reward>? ActiveAttempted => LiveObservationContext.AttemptedRewards;
    public static IEnumerable<Reward> Unclaimed(RewardsSet set, IReadOnlySet<Reward>? attempted, Reward? except) =>
        set.Rewards.Where(r => !r.SuccessfullySelected && r != except && (attempted == null || !attempted.Contains(r)));
}

public static class UiFlows
{
    public static int CombatsWon
    {
        get
        {
            var state = RunSession.State;
            int count = state.MapPointHistory.SelectMany(act => act).SelectMany(point => point.Rooms)
                .Count(room => room.RoomType is RoomType.Monster or RoomType.Elite or RoomType.Boss);
            if (CombatManager.Instance.IsInProgress && state.CurrentRoom is CombatRoom) count--;
            return Math.Max(0, count);
        }
    }
}

public static class RunSessionMap
{
    public static IEnumerable<MapPoint> Travelable(RunState s)
    {
        var map = s.Map;
        if (s.VisitedMapCoords.Count == 0) return new[] { map.StartingMapPoint };
        MapCoord last = s.VisitedMapCoords[^1];
        if (map.SecondBossMapPoint != null && last == map.BossMapPoint.coord) return new[] { map.SecondBossMapPoint };
        if (last.row == map.GetRowCount() - 1) return new[] { map.BossMapPoint };
        var point = map.GetPoint(last);
        return point == null ? new[] { map.StartingMapPoint } : MapTravel.GetTravelablePointsFrom(s, point);
    }
}
