using System;
using System.Collections.Generic;
using System.Reflection;
using EFT;
using EFT.InputSystem;
using EFT.InventoryLogic;
using EFT.UI;
using EFT.UI.DragAndDrop;
using HarmonyLib;
using Il2CppInterop.Runtime;
using SPTushonka.Reflection.Patching;
using UnityEngine;

namespace Flamethrower.Client
{
    /// <summary>The trigger and the reload key do something else on a flamethrower than on a gun.</summary>
    internal sealed class CommandPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() =>
            AccessTools.Method(typeof(FirearmHandsInputTranslator), nameof(FirearmHandsInputTranslator.TranslateCommand));

        [PatchPrefix]
        private static bool Prefix(FirearmHandsInputTranslator __instance, ECommand command, ref InputNode.ETranslateResult __result)
        {
            Player player = __instance._player;
            if (TankRig.GetHeld(player) == null || !player.IsYourPlayer || !Operator.OnCommand(player, command))
            {
                return true;
            }

            __result = InputNode.ETranslateResult.Ignore;
            return false;
        }
    }

    internal sealed class HoldPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(PlayerBones), nameof(PlayerBones.ShiftWeaponRoot));

        [PatchPostfix]
        private static void Postfix(PlayerBones __instance, EPointOfView pv)
        {
            if (TankRig.GetHeld(__instance.Player) is { } held)
            {
                held.Hold(__instance.Weapon_Root_Anim, pv == EPointOfView.FirstPerson);
            }
        }
    }

    internal sealed class SlingPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(PlayerBody.SlotView), nameof(PlayerBody.SlotView.CreateAndParent));

        [PatchPostfix]
        private static void Postfix(PlayerBody.SlotView __instance, PlayerBody playerBody)
        {
            if (__instance._item.IsFlamethrower())
            {
                TankRig.AttachSlung(__instance, playerBody);
            }
            else if (__instance.EquipmentSlot == EquipmentSlot.Backpack)
            {
                Backpacks.OnCreated(__instance, playerBody);
            }
        }
    }

    internal sealed class UnslingPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(PlayerBody.SlotView), nameof(PlayerBody.SlotView.DestroyCurrentModel));

        [PatchPrefix]
        private static void Prefix(PlayerBody.SlotView __instance)
        {
            TankRig.DetachSlung(__instance);
            if (__instance.EquipmentSlot == EquipmentSlot.Backpack)
            {
                Backpacks.Refresh(__instance, false);
            }
        }
    }

    /// <summary>The character before and after a raid, and in the inventory.</summary>
    internal sealed class PoserPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(MenuPlayerPoser), nameof(MenuPlayerPoser.ChangeWeapon));

        [PatchPostfix]
        private static void Postfix(MenuPlayerPoser __instance, TransformLinks links)
        {
            TankRig.AttachPosed(__instance, links != null ? links.transform : null);
        }
    }

    /// <summary>"Refuel" in the menu of a flamethrower and its tanks.</summary>
    internal sealed class ItemMenuPatch : ModulePatch
    {
        private const string Icon = "Characteristics/Icons/icon_info_fuelresource";

        protected override MethodBase GetTargetMethod() =>
            AccessTools.Method(typeof(ItemUiContext), nameof(ItemUiContext.GetItemContextInteractions));

        [PatchPostfix]
        private static void Postfix(ContextInteractions<EItemInfoButton> __result)
        {
            if (__result.As<BaseItemContextInteractions>() is { } menu && FuelTank.Find(menu.Item) != null &&
                menu.ItemContext.ViewType == EItemViewType.Inventory)
            {
                Item item = menu.Item;
                menu.AddDynamicInteraction("FLAMETHROWER_REFUEL", "Refuel", new Action(() => Operator.RefuelFromMenu(item)),
                    Resources.Load<Sprite>(Icon));
            }
        }
    }

    /// <summary>In the inventory it shows its fuel where a gun shows its ammo.</summary>
    internal sealed class ItemValuePatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(GridItemView), nameof(GridItemView.SetItemValue));

        [PatchPrefix]
        private static bool Prefix(GridItemView __instance, bool display)
        {
            if (!display || !__instance.Item.IsFlamethrower())
            {
                return true;
            }

            float fuel = FuelTank.Find(__instance.Item) is { } tank ? FuelTank.GetFuel(tank) : 0f;
            float capacity = FlameSettings.Current.Fuel.TankCapacity;
            string color = fuel < capacity * 0.15f ? "red" : "#dadabc";
            __instance.CurrentItemValue = $"<color={color}>{Mathf.CeilToInt(fuel)}/{capacity:0}</color>";
            return false;
        }
    }

    internal sealed class InscriptionPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(GridItemView), nameof(GridItemView.SetInscription));

        [PatchPrefix]
        private static void Prefix(GridItemView __instance, ref string inscription)
        {
            if (inscription != "?" && __instance.Item.IsFlamethrower())
            {
                inscription = "Fuel";
            }
        }
    }

    /// <summary>Its stats in the inspect window, which would otherwise be those of a grenade launcher.</summary>
    internal sealed class StatsPatch : ModulePatch
    {
        private static readonly Dictionary<EItemAttributeId, Il2CppSystem.Func<string>> Texts = new()
        {
            [EItemAttributeId.WeaponFireType] = Text(() => "Continuous"),
            [EItemAttributeId.AmmoCaliber] = Text(() => "Fuel"),
            [EItemAttributeId.FireRate] = Text(() => $"{FlameSettings.Current.Fuel.UsedPerSecond:0.##} fuel/s"),
            [EItemAttributeId.EffectiveDist] = Text(() => $"{FlameSettings.Current.Flames.Range:0.##} {"meters".Localized()}"),
            [EItemAttributeId.Velocity] = Text(() => $"{FlameSettings.Current.Flames.Speed:0.##} {"m/s".Localized()}")
        };

        private static readonly Il2CppSystem.Func<float> Speed =
            DelegateSupport.ConvertDelegate<Il2CppSystem.Func<float>>(new Func<float>(() => FlameSettings.Current.Flames.Speed));

        protected override MethodBase GetTargetMethod() => AccessTools.Constructor(typeof(Weapon), new[] { typeof(string), typeof(WeaponTemplate) });

        [PatchPostfix]
        private static void Postfix(Weapon __instance)
        {
            if (!__instance.IsFlamethrower())
            {
                return;
            }

            foreach (ItemAttribute stat in __instance.Attributes)
            {
                foreach ((EItemAttributeId id, Il2CppSystem.Func<string> text) in Texts)
                {
                    if (stat.Name == id.GetName())
                    {
                        stat.StringValue = text;
                    }
                }

                if (stat.Name == EItemAttributeId.Velocity.GetName())
                {
                    stat.Base = Speed;
                }
            }
        }

        private static Il2CppSystem.Func<string> Text(Func<string> text) => DelegateSupport.ConvertDelegate<Il2CppSystem.Func<string>>(text);
    }
}
