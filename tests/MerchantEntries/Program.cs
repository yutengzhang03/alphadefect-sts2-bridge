using System.Reflection;
using System.Runtime.CompilerServices;
using AlphaDefectBridge;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Models;

// Call the production merchant resolver using isolated objects of the actual game types.
// No game process, player state, saves, purchases, Godot native calls, or copied resolver is used.
const BindingFlags nonPublicStatic = BindingFlags.NonPublic | BindingFlags.Static;
var resolve = typeof(LiveDecisions).GetMethod("TryGetEntryObject", nonPublicStatic)
    ?? throw new Exception("Production merchant resolver was not found");
int assertions = 0;
void Check(bool condition, string message)
{
    assertions++;
    if (!condition) throw new Exception(message);
}
T Empty<T>() where T:class => (T)RuntimeHelpers.GetUninitializedObject(typeof(T));
T Model<T>(string fullName) where T:AbstractModel => (T)RuntimeHelpers.GetUninitializedObject(
    typeof(AbstractModel).Assembly.GetType(fullName, throwOnError:true)!);
void Set(object instance, string name, object? value) => instance.GetType()
    .GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)!
    .GetSetMethod(nonPublic:true)!.Invoke(instance, [value]);
void ClearPurchasedSlot(MerchantEntry entry) => entry.GetType()
    .GetMethod("ClearAfterPurchase", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(entry, null);
object? Resolve(MerchantEntry? entry, bool expected, string scenario)
{
    object?[] args = [entry, null];
    bool accepted = (bool)resolve.Invoke(null, args)!;
    Check(accepted == expected, scenario + ": wrong availability");
    Check(expected ? args[1] != null : args[1] == null, scenario + ": invalid/missing observation object");
    return args[1];
}

Resolve(null, false, "null slot");

var cardEntry = Empty<MerchantCardEntry>();
Check(!cardEntry.IsStocked && cardEntry.CreationResult == null, "sold card fixture must have no creation result");
Resolve(cardEntry, false, "sold/unpopulated card slot");
var thunder = Model<CardModel>("MegaCrit.Sts2.Core.Models.Cards.Thunder");
Set(cardEntry, nameof(MerchantCardEntry.CreationResult), new CardCreationResult(thunder));
Check(ReferenceEquals(Resolve(cardEntry, true, "stocked Thunder"), thunder), "stocked card must resolve to the actual card");
ClearPurchasedSlot(cardEntry); // Actual game's purchase cleanup, the exact reported crash trigger.
Check(!cardEntry.IsStocked && cardEntry.CreationResult == null, "purchase must clear CreationResult");
Resolve(cardEntry, false, "Thunder immediately after purchase");
Set(cardEntry, nameof(MerchantCardEntry.CreationResult), new CardCreationResult(null!));
Check(cardEntry.IsStocked, "transient fixture must report stocked but contain no card");
Resolve(cardEntry, false, "restocking result with null underlying card");
var restocked = Model<CardModel>("MegaCrit.Sts2.Core.Models.Cards.Thunder");
Set(cardEntry, nameof(MerchantCardEntry.CreationResult), new CardCreationResult(restocked));
Check(ReferenceEquals(Resolve(cardEntry, true, "restocked card"), restocked), "restocking must expose the new object, not the purchased one");

var relicEntry = Empty<MerchantRelicEntry>();
Resolve(relicEntry, false, "empty relic slot");
var relic = Model<RelicModel>("MegaCrit.Sts2.Core.Models.Relics.Anchor");
Set(relicEntry, nameof(MerchantRelicEntry.Model), relic);
Check(ReferenceEquals(Resolve(relicEntry, true, "stocked relic"), relic), "relic entry must expose the relic model");
ClearPurchasedSlot(relicEntry);
Resolve(relicEntry, false, "relic after purchase");

var potionEntry = Empty<MerchantPotionEntry>();
Resolve(potionEntry, false, "empty potion slot");
var potion = Model<PotionModel>("MegaCrit.Sts2.Core.Models.Potions.BlockPotion");
Set(potionEntry, nameof(MerchantPotionEntry.Model), potion);
Check(ReferenceEquals(Resolve(potionEntry, true, "stocked potion"), potion), "potion entry must expose the potion model");
ClearPurchasedSlot(potionEntry);
Resolve(potionEntry, false, "potion after purchase");

var removal = Empty<MerchantCardRemovalEntry>();
Check(ReferenceEquals(Resolve(removal, true, "available card removal"), removal), "only removal entries may represent themselves");
removal.SetUsed();
Resolve(removal, false, "used card removal");
Resolve(new UnknownMerchantEntry(), false, "unknown merchant type must not become a fake product");

Console.WriteLine($"Merchant-entry regressions passed: {assertions} assertions (actual production helper and game cleanup methods).");

sealed class UnknownMerchantEntry() : MerchantEntry(null!)
{
    public override bool IsStocked => throw new Exception("Unknown product must be rejected without inspecting game state");
    public override void CalcCost() => throw new NotSupportedException();
    protected override Task<(bool,int)> OnTryPurchaseInternal(MerchantInventory? inventory,bool ignoreCost) => throw new NotSupportedException();
    protected override void ClearAfterPurchase() => throw new NotSupportedException();
    protected override void RestockAfterPurchase(MerchantInventory? inventory) => throw new NotSupportedException();
}
