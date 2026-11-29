using Godot;
using System.Runtime.CompilerServices;
using System.Reflection;
using System.Runtime.ExceptionServices;
using MegaCrit.Sts2.Core.CardSelection;
using MegaCrit.Sts2.Core.Entities.CardRewardAlternatives;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Cards;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.GodotExtensions;
using MegaCrit.Sts2.Core.Nodes.Relics;
using MegaCrit.Sts2.Core.Nodes.Rewards;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens;
using MegaCrit.Sts2.Core.Nodes.Screens.CardSelection;
using MegaCrit.Sts2.Core.Nodes.Screens.TreasureRoomRelic;
using MegaCrit.Sts2.Core.Rewards;
using Sts2Headless;

namespace AlphaDefectBridge;

public static partial class LiveDecisions
{
    private static readonly ConditionalWeakTable<RewardsSet,HashSet<Reward>> RewardAttempts=new();
    private static readonly Lazy<HashSet<string>> SafeRelics=new(()=>
    {
        var path=Path.Combine(Path.GetDirectoryName(typeof(LiveDecisions).Assembly.Location)!,"no_downside_relics.txt");
        return File.Exists(path)?File.ReadLines(path).Select(l=>l.Split('#')[0].Trim()).Where(l=>l.Length>0).ToHashSet(StringComparer.Ordinal):new(StringComparer.Ordinal);
    });

    private static void ResetObservationContext()
    {
        LiveObservationContext.Reset();
        LiveObservationContext.UsingPotion=LiveSelectionTracker.UsingPotion;
        var tree=Godot.Engine.GetMainLoop() as SceneTree;
        if(tree?.Root==null)return;
        // A reward card picker overlays its still-live parent rewards screen.
        var rewardScreen=FindAll<NRewardsScreen>(tree.Root).LastOrDefault(s=>!s.IsComplete);
        if(rewardScreen!=null && Member(rewardScreen,"_rewardsSet") is RewardsSet set)
        {
            LiveObservationContext.Rewards=set;
            var attempted=RewardAttempts.GetOrCreateValue(set);
            if(Member(rewardScreen,"_skippedRewardButtons") is IEnumerable<Control> skipped)
                foreach(var button in skipped.OfType<NRewardButton>())if(button.Reward!=null)attempted.Add(button.Reward);
            LiveObservationContext.AttemptedRewards=attempted;
        }
    }

    private static bool TrySelection(Node? screen,Player p,out Decision? d)
    {
        d=null;
        if(TrySpecialSelection(screen,out d))return true;
        if(screen is NCardRewardSelectionScreen rewards)
        {
            d=CardRewards(rewards,p);
            return true;
        }
        if(screen is NCardGridSelectionScreen grid)
        {
            d=GridSelection(grid,p);
            return true;
        }
        if(screen is NChooseACardSelectionScreen choose)
        {
            var cards=(Member(choose,"_cards") as IReadOnlyList<CardModel>) ?? Array.Empty<CardModel>();
            bool canSkip=Member(choose,"_canSkip") is true;
            var prefs=LiveSelectionTracker.CurrentPreferences;
            SetSelection(cards,Array.Empty<CardModel>(),prefs,canSkip?0:1,1,canSkip,"FromChooseACardScreen");
            d=new Decision(DecisionKind.CardSelect){Context="选择一张牌"};
            foreach(var card in cards)
            {
                var h=FindAll<NCardHolder>(choose).FirstOrDefault(x=>ReferenceEquals(x.CardModel,card)&&HolderReady(x));
                if(h!=null)d.Add(ActionKind.SelectCard,"选 "+card.Title,()=>h.EmitSignal(NCardHolder.SignalName.Pressed,h),a:card);
            }
            if(canSkip && Member(choose,"_skipButton") is NClickableControl {IsEnabled:true} skip && Visible(skip))
                d.Add(ActionKind.ConfirmSelection,"跳过",()=>skip.ForceClick());
            return true;
        }
        if(screen is NChooseARelicSelection relics)
        {
            d=new Decision(DecisionKind.Treasure){Context="选择遗物"};
            foreach(var h in FindAll<NRelicBasicHolder>(relics).Where(h=>h.IsEnabled&&Visible(h)&&h.Relic?.Model!=null))
                d.Add(ActionKind.PickRelic,"拿 "+h.Relic.Model.Title.GetFormattedText(),()=>h.ForceClick(),a:h.Relic.Model);
            var skip=relics.GetNodeOrNull<NClickableControl>("SkipButton");
            if(skip is {IsEnabled:true}&&Visible(skip))d.Add(ActionKind.SkipRelic,"跳过",()=>skip.ForceClick());
            return true;
        }
        return false;
    }

    private static bool HolderReady(NCardHolder h)=>Visible(h)&&h.Hitbox.IsEnabled;
    private static IReadOnlyList<CardModel> Cards(object? value)=>value is IEnumerable<CardModel> cards?cards.ToList():Array.Empty<CardModel>();

    private static void SetSelection(IReadOnlyList<CardModel> cards,IReadOnlyList<CardModel> selected,CardSelectorPrefs? prefs,
        int fallbackMin,int fallbackMax,bool fallbackCancel,string method)
    {
        var info=LiveSelectionTracker.CurrentInfo;
        if(info==null)info=new SelectInfo(prefs?.Prompt?.LocTable,prefs?.Prompt?.LocEntryKey,method,null);
        LiveObservationContext.Selection=new PendingCardChoice(cards,prefs?.MinSelect??fallbackMin,prefs?.MaxSelect??fallbackMax,
            prefs?.Cancelable??fallbackCancel,info);
        LiveObservationContext.SelectedIndices=cards.Select((c,i)=>(c,i)).Where(x=>selected.Contains(x.c)).Select(x=>x.i).ToArray();
    }

    private static Decision GridSelection(NCardGridSelectionScreen screen,Player p)
    {
        var view=ReadGridSelection(screen);
        var cards=view.Cards;
        var selected=view.Selected;
        var prefs=view.Preferences;
        bool upgrade=view.Upgrade;
        SetSelection(cards,selected,prefs,1,1,false,view.Method);
        var d=new Decision(DecisionKind.CardSelect){Context=upgrade?"选择升级的牌":"选择卡牌",Selected=selected.Count};
        var preview=FindAll<NConfirmButton>(screen).FirstOrDefault(b=>b.IsEnabled&&Visible(b));
        bool previewVisible=new[]{"%UpgradeSinglePreviewContainer","%UpgradeMultiPreviewContainer","%PreviewContainer"}
            .Any(path=>screen.GetNodeOrNull<Control>(path) is {Visible:true});
        if(!previewVisible)
        {
            var grid=Member(screen,"_grid") as NCardGrid ?? FindAll<NCardGrid>(screen).FirstOrDefault();
            if(grid!=null && !grid.IsAnimatingOut && Member(grid,"_cardsAnimatingOutForSetCards") is not true)
                foreach(var card in cards)
                {
                    if(selected.Contains(card))continue;
                    if(screen is NCombatPileCardSelectScreen)
                    {
                        // Combat-pile grids are virtualized. All SortedCards are legal visible-to-player options,
                        // including rows currently outside the viewport; dispatch the same UI card-click handler.
                        if(grid.CurrentlyDisplayedCardHolders.Any(HolderReady))
                            d.Add(ActionKind.SelectCard,"选 "+card.Title,()=>ClickCombatPileCard(screen,card),a:card);
                        continue;
                    }
                    var h=FindAll<NGridCardHolder>(screen).FirstOrDefault(x=>ReferenceEquals(x.CardModel,card)&&HolderReady(x));
                    if(h!=null)d.Add(ActionKind.SelectCard,"选 "+card.Title,
                        ()=>grid.EmitSignal(NCardGrid.SignalName.HolderPressed,h),a:card,b:upgrade?Observation.UpgradedCopy(card):null);
                }
        }
        if(preview!=null)d.Add(ActionKind.ConfirmSelection,"确认选择",()=>preview.ForceClick());
        var close=screen.GetNodeOrNull<NBackButton>("%Close");
        // Match upstream: do not repeatedly open/cancel smith selections.
        if(!upgrade&&selected.Count==0&&close is {IsEnabled:true}&&Visible(close))d.Add(ActionKind.Leave,"取消选择",()=>close.ForceClick());
        return d;
    }

    private sealed record GridSelectionView(IReadOnlyList<CardModel> Cards,IReadOnlyList<CardModel> Selected,
        CardSelectorPrefs? Preferences,bool Upgrade,string Method);

    // Kept independent of Godot native calls so the real field adapter can be regression-tested.
    private static GridSelectionView ReadGridSelection(NCardGridSelectionScreen screen)
    {
        bool combatPile=screen is NCombatPileCardSelectScreen;
        // v0.114.0 intentionally leaves NCombatPileCardSelectScreen._cards empty. Its filtered,
        // sorted live pile is stored by NCardGrid; CurrentlyDisplayedCards would omit virtualized rows.
        var cards=combatPile
            ? Cards((Member(screen,"_grid") as NCardGrid)?.SortedCards)
            : Cards(Member(screen,"_cards"));
        var selected=Cards(Member(screen,"_selectedCards")).Where(cards.Contains).ToList();
        var prefs=Member(screen,"_prefs") is CardSelectorPrefs pr ? pr : LiveSelectionTracker.CurrentPreferences;
        bool upgrade=screen.GetType().Name.Contains("Upgrade");
        return new GridSelectionView(cards,selected,prefs,upgrade,
            combatPile?"FromCombatPile":upgrade?"FromDeckForUpgrade":"FromDeck");
    }

    private static void ClickCombatPileCard(NCardGridSelectionScreen screen,CardModel card)
    {
        var view=ReadGridSelection(screen);
        if(!view.Cards.Contains(card)||view.Selected.Contains(card))
            throw new InvalidOperationException("选牌列表已变化，请重新计算下一步");
        var method=screen.GetType().GetMethod("OnCardClicked",BindingFlags.Instance|BindingFlags.NonPublic,
            binder:null,types:[typeof(CardModel)],modifiers:null)
            ??throw new MissingMethodException(screen.GetType().FullName,"OnCardClicked");
        try { method.Invoke(screen,[card]); }
        catch(TargetInvocationException ex)when(ex.InnerException!=null)
        { ExceptionDispatchInfo.Capture(ex.InnerException).Throw(); throw; }
    }

    private static Decision HandSelection(NPlayerHand hand,Player p)
    {
        var selected=Cards(Member(hand,"_selectedCards"));
        var prefs=Member(hand,"_prefs") is CardSelectorPrefs pr ? pr : LiveSelectionTracker.CurrentPreferences;
        var filter=Member(hand,"_currentSelectionFilter") as Func<CardModel,bool>;
        var cards=p.PlayerCombatState!.Hand.Cards.Where(c=>filter?.Invoke(c)??true).ToList();
        foreach(var c in selected)if(!cards.Contains(c))cards.Add(c);
        bool upgrade=hand.CurrentMode==NPlayerHand.Mode.UpgradeSelect;
        SetSelection(cards,selected,prefs,1,1,false,upgrade?"FromHandForUpgrade":"FromHand");
        var d=new Decision(DecisionKind.CardSelect){Context="从手牌中选择",Selected=selected.Count};
        foreach(var card in cards)
        {
            if(selected.Contains(card))continue;
            var h=hand.ActiveHolders.FirstOrDefault(x=>ReferenceEquals(x.CardModel,card)&&HolderReady(x));
            if(h!=null)d.Add(ActionKind.SelectCard,"选 "+card.Title,()=>h.EmitSignal(NCardHolder.SignalName.Pressed,h),
                a:card,b:upgrade?Observation.UpgradedCopy(card):null);
        }
        var confirm=hand.GetNodeOrNull<NConfirmButton>("%SelectModeConfirmButton");
        if(confirm is {IsEnabled:true}&&Visible(confirm))d.Add(ActionKind.ConfirmSelection,"确认选择",()=>confirm.ForceClick());
        return d;
    }

    private static Decision CardRewards(NCardRewardSelectionScreen screen,Player p)
    {
        var d=new Decision(DecisionKind.CardReward){Context="选择卡牌奖励"};
        var options=Member(screen,"_options") as IReadOnlyList<CardCreationResult>;
        var alternatives=Member(screen,"_extraOptions") as IReadOnlyList<CardRewardAlternative>;
        var set=LiveObservationContext.Rewards;
        if(set!=null)
        {
            var current=set.Rewards.OfType<CardReward>().FirstOrDefault(r=>options!=null&&r.Cards.Any(c=>options.Any(o=>ReferenceEquals(o.Card,c))));
            LiveObservationContext.ActiveReward=current;
            foreach(var r in set.Rewards.Where(r=>!r.SuccessfullySelected&&!ReferenceEquals(r,current)&&LiveObservationContext.AttemptedRewards?.Contains(r)!=true))
            {
                d.Shown.Add((r,Zone.Offer,0));
                if(r is CardReward cr)ShowRewardCards(d,set,cr);
            }
        }
        foreach(var option in options??Array.Empty<CardCreationResult>())
        {
            var card=option.Card;
            var h=FindAll<NCardHolder>(screen).FirstOrDefault(x=>ReferenceEquals(x.CardModel,card)&&HolderReady(x));
            if(h!=null)d.Add(ActionKind.PickCardReward,"拿 "+card.Title,()=>h.EmitSignal(NCardHolder.SignalName.Pressed,h),a:card);
        }
        var buttons=FindAll<NCardRewardAlternativeButton>(screen).ToList();
        if(alternatives!=null)
            for(int i=0;i<alternatives.Count&&i<buttons.Count;i++)
            {
                var button=buttons[i];var alt=alternatives[i];
                if(button.IsEnabled&&Visible(button))d.Add(ActionKind.CardRewardAlt,alt.OptionId,()=>button.ForceClick(),key:Vocab.Alt(alt.OptionId));
            }
        return d;
    }

    private static bool TryRewards(Node? node,Player p,out Decision? d)
    {
        d=null;
        if(node is not NRewardsScreen screen)return false;
        var set=Member(screen,"_rewardsSet") as RewardsSet;
        LiveObservationContext.Rewards=set;
        d=new Decision(DecisionKind.Rewards){Context="领取奖励"};
        var buttons=FindAll<NRewardButton>(screen).Where(b=>b.IsEnabled&&Visible(b)&&b.Reward!=null).ToList();
        var available=buttons.Where(b=>!b.Reward!.SuccessfullySelected&&LiveObservationContext.AttemptedRewards?.Contains(b.Reward)!=true).ToList();
        // Training auto-claims these before asking the network. Keep the same boundary in the visible client.
        var forced=available.FirstOrDefault(b=>b.Reward is GoldReward)
            ??available.FirstOrDefault(b=>b.Reward is RelicReward {ParentRewardSet:null,Relic:{ } relic}&&SafeRelics.Value.Contains(relic.Id.Entry));
        if(forced!=null)
        {
            NavigationOnly=true;
            d.Add(ActionKind.TakeReward,"领取 "+RewardLabel(forced.Reward!),()=>TakeReward(forced,set),a:forced.Reward);
            return true;
        }
        foreach(var button in available)
        {
            var b=button;var r=b.Reward!;
            if(r.SuccessfullySelected||r is PotionReward&&!p.HasOpenPotionSlots)continue;
            d.Add(ActionKind.TakeReward,"领取 "+RewardLabel(r),()=>TakeReward(b,set),a:r);
            if(r is CardReward cr&&set!=null)ShowRewardCards(d,set,cr);
        }
        AddProceed(d,screen);
        bool needsPotionSpace=!p.HasOpenPotionSlots&&set?.Rewards.Any(r=>r is PotionReward&&!r.SuccessfullySelected
            &&LiveObservationContext.AttemptedRewards?.Contains(r)!=true)==true;
        // With no rewards left, Continue is a pure UI transition. A full potion belt is different:
        // keeping the current potions versus discarding one for a new reward is a real policy decision.
        if(NavigationOnly&&!needsPotionSpace)return true;
        if(needsPotionSpace)NavigationOnly=false;
        if(d.Choices.Count==0&&!needsPotionSpace)return true;
        AddPotions(d,p);
        if(needsPotionSpace)
        {
            AddDiscards(d,p);
            foreach(var reward in set!.Rewards.OfType<PotionReward>().Where(r=>!r.SuccessfullySelected))d.Shown.Add((reward,Zone.Offer,0));
        }
        return true;
    }
    private static void TakeReward(NRewardButton button,RewardsSet? set)
    {
        if(set!=null&&button.Reward!=null)RewardAttempts.GetOrCreateValue(set).Add(button.Reward);
        button.ForceClick();
    }
    private static void ShowRewardCards(Decision d,RewardsSet set,CardReward reward)
    {
        var zone=Observation.RewardZone(set,reward);
        foreach(var c in reward.Cards)d.Shown.Add((c,zone,0));
    }
    private static string RewardLabel(Reward r)=>r switch
    { GoldReward g=>$"金币 {g.Amount}",PotionReward p=>"药水 "+p.Potion?.Title.GetFormattedText(),RelicReward x=>"遗物 "+x.Relic?.Title.GetFormattedText(),CardReward=>"卡牌",_=>r.GetType().Name };

    private static Decision Treasure(Node root,Player p)
    {
        var d=new Decision(DecisionKind.Treasure){Context="宝箱"};
        var room=FindAll<NTreasureRoom>(root).FirstOrDefault(Visible);
        if(room==null)return d;
        var holders=FindAll<NTreasureRoomRelicHolder>(room).Where(h=>h.IsEnabled&&Visible(h)&&h.Relic?.Model!=null).ToList();
        if(holders.Count==1 && SafeRelics.Value.Contains(holders[0].Relic.Model.Id.Entry))
        {
            var only=holders[0];
            NavigationOnly=true;
            d.Add(ActionKind.PickRelic,"拿 "+only.Relic.Model.Title.GetFormattedText(),()=>only.ForceClick(),a:only.Relic.Model);
            return d;
        }
        foreach(var h in holders)
            d.Add(ActionKind.PickRelic,"拿 "+h.Relic.Model.Title.GetFormattedText(),()=>h.ForceClick(),a:h.Relic.Model);
        if(d.Choices.Count==0 && Member(room,"_chestButton") is NClickableControl {IsEnabled:true} chest && Visible(chest))
        {
            NavigationOnly=true;
            d.Add(ActionKind.Leave,"打开宝箱",()=>chest.ForceClick());
            return d;
        }
        var proceed=room.ProceedButton;
        if(proceed.IsEnabled&&Visible(proceed))
        {
            bool skip=d.Choices.Any(c=>c.Kind==ActionKind.PickRelic);
            if(d.Choices.Count==0)NavigationOnly=true;
            d.Add(skip?ActionKind.SkipRelic:ActionKind.Leave,skip?"跳过遗物":"继续",()=>proceed.ForceClick());
        }
        if(!NavigationOnly)AddPotions(d,p);
        return d;
    }
}
