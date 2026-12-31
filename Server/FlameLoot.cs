using System.Reflection;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Helpers.Server;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Spt.Tables;

namespace Flamethrower.Server;

/// <summary>A place where a flamethrower can lie: metres, and degrees around each axis.</summary>
public record LootSpot
{
    public string Place { get; init; } = "";
    public float[] Position { get; init; } = [];
    public float[] Rotation { get; init; } = [];
}

/// <summary>Puts flamethrowers at the checkpoints and bases listed in loot.json.</summary>
[Injectable(TypePriority = OnLoadOrder.Preload + 21)]
public class FlameLoot(
    LocationTable locationTable,
    ModHelper modHelper,
    FlameConfigStore store,
    ISptLogger<FlameLoot> logger) : IOnLoad
{
    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        var chance = store.Config.Items.SpawnChance / 100;
        if (chance <= 0)
        {
            return Task.CompletedTask;
        }

        Dictionary<string, List<LootSpot>> maps;
        try
        {
            var folder = modHelper.GetAbsolutePathToModFolder(Assembly.GetExecutingAssembly());
            maps = modHelper.GetJsonDataFromFile<Dictionary<string, List<LootSpot>>>(folder, "loot.json") ?? [];
        }
        catch (Exception ex)
        {
            logger.Error($"[M2 Flamethrower] Could not read loot.json, none will spawn on maps: {ex.Message}");
            return Task.CompletedTask;
        }

        foreach (var (map, spots) in maps)
        {
            if (locationTable.GetLocation(map)?.LooseLoot is not { } looseLoot)
            {
                logger.Warning($"[M2 Flamethrower] Map {map} not found, none will spawn there");
                continue;
            }

            // Runs again for every raid. Rolled here, as some loot mods spawn every "always" point.
            looseLoot.AddTransformer(loot =>
            {
                if (loot != null)
                {
                    loot.Spawnpoints = [.. loot.Spawnpoints ?? [],
                        .. spots.Select((spot, i) => CreateSpawnpoint($"m2_flamethrower_{map}_{i}", spot)).Where(_ => Random.Shared.NextDouble() < chance)];
                }

                return loot;
            });
        }

        return Task.CompletedTask;
    }

    // "Always" points come on top of the map's usual loot.
    private static Spawnpoint CreateSpawnpoint(string id, LootSpot spot)
    {
        var wand = new SptLootItem
        {
            Id = new MongoId(), Template = FlameMod.Wand, ComposedKey = id, Upd = new Upd { StackObjectsCount = 1 }
        };
        var tank = new SptLootItem
        {
            Id = new MongoId(), Template = FlameMod.Tank, ParentId = wand.Id, SlotId = FlameMod.TankSlot, Upd = new Upd { StackObjectsCount = 1 }
        };
        return new Spawnpoint
        {
            LocationId = id,
            Probability = 1,
            Template = new SpawnpointTemplate
            {
                Id = id,
                IsContainer = false,
                UseGravity = false,
                RandomRotation = false,
                Position = ToVector(spot.Position),
                Rotation = ToVector(spot.Rotation),
                IsAlwaysSpawn = true,
                IsGroupPosition = false,
                GroupPositions = [],
                Root = wand.Id,
                Items = [wand, tank],
            },
            ItemDistribution = [new LooseLootItemDistribution { ComposedKey = new ComposedKey { Key = id }, RelativeProbability = 1 }],
        };
    }

    private static Vector3 ToVector(float[] values) => new() { X = values[0], Y = values[1], Z = values[2] };
}
