using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Helpers.Server;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Spt.Config;
using SPTarkov.Server.Core.Models.Spt.Mod;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Models.Utils;
using SPTarkov.Server.Core.Services.Modding.Custom;
using SPTarkov.Server.Core.Utils;

namespace Flamethrower.Server;

public record ModMetadata : IModMetadata
{
    public string ModGuid { get; init; } = "com.hazeofdream.m2flamethrower";
    public string Name { get; init; } = "M2 Flamethrower";
    public string Author { get; init; } = "Haze_of_dream";
    public List<string>? Contributors { get; init; }
    public SemanticVersioning.Version Version { get; init; } = new("1.0.0");
    public SemanticVersioning.Range SptVersion { get; init; } = new("~5.0.0");
    public List<string>? Incompatibilities { get; init; }
    public Dictionary<string, SemanticVersioning.Range>? ModDependencies { get; init; }
    public string? Url { get; init; }
    public bool HasPrepatcher { get; init; } = false;
    public string License { get; init; } = "MIT";
}

[Injectable(InjectionType.Singleton)]
public class FlameConfigStore
{
    public FlameConfig Config { get; set; } = new();
}

[Injectable(TypePriority = OnLoadOrder.Preload + 20)]
public class FlameMod(
    CustomItemService customItemService,
    TemplateTable templateTable,
    TradersTable tradersTable,
    GlobalTable globalTable,
    PmcConfig pmcConfig,
    ItemConfig itemConfig,
    ModHelper modHelper,
    FlameConfigStore store,
    ISptLogger<FlameMod> logger) : IOnLoad
{
    // The client uses the same ids for the items, and the slot's name for the bone the tank hangs on.
    public static readonly MongoId Wand = new("67712f3c8e4b5a6d1f2c9b01");
    public static readonly MongoId Tank = new("67712f3c8e4b5a6d1f2c9b02");
    public const string TankSlot = "mod_tank";
    private static readonly MongoId TankSlotId = new("67712f3c8e4b5a6d1f2c9b03");
    private static readonly MongoId ChamberId = new("67712f3c8e4b5a6d1f2c9b04");
    private static readonly MongoId PresetId = new("67712f3c8e4b5a6d1f2c9b11");
    private static readonly MongoId PresetWand = new("67712f3c8e4b5a6d1f2c9b12");
    private static readonly MongoId PresetTank = new("67712f3c8e4b5a6d1f2c9b13");
    private static readonly MongoId Offer = new("67712f3c8e4b5a6d1f2c9b21");
    private static readonly MongoId OfferTank = new("67712f3c8e4b5a6d1f2c9b22");

    private static readonly MongoId Fn40Gl = new("5e81ebcd8e146c7080625e15");
    private static readonly MongoId GrenadeLauncher = new("5447bedf4bdc2d87278b4568");
    private static readonly MongoId MetalFuelTank = new("5d1b36a186f7742523398433");
    // Not under Fuel, or the hideout's generator would take it.
    private static readonly MongoId OtherBarter = new("590c745b86f7743cc433c5f2");
    private static readonly MongoId DefaultInventory = new("55d7217a4bdc2d86028b456d");
    private static readonly MongoId Roubles = new("5449016a4bdc2d6f028b456f");
    private const string SpecialWeaponsHandbook = "5b5f79eb86f77447ed5636b7";
    private const string OtherHandbook = "5b47574386f77428ca22b2f4";

    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        store.Config = LoadConfig();
        if (!CreateTank(store.Config) || !CreateWand(store.Config))
        {
            return Task.CompletedTask;
        }

        foreach (var slot in templateTable.Items[DefaultInventory].Properties?.Slots ?? [])
        {
            if (slot.Name is "FirstPrimaryWeapon" or "SecondPrimaryWeapon")
            {
                slot.Properties.Filters.FirstOrDefault()?.Filter.Add(Wand);
            }
        }

        // What the game shows and hands out when it needs a complete one.
        globalTable.ItemPresets[PresetId] = new Preset
        {
            Id = PresetId,
            Type = "Preset",
            ChangeWeaponName = false,
            Name = "m2_flamethrower_default",
            Parent = PresetWand,
            Items = CreateItems(PresetWand, PresetTank),
            Encyclopedia = Wand,
        };
        AddToTrader(store.Config.Items);
        return Task.CompletedTask;
    }

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    // config.json is written on first start rather than shipped, so updates keep the user's settings.
    private FlameConfig LoadConfig()
    {
        var folder = modHelper.GetAbsolutePathToModFolder(Assembly.GetExecutingAssembly());
        var path = System.IO.Path.Combine(folder, "config.json");
        try
        {
            if (File.Exists(path))
            {
                var config = Clamp(modHelper.GetJsonDataFromFile<FlameConfig>(folder, "config.json") ?? new FlameConfig());
                AddNewSettings(path);
                return config;
            }

            File.WriteAllText(path, JsonSerializer.Serialize(new FlameConfig(), Indented));
        }
        catch (Exception ex)
        {
            logger.Warning($"[M2 Flamethrower] Could not read config.json, using defaults: {ex.Message}");
        }

        return new FlameConfig();
    }

    // A config.json from an older version gets what it lacks, and is otherwise left alone.
    private void AddNewSettings(string path)
    {
        try
        {
            var file = JsonNode.Parse(File.ReadAllText(path), new JsonNodeOptions { PropertyNameCaseInsensitive = true })!.AsObject();
            if (AddMissing(file, JsonSerializer.SerializeToNode(new FlameConfig())!.AsObject()))
            {
                File.WriteAllText(path, file.ToJsonString(Indented));
            }
        }
        catch (Exception ex)
        {
            logger.Warning($"[M2 Flamethrower] Could not add the new settings to config.json: {ex.Message}");
        }
    }

    private static bool AddMissing(JsonObject target, JsonObject defaults)
    {
        var isChanged = false;
        foreach (var (name, value) in defaults)
        {
            if (!target.TryGetPropertyValue(name, out var existing))
            {
                target[name] = value?.DeepClone();
                isChanged = true;
            }
            else if (existing is JsonObject section && value is JsonObject sectionDefaults)
            {
                isChanged |= AddMissing(section, sectionDefaults);
            }
        }

        return isChanged;
    }

    private static FlameConfig Clamp(FlameConfig config) => config with
    {
        Flames = config.Flames with
        {
            Range = Math.Clamp(config.Flames.Range, 5, 80),
            Speed = Math.Clamp(config.Flames.Speed, 10, 150),
            DamagePerSecond = Math.Clamp(config.Flames.DamagePerSecond, 0, 5000),
            BurnDamagePerSecond = Math.Clamp(config.Flames.BurnDamagePerSecond, 0, 1000),
            BurnSeconds = Math.Clamp(config.Flames.BurnSeconds, 0, 60),
            Bounces = Math.Clamp(config.Flames.Bounces, 0, 5),
            ReboundRange = Math.Clamp(config.Flames.ReboundRange, 0, 80),
            SurfaceBurnSeconds = Math.Clamp(config.Flames.SurfaceBurnSeconds, 0, 30),
            SelfDamage = Math.Clamp(config.Flames.SelfDamage, 0, 10),
            BotHearingRange = Math.Clamp(config.Flames.BotHearingRange, 0, 300),
        },
        Fuel = config.Fuel with
        {
            TankCapacity = Math.Clamp(config.Fuel.TankCapacity, 1, 10000),
            UsedPerSecond = Math.Clamp(config.Fuel.UsedPerSecond, 0, 1000),
            RefuelSeconds = Math.Clamp(config.Fuel.RefuelSeconds, 0, 60),
        },
        Heat = new HeatSettings
        {
            SecondsToOverheat = Math.Clamp(config.Heat.SecondsToOverheat, 0.5, 600),
            SecondsToCool = Math.Clamp(config.Heat.SecondsToCool, 0.5, 600),
        },
        Rupture = config.Rupture with
        {
            DamageToPuncture = Math.Clamp(config.Rupture.DamageToPuncture, 1, 100000),
            Radius = Math.Clamp(config.Rupture.Radius, 1, 20),
            Damage = Math.Clamp(config.Rupture.Damage, 0, 10000),
        },
        Items = config.Items with
        {
            WandWeight = Math.Clamp(config.Items.WandWeight, 0, 100),
            TankWeight = Math.Clamp(config.Items.TankWeight, 0, 100),
            PriceRoubles = Math.Max(1, config.Items.PriceRoubles),
            SpawnChance = Math.Clamp(config.Items.SpawnChance, 0, 100),
        },
    };

    private bool CreateTank(FlameConfig config) => Create(new NewItemFromCloneDetails
    {
        ItemTplToClone = MetalFuelTank,
        ParentId = OtherBarter,
        NewId = Tank,
        NewItemName = "item_flamethrower_m2_tank",
        OverrideProperties = new TemplateItemProperties
        {
            Width = 3,
            Height = 5,
            Weight = config.Items.TankWeight,
            MaxResource = config.Fuel.TankCapacity,
            Resource = config.Fuel.TankCapacity,
            Prefab = new Prefab { Path = "flamethrower/flamethrower_tank.bundle", Rcid = "" },
            BackgroundColor = "black",
            DiscardLimit = -1,
            CanSellOnRagfair = false,
        },
        Locales = new Dictionary<string, LocaleDetails>
        {
            ["en"] = new()
            {
                Name = "M2 Flamethrower fuel tanks",
                ShortName = "M2 tanks",
                Description = "The backpack half of an M2 flamethrower: two fuel tanks and a pressure tank on a carrying frame."
            }
        },
        HandbookParentId = OtherHandbook,
        HandbookPriceRoubles = Math.Max(1, config.Items.PriceRoubles / 3),
        AddToHandbook = true,
        AddToFleaPriceDb = false,
    });

    private bool CreateWand(FlameConfig config) => Create(new NewItemFromCloneDetails
    {
        ItemTplToClone = Fn40Gl,
        ParentId = GrenadeLauncher,
        NewId = Wand,
        NewItemName = "weapon_flamethrower_m2",
        OverrideProperties = new TemplateItemProperties
        {
            Width = 5,
            Height = 3,
            Weight = config.Items.WandWeight,
            Ergonomics = 25,
            Foldable = false,
            IsMountable = false,
            CanSellOnRagfair = false,
            Prefab = new Prefab { Path = "flamethrower/flamethrower_wand_container.bundle", Rcid = "" },
            // It takes no grenades. The game wants a weapon to have a chamber.
            Chambers = [CreateSlot("patron_in_weapon", ChamberId, [], isChamber: true)],
            Slots = [CreateSlot(TankSlot, TankSlotId, [Tank], isRequired: true)],
        },
        Locales = new Dictionary<string, LocaleDetails>
        {
            ["en"] = new()
            {
                Name = "M2 Flamethrower",
                ShortName = "M2 Flamethrower",
                Description = "The M2 flamethrower was an American, man-portable, backpack flamethrower that was used in World War II, the Korean War, and the Vietnam War. " +
                              "The M2 was the successor to the M1 and M1A1 flamethrowers. Although its burn time was around 7 seconds long, and the flames were effective around 20–40 meters, it was still a useful weapon. " +
                              "With the arrival of flamethrower tanks, the need for flamethrower-carrying infantrymen to expose themselves to enemy fire had been greatly reduced."
            }
        },
        HandbookParentId = SpecialWeaponsHandbook,
        HandbookPriceRoubles = config.Items.PriceRoubles,
        AddToHandbook = true,
        AddToFleaPriceDb = false,
    });

    private static Slot CreateSlot(string name, MongoId id, HashSet<MongoId> filter, bool isRequired = false, bool isChamber = false) => new()
    {
        Name = name,
        Id = id,
        Parent = Wand,
        Properties = new SlotProperties { Filters = [new SlotFilter { Filter = filter, Shift = 0 }] },
        Required = isRequired,
        IsPatronSlot = isChamber,
        MergeSlotWithChildren = false,
        Prototype = isChamber ? "55d4af244bdc2d962f8b4571" : "55d30c4c4bdc2db4468b457e",
    };

    private bool Create(NewItemFromCloneDetails details)
    {
        var result = customItemService.CreateItemFromClone(details);
        if (!result.Success)
        {
            logger.Error($"[M2 Flamethrower] Could not create {details.NewItemName}: {string.Join("; ", result.Errors ?? [])}");
            return false;
        }

        pmcConfig.GlobalLootBlacklist.Add(details.NewId);
        itemConfig.RewardItemBlacklist.Add(details.NewId);
        return true;
    }

    private static List<Item> CreateItems(MongoId wand, MongoId tank) =>
    [
        new Item { Id = wand, Template = Wand },
        new Item { Id = tank, Template = Tank, ParentId = wand.ToString(), SlotId = TankSlot },
    ];

    private void AddToTrader(ItemSettings settings)
    {
        if (string.IsNullOrWhiteSpace(settings.TraderId))
        {
            return;
        }

        if (!MongoId.IsValidMongoId(settings.TraderId) ||
            !tradersTable.TryGetValue(new MongoId(settings.TraderId), out var trader) || trader.Assort is not { } assort)
        {
            logger.Warning($"[M2 Flamethrower] Trader {settings.TraderId} not found, the flamethrower will not be sold");
            return;
        }

        assort.Items ??= [];
        assort.BarterScheme ??= new();
        assort.LoyalLevelItems ??= new();
        var items = CreateItems(Offer, OfferTank);
        items[0].ParentId = "hideout";
        items[0].SlotId = "hideout";
        items[0].Upd = new Upd { UnlimitedCount = true, StackObjectsCount = 9999999 };
        assort.Items.AddRange(items);
        assort.BarterScheme[Offer] = [[new BarterScheme { Count = settings.PriceRoubles, Template = Roubles }]];
        assort.LoyalLevelItems[Offer] = Math.Clamp(settings.TraderLoyaltyLevel, 1, 4);
    }
}

public record RefuelRequest : IRequestData
{
    [JsonPropertyName("tankId")]
    public string TankId { get; init; } = "";
}

/// <summary>Fuel by item id after refuelling.</summary>
public record RefuelResponse
{
    [JsonPropertyName("fuel")]
    public Dictionary<string, double> Fuel { get; init; } = new();
}

/// <summary>Fills a tank in the stash from the fuel cans in it. In a raid the game itself keeps track of the fuel.</summary>
[Injectable]
public class FuelService(ProfileHelper profileHelper, TemplateTable templates, FlameConfigStore store)
{
    public RefuelResponse Refuel(MongoId sessionId, string tankId)
    {
        var response = new RefuelResponse();
        var items = profileHelper.GetPmcProfile(sessionId)?.Inventory?.Items;
        var tank = items?.FirstOrDefault(item => item.Id.ToString() == tankId && item.Template == FlameMod.Tank);
        if (items == null || tank == null)
        {
            return response;
        }

        var fuel = GetFuel(tank);
        var cans = items.Where(item => store.Config.Fuel.FuelCans.Contains(item.Template.ToString()))
            .Select(item => (Item: item, Fuel: GetFuel(item))).Where(can => can.Fuel > 0).OrderBy(can => can.Fuel);
        foreach (var can in cans)
        {
            var moved = Math.Min(can.Fuel, store.Config.Fuel.TankCapacity - fuel);
            if (moved <= 0)
            {
                break;
            }

            fuel += moved;
            response.Fuel[can.Item.Id.ToString()] = SetFuel(can.Item, can.Fuel - moved);
        }

        response.Fuel[tankId] = SetFuel(tank, fuel);
        return response;
    }

    private double GetFuel(Item item) =>
        item.Upd?.Resource?.Value ?? templates.Items[item.Template].Properties?.MaxResource ?? 0;

    private static double SetFuel(Item item, double fuel)
    {
        item.Upd ??= new Upd();
        item.Upd.Resource = (item.Upd.Resource ?? new UpdResource()) with { Value = fuel };
        return fuel;
    }
}

[Injectable]
public class FlameRouter(JsonUtil jsonUtil, FlameConfigStore store, FuelService fuel) : StaticRouter(jsonUtil,
[
    new RouteAction<EmptyRequestData>("/flamethrower/config",
        (_, _, _, _, _) => new ValueTask<string>(jsonUtil.Serialize(store.Config, false) ?? "{}")),
    new RouteAction<RefuelRequest>("/flamethrower/refuel",
        (_, request, sessionId, _, _) => new ValueTask<string>(jsonUtil.Serialize(fuel.Refuel(sessionId, request.TankId), false) ?? "{}")),
]);
