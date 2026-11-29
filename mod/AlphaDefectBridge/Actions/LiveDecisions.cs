using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Potions;
using MegaCrit.Sts2.Core.Entities.RestSite;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Cards;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.Events;
using MegaCrit.Sts2.Core.Nodes.GodotExtensions;
using MegaCrit.Sts2.Core.Nodes.RestSite;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Nodes.Screens.Overlays;
using MegaCrit.Sts2.Core.Nodes.Screens.ScreenContext;
using MegaCrit.Sts2.Core.Nodes.Screens.PauseMenu;
using MegaCrit.Sts2.Core.Nodes.Screens.Settings;
using MegaCrit.Sts2.Core.Rewards;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using Sts2Headless;

namespace AlphaDefectBridge;

/// <summary>Real, visible client decisions. Every method is called on Godot's main thread.
/// No headless patches, simulated choices, RNG changes or save edits are used here.</summary>
public static partial class LiveDecisions
{
    public static bool IsSupportedCharacter(string id) => BridgeObservation.SupportsCharacter(id);
    public static RunState? CurrentRunState => RunManager.Instance.DebugOnlyGetState();
    public static bool NavigationOnly { get; private set; }
    public static bool SelectionActive { get; private set; }
    public static string LastScreen { get; private set; } = "";
    private static NMerchantRoom? _leavingShop;

    public static void ResetForNewRun()
    {
        _leavingShop = null;
        NavigationOnly = SelectionActive = false;
        LastScreen = "";
        RewardAttempts.Clear();
        LiveObservationContext.Reset();
    }

    public static bool TryCapture(out Decision decision, out string stateKey, out string status)
    {
        decision = new Decision(DecisionKind.Stuck);
        stateKey = "";
        NavigationOnly = SelectionActive = false;
        status = "等待进入单人对局";
        if (!RunManager.Instance.IsInProgress) return false;
        var state = CurrentRunState;
        var player = state == null ? null : LocalContext.GetMe(state);
        if (state == null || player == null) return false;
        if (state.Players.Count != 1) { status = "仅支持单人对局"; return false; }
        if (!IsSupportedCharacter(player.Character.Id.Entry))
        { status = $"当前角色 {player.Character.Id.Entry} 暂无已发布模型，自动操作已停止"; return false; }
        if (player.Creature.IsDead || state.IsGameOver) { status = "本局已经结束"; return false; }
        var tree = Godot.Engine.GetMainLoop() as SceneTree;
        if (tree?.Root == null) return false;
        var root = tree.Root;
        if (tree.Paused || FindAll<NPauseMenu>(root).Any(Visible) || FindAll<NSettingsScreen>(root).Any(Visible))
        { status = "游戏暂停或设置菜单已打开"; return false; }
        if (NModalContainer.Instance?.OpenModal is { } modal)
        { status = "请先处理游戏提示：" + modal.GetType().Name; return false; }
        var overlay = NOverlayStack.Instance?.Peek();
        LastScreen = overlay?.GetType().Name ?? state.CurrentRoom?.GetType().Name ?? "";
        ResetObservationContext();

        // Terminal rewards remain on the overlay stack while the map is displayed above them.
        // The active, visible map takes precedence; a map merely inspected during combat never does.
        if (!CombatManager.Instance.IsInProgress && NMapScreen.Instance is { IsOpen: true } activeMap
            && Visible(activeMap) && ActiveScreenContext.Instance.IsCurrent(activeMap))
        {
            LastScreen = nameof(NMapScreen);
            LiveObservationContext.Reset();
            LiveObservationContext.UsingPotion = LiveSelectionTracker.UsingPotion;
            decision = Map(activeMap, player);
            overlay = null;
        }
        // A genuine selection takes precedence over a running card/effect task.
        else if (TrySelection(overlay as Node, player, out var selection))
        {
            decision = selection!;
            SelectionActive = true;
        }
        else if (overlay != null && TryRewards(overlay as Node, player, out var reward))
            decision = reward!;
        else if (overlay != null)
        {
            status = "等待关闭界面：" + LastScreen;
            return false;
        }
        else if (NPlayerHand.Instance is { IsInCardSelection: true } hand)
        {
            decision = HandSelection(hand, player);
            SelectionActive = true;
        }
        else if (CombatManager.Instance.IsInProgress)
        {
            if (NMapScreen.Instance?.IsOpen == true)
            { status = "请关闭地图后继续战斗"; return false; }
            var uiHand = NPlayerHand.Instance;
            if (player.PlayerCombatState?.Phase != PlayerTurnPhase.Play || CombatManager.Instance.PlayerActionsDisabled
                || uiHand == null || uiHand.InCardPlay || uiHand.CurrentMode != NPlayerHand.Mode.Play)
            { status = "等待动画或敌人回合"; return false; }
            decision = Combat(player);
        }
        else if (NMapScreen.Instance is { IsOpen: true } map)
            decision = Map(map, player);
        else if (state.CurrentRoom is EventRoom && NEventRoom.Instance is { } ev)
            decision = TryFakeMerchant(ev,player) ?? Event(ev, player);
        else if (state.CurrentRoom is RestSiteRoom && NRestSiteRoom.Instance is { } rest)
            decision = Rest(rest, player);
        else if (state.CurrentRoom is MerchantRoom && NMerchantRoom.Instance is { } shop)
            decision = Shop(shop, player);
        else if (state.CurrentRoom is TreasureRoom)
            decision = Treasure(root, player);
        else
        {
            status = "等待可操作局面：" + LastScreen;
            return false;
        }
        if (decision.Kind == DecisionKind.Stuck || decision.Choices.Count == 0)
        { status = "等待界面就绪：" + LastScreen; return false; }
        if (NavigationOnly && decision.Choices.Count != 1)
        { status = "界面过渡状态尚未稳定"; return false; }
        stateKey = Fingerprint(state, player, decision, overlay);
        status = decision.Context.Length > 0 ? decision.Context : decision.Kind.ToString();
        return true;
    }

    private static Decision Combat(Player p)
    {
        var pcs = p.PlayerCombatState!;
        var cs = p.Creature.CombatState!;
        var d = new Decision(DecisionKind.Combat) { Context = $"第 {pcs.TurnNumber} 回合" };
        var targets = new List<Creature?> { null };
        targets.AddRange(cs.Creatures.Where(c => c.IsAlive));
        // Match RunSession.CombatDecision candidate order and targeting checks.
        foreach (var card in PileType.Hand.GetPile(p).Cards)
        {
            if (!card.CanPlay(out _, out _)) continue;
            foreach (var target in targets)
            {
                if (!card.CanPlayTargeting(target)) continue;
                var c = card; var t = target;
                d.Add(ActionKind.PlayCard, "出 " + c.Title + TargetLabel(t),
                    () => { if(!c.TryManualPlay(t))throw new InvalidOperationException("卡牌或目标已变化，请重新计算下一步"); }, a:c, b:t);
            }
        }
        foreach (var potion in UsablePotions(p, true))
            foreach (var target in targets)
                if (potion.IsValidTarget(target))
                {
                    var pot = potion; var t = target;
                    d.Add(ActionKind.UsePotion, "用 " + pot.Title.GetFormattedText() + TargetLabel(t), () => pot.EnqueueManualUse(t), a:pot,b:t);
                }
        d.Add(ActionKind.EndTurn, "结束回合", () => { PlayerCmd.EndTurn(p, canBackOut:false); });
        return d;
    }

    private static string TargetLabel(Creature? t) => t == null ? "" : t.IsPlayer ? " → 自己"
        : " → " + (t.Monster?.Title.GetFormattedText() ?? (t.IsPet ? "召唤物" : "目标"));
    private static IEnumerable<PotionModel> UsablePotions(Player p, bool combat) =>
        p.CanUseOrRemovePotions && !p.Creature.IsDead
            ? p.Potions.Where(x => !x.IsQueued && x.PassesCustomUsabilityCheck &&
                (x.Usage == PotionUsage.AnyTime || combat && x.Usage == PotionUsage.CombatOnly))
            : Enumerable.Empty<PotionModel>();
    private static void AddPotions(Decision d, Player p)
    {
        foreach (var potion in UsablePotions(p, false))
            if (potion.IsValidTarget(null) || potion.IsValidTarget(p.Creature))
            {
                var x = potion;
                d.Add(ActionKind.UsePotion, "用 " + x.Title.GetFormattedText(), () => x.EnqueueManualUse(null), a:x);
            }
    }
    private static void AddDiscards(Decision d, Player p)
    {
        if (!p.CanUseOrRemovePotions) return;
        for (int i=0; i<p.PotionSlots.Count; i++)
            if (p.PotionSlots[i] is { IsQueued:false } pot)
            {
                var slot=(uint)i;
                d.Add(ActionKind.DiscardPotion,"丢弃 "+pot.Title.GetFormattedText(),
                    () => RunManager.Instance.ActionQueueSynchronizer.RequestEnqueue(new DiscardPotionGameAction(p,slot,CombatManager.Instance.IsInProgress)), a:pot);
            }
    }

    private static Decision Map(NMapScreen screen, Player p)
    {
        var d=new Decision(DecisionKind.Map) { Context="选择路线" };
        if(!screen.IsTravelEnabled)return d;
        foreach(var node in FindAll<NMapPoint>(screen).Where(n=>n.State==MapPointState.Travelable && Visible(n) && n.Point!=null).OrderBy(n=>n.Point!.coord.col))
        {
            var n=node; var point=n.Point!;
            d.Add(ActionKind.MapMove,$"前往 ({point.coord.col},{point.coord.row}) {point.PointType}",()=>screen.OnMapPointSelectedLocally(n),a:point);
        }
        if(!NavigationOnly)AddPotions(d,p);
        return d;
    }
    private static Decision Event(NEventRoom room, Player p)
    {
        var d=new Decision(DecisionKind.Event) { Context="事件选择" };
        foreach(var button in FindAll<NEventOptionButton>(room).Where(b=>Visible(b) && b.IsEnabled && !b.Option.IsLocked))
        {
            var b=button; var opt=b.Option;
            if(opt.TextKey=="TRIAL.pages.REJECT.options.DOUBLE_DOWN") continue;
            d.Add(ActionKind.EventOption,opt.Title.GetFormattedText(),()=>b.ForceClick(),a:opt,b:HoverObject(opt));
        }
        if(d.Choices.Count==0)
        {
            var dialogue=FindAll<Node>(room).Select(n=>n.GetNodeOrNull<NClickableControl>("%DialogueHitbox"))
                .FirstOrDefault(b=>b!=null && b.IsEnabled && Visible(b));
            if(dialogue!=null) { NavigationOnly=true; d.Add(ActionKind.Leave,"继续对话",()=>dialogue.ForceClick()); }
            else AddProceed(d,room);
        }
        if(NavigationOnly)return d;
        AddPotions(d,p);
        return d;
    }
    private static object? HoverObject(MegaCrit.Sts2.Core.Events.EventOption opt)
    {
        if(opt.HoverTips==null) return null;
        foreach(var tip in opt.HoverTips)
        {
            object? m=tip is MegaCrit.Sts2.Core.HoverTips.CardHoverTip ct ? ct.Card
                : tip is MegaCrit.Sts2.Core.HoverTips.HoverTip ht ? ht.CanonicalModel : null;
            if(m is CardModel or PotionModel || m is RelicModel r && r.Id!=opt.Relic?.Id) return m;
        }
        return null;
    }
    private static Decision Rest(NRestSiteRoom room,Player p)
    {
        var d=new Decision(DecisionKind.RestSite) { Context="休息处" };
        var buttons=FindAll<NRestSiteButton>(room).Where(b=>Visible(b)&&b.IsEnabled&&b.Option.IsEnabled).ToList();
        bool canSmith=buttons.Any(b=>b.Option is SmithRestSiteOption);
        foreach(var button in buttons)
        {
            if(button.Option is HealRestSiteOption && canSmith && RunSession.RestHealInfo(p) is { actual:0,extra:0 }) continue;
            var b=button;
            d.Add(ActionKind.RestOption,b.Option.Title.GetFormattedText(),()=>b.ForceClick(),a:b.Option);
        }
        AddProceed(d,room);
        if(NavigationOnly)return d;
        AddPotions(d,p);
        return d;
    }
    private static Decision Shop(NMerchantRoom room,Player p)
    {
        var d=new Decision(DecisionKind.Shop) { Context=$"商店：{p.Gold} 金币" };
        if(ReferenceEquals(_leavingShop,room))
        {
            AddProceed(d,room);
            return d;
        }
        if(room.Inventory?.IsOpen!=true)
        {
            NavigationOnly=true;
            d.Add(ActionKind.Leave,"打开商店",()=>room.OpenInventory());
            return d;
        }
        var inv=RunManager.Instance.MerchantSynchronizer.GetLocalInventory();
        if(inv==null)return d;
        foreach(var e in inv.AllEntries)
        {
            if(!TryGetEntryObject(e,out var obj))continue;
            if(!e.EnoughGold) {d.Locked.Add((obj,e.Cost));continue;}
            if(e is MerchantPotionEntry && !p.HasOpenPotionSlots) {d.Shown.Add((obj,Zone.Offer,e.Cost));continue;}
            var entry=e;
            d.Add(ActionKind.Buy,$"购买 {EntryLabel(obj)} ({e.Cost})",()=>{RunManager.Instance.MerchantSynchronizer.PurchaseLocalEntry(entry);},a:obj,f0:e.Cost);
        }
        d.Add(ActionKind.Leave,"离开商店",()=>
        {
            _leavingShop=room;
            var back=FindAll<NBackButton>(room).FirstOrDefault(b=>b.IsEnabled&&Visible(b));
            back?.ForceClick();
            if(room.ProceedButton.IsEnabled)room.ProceedButton.ForceClick();
        });
        AddPotions(d,p);
        if(!p.HasOpenPotionSlots && inv.AllEntries.Any(e=>e is MerchantPotionEntry && TryGetEntryObject(e,out _) && e.EnoughGold))AddDiscards(d,p);
        return d;
    }
    /// <summary>Resolve only stocked, concrete products. Purchased slots remain in AllEntries,
    /// but the game clears their CreationResult/Model; unknown or transient empty slots are not actions.</summary>
    private static bool TryGetEntryObject(MerchantEntry? entry,[NotNullWhen(true)] out object? model)
    {
        model=null;
        if(entry is not (MerchantCardEntry or MerchantRelicEntry or MerchantPotionEntry or MerchantCardRemovalEntry))return false;
        if(entry is MerchantCardRemovalEntry {Used:true} || !entry.IsStocked)return false;
        model=entry switch
        {
            MerchantCardEntry {CreationResult:{Card:{ } card}}=>card,
            MerchantRelicEntry {Model:{ } relic}=>relic,
            MerchantPotionEntry {Model:{ } potion}=>potion,
            MerchantCardRemovalEntry removal=>removal,
            _=>null,
        };
        return model!=null;
    }
    private static string EntryLabel(object model)=>model switch
    {
        AbstractModel m=>m.Id.Entry,
        MerchantCardRemovalEntry=>"删牌",
        _=>throw new InvalidOperationException("商店商品类型尚不支持"),
    };

    private static void AddProceed(Decision d,Node node)
    {
        var btn=FindAll<NProceedButton>(node).FirstOrDefault(b=>b.IsEnabled&&Visible(b));
        if(btn==null)return;
        if(d.Choices.Count==0)NavigationOnly=true;
        d.Add(ActionKind.Leave,"继续",()=>btn.ForceClick());
    }
    private static IEnumerable<T> FindAll<T>(Node root) where T:Node
    {
        if(root is T t)yield return t;
        foreach(var child in root.GetChildren())foreach(var found in FindAll<T>(child))yield return found;
    }
    private static bool Visible(Node? n)=>n!=null && GodotObject.IsInstanceValid(n) && n is CanvasItem c && c.IsVisibleInTree();
    private static object? Member(object? obj,string name)
    {
        if(obj==null)return null;
        for(var t=obj.GetType();t!=null;t=t.BaseType)
        {
            const BindingFlags flags=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.DeclaredOnly;
            if(t.GetField(name,flags) is { } f)return f.GetValue(obj);
            if(t.GetProperty(name,flags) is { } p && p.GetIndexParameters().Length==0)return p.GetValue(obj);
        }
        return null;
    }
    private static string Fingerprint(RunState state,Player p,Decision d,object? overlay)
    {
        var b=new StringBuilder();
        b.Append(RuntimeHelpers.GetHashCode(state)).Append('|').Append(p.Character.Id.Entry).Append('|').Append(state.TotalFloor).Append('|').Append(d.Kind)
         .Append('|').Append(overlay==null?0:RuntimeHelpers.GetHashCode(overlay)).Append('|').Append(d.Selected).Append('|').Append(p.Gold);
        b.Append('|').Append(p.Creature.CurrentHp).Append('|').Append(p.Creature.Block);
        if(p.PlayerCombatState is { } pcs)
        {
            b.Append('|').Append(pcs.TurnNumber).Append('|').Append(pcs.Energy).Append('|').Append(pcs.Stars).Append('|').Append(pcs.Phase);
            foreach(var card in pcs.Hand.Cards)
            {
                b.Append('|').Append(RuntimeHelpers.GetHashCode(card)).Append(':').Append(card.CurrentUpgradeLevel)
                    .Append(':').Append(card.EnergyCost.GetWithModifiers(CostModifiers.All)).Append(':').Append(card.GetStarCostWithModifiers());
                foreach(var variable in card.DynamicVars.OrderBy(v=>v.Key,StringComparer.Ordinal))
                    b.Append(':').Append(variable.Key).Append('=').Append(variable.Value.BaseValue);
            }
            b.Append("|piles:").Append(pcs.DrawPile.Cards.Count).Append(',').Append(pcs.DiscardPile.Cards.Count)
                .Append(',').Append(pcs.ExhaustPile.Cards.Count);
            // Role-specific public resources can change while the hand/energy remain unchanged.
            b.Append("|orbSlots:").Append(pcs.OrbQueue.Capacity);
            foreach(var orb in pcs.OrbQueue.Orbs)b.Append('|').Append(orb.Id.Entry).Append(':').Append(orb.PassiveVal).Append(':').Append(orb.EvokeVal);
            b.Append("|arrows:");
            foreach(var arrow in pcs.Arrows)b.Append(arrow.Status).Append(',');
            b.Append("|history:").Append(CombatManager.Instance.History.Entries.Count());
        }
        if(p.Creature.CombatState is { } cs)
            foreach(var c in cs.Creatures)
            {
                b.Append('|').Append(RuntimeHelpers.GetHashCode(c)).Append(':').Append(c.CurrentHp).Append('/').Append(c.MaxHp).Append(':').Append(c.Block);
                foreach(var power in c.Powers)b.Append(':').Append(power.Id.Entry).Append('=').Append(power.Amount);
            }
        if(LiveObservationContext.Selection is { } selection)
            b.Append('|').Append(selection.Info?.Method).Append('|').Append(selection.Info?.PromptTable)
                .Append(':').Append(selection.Info?.PromptKey).Append(':').Append(CandidateIdentity(selection.Info?.Source));
        foreach(var potion in p.PotionSlots)b.Append('|').Append(potion?.Id.Entry??"empty").Append(':').Append(potion?.IsQueued);
        foreach(var choice in d.Choices)b.Append('|').Append(choice.Kind).Append(':').Append(choice.Label).Append(':')
            .Append(choice.A==null?0:RuntimeHelpers.GetHashCode(choice.A)).Append(':').Append(CandidateIdentity(choice.B));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(b.ToString())));
    }
    // Upgrade previews are intentionally fresh copies on each observation; their object address is not a state change.
    private static string CandidateIdentity(object? value)=>value switch
    {null=>"",CardModel c=>$"{c.Id.Entry}+{c.CurrentUpgradeLevel}",AbstractModel m=>m.Id.Entry,_=>RuntimeHelpers.GetHashCode(value).ToString()};
}
