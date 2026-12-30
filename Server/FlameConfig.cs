namespace Flamethrower.Server;

/// <summary>Contents of config.json, also served to the client.</summary>
public record FlameConfig
{
    public FlameSettings Flames { get; init; } = new();
    public FuelSettings Fuel { get; init; } = new();
    public HeatSettings Heat { get; init; } = new();
    public RuptureSettings Rupture { get; init; } = new();
    public ItemSettings Items { get; init; } = new();
}

public record FlameSettings
{
    /// <summary>Metres the stream flies before it breaks up into a ball of fire.</summary>
    public double Range { get; init; } = 40;

    /// <summary>Metres per second at the nozzle. The stream drops as it flies, so a longer range needs a higher speed.</summary>
    public double Speed { get; init; } = 48;

    /// <summary>Damage each second while someone is in the stream.</summary>
    public double DamagePerSecond { get; init; } = 1200;

    /// <summary>Damage each second to someone who is on fire.</summary>
    public double BurnDamagePerSecond { get; init; } = 18;

    /// <summary>How long someone keeps burning after the flames last touched them.</summary>
    public double BurnSeconds { get; init; } = 5;

    /// <summary>How often a blob of fuel can bounce off walls and floors.</summary>
    public int Bounces { get; init; } = 2;

    /// <summary>Metres flames fly on after hitting a surface head-on. Glancing hits carry further.</summary>
    public double ReboundRange { get; init; } = 4;

    /// <summary>How long flames stay on a surface they hit.</summary>
    public double SurfaceBurnSeconds { get; init; } = 3;

    /// <summary>Share of the damage that bounced flames and burning ground do to the one who fires, 0 for none.</summary>
    public double SelfDamage { get; init; } = 0.07;

    /// <summary>How far away bots hear it, in metres.</summary>
    public double BotHearingRange { get; init; } = 120;
}

public record FuelSettings
{
    /// <summary>Units of fuel in a full tank. A metal fuel tank holds 100, an expeditionary one 60.</summary>
    public int TankCapacity { get; init; } = 100;

    public double UsedPerSecond { get; init; } = 4;

    /// <summary>Time it takes to fill up in a raid.</summary>
    public double RefuelSeconds { get; init; } = 5;

    /// <summary>The items it can be filled from.</summary>
    public List<string> FuelCans { get; init; } = ["5d1b36a186f7742523398433", "5d1b371186f774253763a656"];
}

public record HeatSettings
{
    /// <summary>Seconds of firing until it overheats.</summary>
    public double SecondsToOverheat { get; init; } = 6;

    /// <summary>Seconds to cool down all the way.</summary>
    public double SecondsToCool { get; init; } = 8;
}

public record RuptureSettings
{
    /// <summary>Whether tanks with fuel in them blow up when they are shot.</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>Bullet and shrapnel damage the tanks take before they blow up.</summary>
    public double DamageToPuncture { get; init; } = 220;

    /// <summary>Metres the ring of fire reaches.</summary>
    public double Radius { get; init; } = 6;

    /// <summary>Damage at the tanks, spread over the whole body. Falls to 0 at the edge of the ring.</summary>
    public double Damage { get; init; } = 400;
}

public record ItemSettings
{
    public double WandWeight { get; init; } = 4.5;

    public double TankWeight { get; init; } = 15.5;

    /// <summary>Trader that sells it (Peacekeeper). Empty to not sell it.</summary>
    public string TraderId { get; init; } = "5935c25fb3acc3127c3d8cd9";

    public int TraderLoyaltyLevel { get; init; } = 3;

    public int PriceRoubles { get; init; } = 285000;

    /// <summary>Chance to find one in a raid, in percent, for each of the places in loot.json.</summary>
    public double SpawnChance { get; init; } = 2;
}
