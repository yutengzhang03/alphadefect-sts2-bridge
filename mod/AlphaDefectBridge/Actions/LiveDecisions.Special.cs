using Godot;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Events.Custom.CrystalSphereEvent;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Events;
using MegaCrit.Sts2.Core.Nodes.Cards;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.Events.Custom;
using MegaCrit.Sts2.Core.Nodes.Events.Custom.CrystalSphere;
using MegaCrit.Sts2.Core.Nodes.GodotExtensions;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens.CardSelection;
using MegaCrit.Sts2.Core.Runs;
using Sts2Headless;

namespace AlphaDefectBridge;

public static partial class LiveDecisions
{
    private static NFakeMerchant? _leavingFakeMerchant;
    private static bool TrySpecialSelection(Node? screen,out Decision? d)
    {
        d=null;
        if(screen is NChooseABundleSelectionScreen bundle)
        {
            d=BundleSelection(bundle);
            return true;
        }
        if(screen is NCrystalSphereScreen sphere)
        {
            d=CrystalSphere(sphere);
            return true;
        }
        return false;
    }

    private static Decision BundleSelection(NChooseABundleSelectionScreen screen)
    {
        var d=new Decision(DecisionKind.Bundle){Context="选择卡包"};
        var bundles=Member(screen,"_bundles") as IReadOnlyList<IReadOnlyList<CardModel>>;
        if(bundles==null)return d;
        if(screen.GetNodeOrNull<Control>("%BundlePreviewContainer")?.Visible==true)
        {
            var confirm=screen.GetNodeOrNull<NConfirmButton>("%Confirm");
            if(confirm is {IsEnabled:true}&&Visible(confirm))
            {
                NavigationOnly=true;
                d.Add(ActionKind.ConfirmSelection,"确认卡包",()=>confirm.ForceClick());
            }
            return d;
        }
        var nodes=FindAll<NCardBundle>(screen).Where(Visible).ToList();
        for(int i=0;i<bundles.Count;i++)
        {
            int index=i;var cards=bundles[i];
            foreach(var card in cards)d.Shown.Add((card,i==0?Zone.Pack1:Zone.Pack2,0));
            var node=nodes.FirstOrDefault(n=>ReferenceEquals(n.Bundle,cards))??nodes.ElementAtOrDefault(i);
            if(node==null||!node.Hitbox.IsEnabled)continue;
            d.Add(ActionKind.PickBundle,"选择卡包 "+(i+1),()=>node.Hitbox.ForceClick(),a:cards.FirstOrDefault(),f0:index);
        }
        var skip=screen.GetNodeOrNull<NClickableControl>("%SkipButton");
        if(skip is {IsEnabled:true}&&Visible(skip))d.Add(ActionKind.Leave,"跳过卡包",()=>skip.ForceClick());
        return d;
    }

    private static Decision CrystalSphere(NCrystalSphereScreen screen)
    {
        var d=new Decision(DecisionKind.Minigame){Context="水晶球占卜"};
        if(Member(screen,"_entity") is not CrystalSphereMinigame game)return d;
        LiveObservationContext.CrystalSphere=game;
        if(game.IsFinished)
        {
            AddProceed(d,screen);
            return d;
        }
        var small=screen.GetNodeOrNull<NClickableControl>("%SmallDivinationButton");
        var big=screen.GetNodeOrNull<NClickableControl>("%BigDivinationButton");
        var cells=FindAll<NCrystalSphereCell>(screen).Where(c=>Visible(c)&&c.Entity.IsHidden&&c.IsEnabled)
            .OrderBy(c=>c.Entity.X).ThenBy(c=>c.Entity.Y);
        foreach(var cell in cells)
        {
            int x=cell.Entity.X,y=cell.Entity.Y;
            if(small is {IsEnabled:true}&&Visible(small))
                d.Add(ActionKind.MinigameCell,$"小 ({x},{y})",()=>
                {small.ForceClick();cell.EmitSignal(NClickableControl.SignalName.Released,cell);},f0:x,f1:y,f2:0);
            if(big is {IsEnabled:true}&&Visible(big))
                d.Add(ActionKind.MinigameCell,$"大 ({x},{y})",()=>
                {big.ForceClick();cell.EmitSignal(NClickableControl.SignalName.Released,cell);},f0:x,f1:y,f2:1);
        }
        return d;
    }

    private static Decision? TryFakeMerchant(NEventRoom room,Player player)
    {
        if(RunManager.Instance.EventSynchronizer.GetLocalEvent() is not FakeMerchant {StartedFight:false} model)return null;
        var ui=FindAll<NFakeMerchant>(room).FirstOrDefault(Visible);
        if(ui==null)return null;
        var d=new Decision(DecisionKind.Shop){Context=$"假商人：{player.Gold} 金币"};
        if(ReferenceEquals(_leavingFakeMerchant,ui))
        {
            AddProceed(d,ui);
            return d;
        }
        if(!ui.Inventory.IsOpen)
        {
            if(ui.MerchantButton.IsEnabled)
            {
                NavigationOnly=true;
                d.Add(ActionKind.Leave,"打开商店",()=>ui.MerchantButton.ForceClick());
            }
            return d;
        }
        var inv=model.Inventory;
        foreach(var e in inv.AllEntries)
        {
            if(!e.IsStocked)continue;
            var obj=EntryObject(e);
            if(!e.EnoughGold){d.Locked.Add((obj,e.Cost));continue;}
            var entry=e;
            // The fake merchant is an event-owned inventory, not the normal MerchantSynchronizer inventory.
            d.Add(ActionKind.Buy,$"购买 {EntryLabel(e)} ({e.Cost})",async()=>{await entry.OnTryPurchaseUnsynchronized(inv);},a:obj,f0:e.Cost);
        }
        d.Add(ActionKind.Leave,"离开假商人",()=>
        {
            _leavingFakeMerchant=ui;
            var back=FindAll<NBackButton>(ui).FirstOrDefault(b=>b.IsEnabled&&Visible(b));
            back?.ForceClick();
            var proceed=FindAll<NProceedButton>(ui).FirstOrDefault(b=>b.IsEnabled&&Visible(b));
            proceed?.ForceClick();
        });
        AddPotions(d,player);
        return d;
    }
}
