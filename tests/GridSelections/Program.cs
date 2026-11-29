using System.Reflection;
using System.Runtime.CompilerServices;
using AlphaDefectBridge;
using MegaCrit.Sts2.Core.CardSelection;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Cards;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using MegaCrit.Sts2.Core.Nodes.Screens.CardSelection;

// The actual production adapter reads isolated instances of the actual UI classes.
// No Godot engine/native calls, current run, saves or copied selection implementation.
const BindingFlags StaticPrivate = BindingFlags.Static | BindingFlags.NonPublic;
var read = typeof(LiveDecisions).GetMethod("ReadGridSelection", StaticPrivate)!;
var setSelection = typeof(LiveDecisions).GetMethod("SetSelection", StaticPrivate)!;
int checks=0;
void Check(bool yes,string message) {checks++;if(!yes)throw new Exception(message);}
T Empty<T>() where T:class
{
    var value=(T)RuntimeHelpers.GetUninitializedObject(typeof(T));
    GC.SuppressFinalize(value); // Uninitialized Godot objects have no native handles to dispose.
    return value;
}
CardModel Card(string name)=>(CardModel)RuntimeHelpers.GetUninitializedObject(
    typeof(CardModel).Assembly.GetType("MegaCrit.Sts2.Core.Models.Cards."+name,true)!);
void SetField(object instance,string name,object? value)
{
    for(var t=instance.GetType();t!=null;t=t.BaseType)
        if(t.GetField(name,BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public|BindingFlags.DeclaredOnly) is { } field)
        {field.SetValue(instance,value);return;}
    throw new MissingFieldException(instance.GetType().FullName,name);
}
object View(NCardGridSelectionScreen screen)=>read.Invoke(null,[screen])!;
T Property<T>(object view,string name)=>(T)view.GetType().GetProperty(name)!.GetValue(view)!;

var eye=Card("GoForTheEyes");
var defend=Card("DefendDefect");
var strike=Card("StrikeDefect");
var source=Card("Hologram");
var screen=Empty<NCombatPileCardSelectScreen>();
var grid=Empty<NCardGrid>();
SetField(screen,"_grid",grid);
SetField(screen,"_cards",Array.Empty<CardModel>()); // Actual NCombatPileCardSelectScreen.Create contract.
SetField(screen,"_selectedCards",new HashSet<CardModel>());
SetField(grid,"_cards",new List<CardModel>{eye,defend,strike});
SetField(grid,"_cardRows",new List<List<NGridCardHolder>>()); // No materialized rows: virtualization must not hide legal choices.
var prefs=new CardSelectorPrefs(new LocString("cards","HOLOGRAM.selectPrompt"),1,2)
{RequireManualConfirmation=true};
SetField(screen,"_prefs",prefs);
var view=View(screen);
var cards=Property<IReadOnlyList<CardModel>>(view,"Cards");
Check(cards.Count==3&&ReferenceEquals(cards[0],eye)&&ReferenceEquals(cards[2],strike),"Hologram must read live grid even when inherited _cards is empty");
Check(Property<string>(view,"Method")=="FromCombatPile","combat pile fallback must not encode a deck selection");
Check(!Property<bool>(view,"Upgrade"),"ordinary combat pile is not an upgrade selector");

// A filter can change the grid without changing the inherited field. Never reintroduce excluded cards.
SetField(screen,"_cards",new List<CardModel>{eye,defend,strike});
SetField(grid,"_cards",new List<CardModel>{strike,eye});
SetField(screen,"_selectedCards",new HashSet<CardModel>{eye,defend});
view=View(screen);
cards=Property<IReadOnlyList<CardModel>>(view,"Cards");
var selected=Property<IReadOnlyList<CardModel>>(view,"Selected");
Check(cards.SequenceEqual(new[]{strike,eye}),"live sorted/filtered grid order must win over stale inherited cards");
Check(selected.Count==1&&ReferenceEquals(selected[0],eye),"selected cards removed by a pile update must not survive the snapshot");
var captured=Property<CardSelectorPrefs>(view,"Preferences");
Check(captured.MinSelect==1&&captured.MaxSelect==2&&captured.RequireManualConfirmation,"selection limits and confirmation contract must be preserved");

// Feed the real metadata tracker, then the real encoding-context setter.
var started=typeof(LiveSelectionTracker).GetMethod("SelectionStarted",StaticPrivate)!;
object?[] startedArgs=[new object[]{prefs,source},typeof(SelectionSourceFixture).GetMethod("FromCombatPile")!,null];
started.Invoke(null,startedArgs);
setSelection.Invoke(null,[cards,selected,captured,1,1,false,Property<string>(view,"Method")]);
var pending=LiveObservationContext.Selection!;
Check(pending.Options.SequenceEqual(cards)&&pending.Min==1&&pending.Max==2,"encoder context must receive actual options and min/max");
Check(LiveObservationContext.SelectedIndices.SequenceEqual(new[]{1}),"selected indices must refer to the filtered grid order");
Check(pending.Info?.Method=="FromCombatPile"&&ReferenceEquals(pending.Info.Source,source),"Hologram source and actual selector method must survive");
Check(pending.Info?.PromptTable=="cards"&&pending.Info.PromptKey=="HOLOGRAM.selectPrompt","visible selection prompt must survive");
LiveSelectionTracker.Reset();LiveObservationContext.Reset();

SetField(grid,"_cards",new List<CardModel>());
Check(Property<IReadOnlyList<CardModel>>(View(screen),"Cards").Count==0,"empty actual grid must not fall back to stale options");
var ordinary=Empty<NSimpleCardSelectScreen>();
SetField(ordinary,"_cards",new List<CardModel>{defend});
SetField(ordinary,"_selectedCards",new HashSet<CardModel>());
SetField(ordinary,"_prefs",prefs);
Check(Property<IReadOnlyList<CardModel>>(View(ordinary),"Cards").Single()==defend,"ordinary static-card selectors must keep existing behavior");
Console.WriteLine($"Grid-selection regressions passed: {checks} assertions (actual production adapter and game UI fields).");

static class SelectionSourceFixture
{
    public static void FromCombatPile(CardSelectorPrefs prefs,AbstractModel source)=>throw new NotSupportedException();
}
