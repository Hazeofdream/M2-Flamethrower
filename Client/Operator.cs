using EFT;
using EFT.Communications;
using EFT.InputSystem;
using EFT.InventoryLogic;
using EFT.UI;
using UnityEngine;

namespace Flamethrower.Client
{
    /// <summary>You, with the flamethrower in your hands.</summary>
    internal static class Operator
    {
        private const float DrawSeconds = 1f;
        private const float SyncInterval = 1f;

        private static bool _isPressed;
        private static bool _isFiring;
        private static float _nextSync;
        private static float _refuelUntil;

        /// <summary>From 0 to 1.</summary>
        public static float Heat { get; private set; }

        /// <summary>It got too hot, and has to cool down all the way.</summary>
        public static bool IsOverheated { get; private set; }

        public static bool IsRefueling => _refuelUntil > 0f;

        public static float RefuelProgress =>
            Mathf.Clamp01(1f - (_refuelUntil - Time.time) / Mathf.Max(FlameSettings.Current.Fuel.RefuelSeconds, 0.01f));

        public static void Update()
        {
            Player player = GamePlayerOwner.MyPlayer;
            HeldFlamethrower held = TankRig.GetHeld(player);
            Item tank = held != null ? FuelTank.Find(held.Item) : null;
            _isPressed &= held != null;

            if (IsRefueling)
            {
                UpdateRefuel(player, tank);
            }

            bool isFiring = _isPressed && tank != null && CanFire(player, held) && HasFuel(player, tank);
            if (isFiring)
            {
                Fire(player, tank);
            }

            if (isFiring != _isFiring)
            {
                _isFiring = isFiring;
                FlameStream.SetFiring(player, isFiring);
                Sync(tank);
            }

            UpdateHeat();
            if (tank != null && player.HealthController.IsAlive)
            {
                FlameHud.Show(FuelTank.GetFuel(tank));
            }
            else
            {
                FlameHud.Hide();
            }
        }

        public static void Reset()
        {
            _isPressed = false;
            _isFiring = false;
            _refuelUntil = 0f;
            Heat = 0f;
            IsOverheated = false;
            FlameHud.Hide();
        }

        /// <returns>Whether the game should not do anything with it.</returns>
        public static bool OnCommand(Player player, ECommand command)
        {
            switch (command)
            {
                case ECommand.ToggleShooting:
                    _isPressed = true;
                    OnPressed(player);
                    return true;
                case ECommand.EndShooting:
                    _isPressed = false;
                    return false;
                case ECommand.ReloadWeapon:
                case ECommand.QuickReloadWeapon:
                    BeginRefuel(player);
                    return true;
                case ECommand.CheckAmmo:
                case ECommand.CheckChamber:
                case ECommand.ChamberUnload:
                case ECommand.UnloadMagazine:
                case ECommand.ChangeWeaponMode:
                case ECommand.ForceAutoWeaponMode:
                case ECommand.CheckFireMode:
                case ECommand.FoldStock:
                case ECommand.ToggleBipods:
                    return true;
                default:
                    return false;
            }
        }

        private static void OnPressed(Player player)
        {
            StopRefuel(player);
            player.EnableSprint(false);
            Item tank = TankRig.GetHeld(player) is { } held ? FuelTank.Find(held.Item) : null;
            if (tank == null)
            {
                NotificationManager.DisplayWarningNotification("The tanks are missing");
            }
            else if (!HasFuel(player, tank))
            {
                NotificationManager.DisplayWarningNotification("The tanks are empty");
            }
        }

        private static bool CanFire(Player player, HeldFlamethrower held)
        {
            return !IsOverheated && held.IsReady && held.IsValveOpen && Time.time > held.Since + DrawSeconds && player.HealthController.IsAlive &&
                   !player.IsInventoryOpened && !player.IsSprintEnabled &&
                   player.HandsController.As<Player.FirearmController>() is { IsOverlap: false };
        }

        private static bool HasFuel(Player player, Item tank) => IsFree(player) || FuelTank.GetFuel(tank) > 0f;

        private static bool IsFree(Player player) => player.As<HideoutPlayer>() != null;

        private static void Fire(Player player, Item tank)
        {
            if (!IsFree(player))
            {
                float fuel = Mathf.Max(FuelTank.GetFuel(tank) - FlameSettings.Current.Fuel.UsedPerSecond * Time.deltaTime, 0f);
                FuelTank.SetFuel(tank, fuel, false);
            }

            if (Time.time >= _nextSync)
            {
                _isFiring = true;
                FlameStream.SetFiring(player, true);
                Sync(tank);
            }
        }

        private static void Sync(Item tank)
        {
            _nextSync = Time.time + SyncInterval;
            if (tank != null)
            {
                FuelTank.SetFuel(tank, FuelTank.GetFuel(tank));
            }

            Plugin.Network?.SendStream(_isFiring, tank != null ? FuelTank.GetFuel(tank) : 0f);
        }

        private static void UpdateHeat()
        {
            FlameSettings.HeatPart settings = FlameSettings.Current.Heat;
            Heat = Mathf.Clamp01(Heat + (_isFiring
                ? Time.deltaTime / Mathf.Max(settings.SecondsToOverheat, 0.1f)
                : -Time.deltaTime / Mathf.Max(settings.SecondsToCool, 0.1f)));
            if (Heat >= 1f)
            {
                IsOverheated = true;
                _isPressed = false;
            }
            else if (Heat <= 0f)
            {
                IsOverheated = false;
            }
        }

        private static void BeginRefuel(Player player)
        {
            HeldFlamethrower held = TankRig.GetHeld(player);
            Item tank = held != null ? FuelTank.Find(held.Item) : null;
            if (tank == null || IsRefueling || _isFiring)
            {
                return;
            }

            if (FuelTank.GetFuel(tank) >= FlameSettings.Current.Fuel.TankCapacity)
            {
                NotificationManager.DisplayWarningNotification("The tanks are full");
                return;
            }

            if (FuelTank.FindCans(player).Count == 0)
            {
                NotificationManager.DisplayWarningNotification("You have no fuel can with fuel in it");
                return;
            }

            ShowRefuel(player, true);
            _refuelUntil = Time.time + FlameSettings.Current.Fuel.RefuelSeconds;
        }

        private static void UpdateRefuel(Player player, Item tank)
        {
            if (tank == null || !player.HealthController.IsAlive || player.IsSprintEnabled)
            {
                StopRefuel(player);
            }
            else if (Time.time >= _refuelUntil)
            {
                StopRefuel(player);
                FuelTank.Fill(tank, player);
                Sync(tank);
            }
        }

        private static void StopRefuel(Player player)
        {
            if (IsRefueling)
            {
                _refuelUntil = 0f;
                ShowRefuel(player, false);
            }
        }

        private static void ShowRefuel(Player player, bool isRefueling)
        {
            RefuelSound.Set(player, isRefueling);
            Plugin.Network?.SendRefuel(isRefueling);
        }

        /// <summary>From the menu of the item. In a raid you have to hold it, as with the key.</summary>
        public static void RefuelFromMenu(Item item)
        {
            Player player = GamePlayerOwner.MyPlayer;
            if (InGameStatus.InRaid && TankRig.GetHeld(player)?.Item.Id != item.Id)
            {
                NotificationManager.DisplayWarningNotification("Take it in your hands first");
            }
            else if (InGameStatus.InRaid)
            {
                BeginRefuel(player);
            }
            else if (FuelTank.Find(item) is { } tank)
            {
                FuelTank.FillInStash(tank, ItemUiContext.Instance._inventoryController.Inventory);
            }
        }
    }
}
