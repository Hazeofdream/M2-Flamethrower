# M2 Flamethrower

A backpack flamethrower for SPT 5.0. Works with Fika.

- 20 kg in total: a 4.5 kg wand and 15.5 kg of tanks. The tanks sit on your back, joined to the wand by a hose.
- Throws a stream of fire about 30 m, where it breaks up into a ball of flames.
- Flames bounce off walls and floors, splash around whoever they hit, keep burning where they land, and can burn you too.
- The tanks can be shot. After enough damage they blow up in a ring of fire, and all the fuel in them is gone. Empty tanks don't blow up.
- Sold by Peacekeeper at loyalty level 3.
- Rarely found on the ground at military checkpoints and bases on Customs, Woods, Shoreline, Interchange, Reserve, Lighthouse, Streets of Tarkov, Ground Zero and Terminal. By default each of those places has one in 2% of raids.

## Using it

It goes in a primary weapon slot. While you wear it your backpack is hidden, but still usable. The first time you draw it in a raid, you open the release valve at the hose before you can fire.

| Action | How |
| --- | --- |
| Fire | Hold the fire button |
| Refuel in a raid | Reload key, or **Refuel** in the item's menu, with a fuel can on you |
| Refuel in the stash | **Refuel** in the item's menu, with a fuel can in your stash or gear |

A full tank lasts about 25 seconds. It takes fuel from metal fuel tanks and expeditionary fuel tanks.

The icon in the bottom-right fills up as the flamethrower gets hot. After 8 seconds of constant fire it overheats: the icon blinks yellow, and you can't fire until it has cooled down completely, which takes 10 seconds.

## Installing

Extract `M2-Flamethrower.zip` into your SPT folder. With Fika, everyone needs it, including the headless client.
Without Fika, delete `BepInEx/plugins/Flamethrower/Flamethrower.Fika.dll`, or ignore the message that it was not loaded.

## Settings

- **In the game (F12):** volume, HUD size and position, light, smoke, and hiding the backpack. With *Advanced settings* on, **Rupture your tanks** blows up the tanks you are wearing to try it out.
- **On the server:** `SPT_Runtime/user/mods/M2-Flamethrower/config.json`, made on the first start. Range, flame speed, damage, bounces, fuel, heat, weight, price, trader, the chance to find one in a raid (`SpawnChance`), and under `Rupture` whether tanks can blow up (`Enabled`), the damage that takes (`DamageToPuncture`), and the size and damage of the explosion. Restart the server after changing it. Updates keep your values and add new settings to the file. Delete it to get the current defaults.

## Building

```
dotnet build M2Flamethrower.proj                  # dist and M2-Flamethrower.zip
dotnet build M2Flamethrower.proj -p:Deploy=true   # also copies it into the SPT install
```

The bundles are only rebuilt when the model or the scripts in `tools` change. That needs Python 3 with UnityPy, etcpak, numpy, Pillow and PyAV.
