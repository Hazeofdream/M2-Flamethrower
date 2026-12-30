using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using EFT;
using EFT.Communications;
using EFT.InventoryLogic;
using Il2CppInterop.Runtime.InteropTypes;
using SPTushonka.Common.Http;
using UnityEngine;

namespace Flamethrower.Client
{
    internal static class GameExtensions
    {
        private const string WandTemplate = "67712f3c8e4b5a6d1f2c9b01";
        private const string TankTemplate = "67712f3c8e4b5a6d1f2c9b02";

        /// <summary>Casts by the game's own type; C#'s "as" only sees the type an object was declared as.</summary>
        public static T As<T>(this Il2CppObjectBase value) where T : Il2CppObjectBase
        {
            return value != null && value.Pointer != IntPtr.Zero ? value.TryCast<T>() : null;
        }

        public static bool IsFlamethrower(this Item item) => item != null && item.TemplateId.ToString() == WandTemplate;

        public static bool IsTank(this Item item) => item != null && item.TemplateId.ToString() == TankTemplate;

        public static Transform FindDeep(this Transform root, string name)
        {
            if (root.name == name)
            {
                return root;
            }

            for (int i = 0; i < root.childCount; i++)
            {
                if (root.GetChild(i).FindDeep(name) is { } found)
                {
                    return found;
                }
            }

            return null;
        }
    }

    /// <summary>The fuel in the tanks of a flamethrower, and the cans it comes from.</summary>
    internal static class FuelTank
    {
        public static Item Find(Item flamethrower)
        {
            if (flamethrower.IsTank())
            {
                return flamethrower;
            }

            if (flamethrower.As<CompoundItem>() is { } wand)
            {
                foreach (Slot slot in wand.Slots)
                {
                    if (slot.ContainedItem.IsTank())
                    {
                        return slot.ContainedItem;
                    }
                }
            }

            return null;
        }

        public static float GetFuel(Item item) => item.As<BarterItem>()?.ResourceHolderComponent?.Value ?? 0f;

        public static void SetFuel(Item item, float fuel, bool refresh = true)
        {
            if (item.As<BarterItem>()?.ResourceHolderComponent is not { } resource)
            {
                return;
            }

            resource.Value = fuel;
            if (refresh)
            {
                item.RaiseRefreshEvent();
                item.CurrentAddress?.Container?.ParentItem?.RaiseRefreshEvent();
            }
        }

        /// <summary>The fuel cans you carry, the emptiest first.</summary>
        public static List<Item> FindCans(Player player)
        {
            var cans = new List<Item>();
            foreach (Item item in player.InventoryController.Inventory.Equipment.GetAllItems().ToArray())
            {
                if (IsCan(item) && GetFuel(item) > 0f)
                {
                    cans.Add(item);
                }
            }

            return cans.OrderBy(GetFuel).ToList();
        }

        private static bool IsCan(Item item) =>
            item != null && FlameSettings.Current.Fuel.FuelCans.Contains(item.TemplateId.ToString());

        /// <summary>Pours from the cans you carry until the tank is full.</summary>
        public static void Fill(Item tank, Player player)
        {
            float fuel = GetFuel(tank);
            foreach (Item can in FindCans(player))
            {
                float moved = Mathf.Min(GetFuel(can), FlameSettings.Current.Fuel.TankCapacity - fuel);
                if (moved <= 0f)
                {
                    break;
                }

                fuel += moved;
                SetFuel(can, GetFuel(can) - moved);
            }

            SetFuel(tank, fuel);
        }

        /// <summary>Outside of raids the server does it, from the cans in your stash.</summary>
        public static void FillInStash(Item tank, Inventory inventory)
        {
            float before = GetFuel(tank);
            string json = RequestHandler.PostJson("/flamethrower/refuel", JsonSerializer.Serialize(new { tankId = tank.Id.ToString() }));
            var response = JsonSerializer.Deserialize<RefuelResponse>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            foreach (Item item in inventory.GetPlayerItems().ToArray())
            {
                if (item != null && response.Fuel.TryGetValue(item.Id.ToString(), out float fuel))
                {
                    SetFuel(item, fuel);
                }
            }

            if (GetFuel(tank) <= before)
            {
                NotificationManager.DisplayWarningNotification(before >= FlameSettings.Current.Fuel.TankCapacity
                    ? "The tanks are full" : "There is no fuel can with fuel in your stash");
            }
        }

        private sealed class RefuelResponse
        {
            public Dictionary<string, float> Fuel { get; set; } = new();
        }
    }
}
