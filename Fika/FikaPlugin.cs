using BepInEx;
using BepInEx.Unity.IL2CPP;
using EFT;
using Fika.Core.Main.Components;
using Fika.Core.Main.Players;
using Fika.Core.Main.Utils;
using Fika.Core.Modding;
using Fika.Core.Modding.Events;
using Fika.Core.Networking.LiteNetLib;
using Fika.Core.Networking.LiteNetLib.Utils;
using Flamethrower.Client;
using UnityEngine;

namespace Flamethrower.Fika
{
    [BepInPlugin("com.hazeofdream.flamethrower.fika", "M2 Flamethrower Fika", "1.0.3")]
    [BepInDependency("com.hazeofdream.m2flamethrower", BepInDependency.DependencyFlags.HardDependency)]
    [BepInDependency("com.fika.core", BepInDependency.DependencyFlags.HardDependency)]
    [BepInDependency(Plugin.FikaHeadless, BepInDependency.DependencyFlags.SoftDependency)]
    public sealed class FikaPlugin : BasePlugin, IFlameNetwork
    {
        private const int NoOne = -1;

        public bool IsHost => !FikaBackendUtils.IsClient;

        public override void Load()
        {
            // Headless registers the packets too: Fika rejects packets the host does not know.
            FikaEventDispatcher.SubscribeEvent<FikaNetworkManagerCreatedEvent>(e =>
            {
                e.Manager.RegisterPacket<StreamPacket>(OnStream);
                e.Manager.RegisterPacket<BurnPacket>(OnBurn);
                e.Manager.RegisterPacket<RefuelPacket>(OnRefuel);
                e.Manager.RegisterPacket<TankHitPacket>(OnTankHit);
                e.Manager.RegisterPacket<RupturePacket>(OnRupture);
            });
            Plugin.Network = this;
        }

        public void SendStream(bool isFiring, float fuel)
        {
            if (FikaGlobals.NetworkManager is { } manager)
            {
                var packet = new StreamPacket { NetId = manager.NetId, IsFiring = isFiring, Fuel = fuel };
                manager.SendData(ref packet, DeliveryMethod.ReliableOrdered, true);
            }
        }

        public void SendRefuel(bool isRefueling)
        {
            if (FikaGlobals.NetworkManager is { } manager)
            {
                var packet = new RefuelPacket { NetId = manager.NetId, IsRefueling = isRefueling };
                manager.SendData(ref packet, DeliveryMethod.ReliableOrdered, true);
            }
        }

        public void SendBurn(Player victim, float seconds)
        {
            if (FikaGlobals.NetworkManager is { } manager && victim.TryCast<FikaPlayer>() is { } player)
            {
                var packet = new BurnPacket { NetId = manager.NetId, VictimId = player.NetId, Seconds = seconds };
                manager.SendData(ref packet, DeliveryMethod.ReliableOrdered, true);
            }
        }

        public void SendTankHit(Player wearer, Player shooter, float damage)
        {
            if (FikaGlobals.NetworkManager is { } manager && wearer.TryCast<FikaPlayer>() is { } player)
            {
                var packet = new TankHitPacket { WearerId = player.NetId, ShooterId = GetId(shooter), Damage = damage };
                manager.SendData(ref packet, DeliveryMethod.ReliableOrdered, true);
            }
        }

        public void SendRupture(Player wearer, Player shooter, Vector3 center, bool sparesWearer)
        {
            if (FikaGlobals.NetworkManager is { } manager && wearer.TryCast<FikaPlayer>() is { } player)
            {
                var packet = new RupturePacket
                {
                    WearerId = player.NetId, ShooterId = GetId(shooter), Center = center, SparesWearer = sparesWearer
                };
                manager.SendData(ref packet, DeliveryMethod.ReliableOrdered, true);
            }
        }

        private static void OnTankHit(TankHitPacket packet) =>
            Rupture.OnHit(Find(packet.WearerId), Find(packet.ShooterId), packet.Damage);

        private static void OnRupture(RupturePacket packet) =>
            Rupture.Explode(Find(packet.WearerId), Find(packet.ShooterId), packet.Center, packet.SparesWearer);

        private static int GetId(Player player) => player != null && player.TryCast<FikaPlayer>() is { } found ? found.NetId : NoOne;

        private static void OnStream(StreamPacket packet)
        {
            if (Find(packet.NetId) is { } player)
            {
                FlameStream.SetRemote(player, packet.IsFiring, packet.Fuel);
            }
        }

        private static void OnRefuel(RefuelPacket packet) => RefuelSound.Set(Find(packet.NetId), packet.IsRefueling);

        private static void OnBurn(BurnPacket packet)
        {
            if (Find(packet.VictimId) is { } victim)
            {
                Burning.OnTouched(Find(packet.NetId), victim, packet.Seconds);
            }
        }

        private static FikaPlayer Find(int netId) =>
            CoopHandler.TryGetCoopHandler(out var coop) && coop.Players.TryGetValue(netId, out var player) ? player : null;
    }

    public struct StreamPacket : INetSerializable
    {
        public int NetId;
        public bool IsFiring;
        public float Fuel;

        public readonly void Serialize(NetDataWriter writer)
        {
            writer.Put(NetId);
            writer.Put(IsFiring);
            writer.Put(Fuel);
        }

        public void Deserialize(NetDataReader reader)
        {
            NetId = reader.GetInt();
            IsFiring = reader.GetBool();
            Fuel = reader.GetFloat();
        }
    }

    public struct RefuelPacket : INetSerializable
    {
        public int NetId;
        public bool IsRefueling;

        public readonly void Serialize(NetDataWriter writer)
        {
            writer.Put(NetId);
            writer.Put(IsRefueling);
        }

        public void Deserialize(NetDataReader reader)
        {
            NetId = reader.GetInt();
            IsRefueling = reader.GetBool();
        }
    }

    public struct TankHitPacket : INetSerializable
    {
        public int WearerId;
        public int ShooterId;
        public float Damage;

        public readonly void Serialize(NetDataWriter writer)
        {
            writer.Put(WearerId);
            writer.Put(ShooterId);
            writer.Put(Damage);
        }

        public void Deserialize(NetDataReader reader)
        {
            WearerId = reader.GetInt();
            ShooterId = reader.GetInt();
            Damage = reader.GetFloat();
        }
    }

    public struct RupturePacket : INetSerializable
    {
        public int WearerId;
        public int ShooterId;
        public Vector3 Center;
        public bool SparesWearer;

        public readonly void Serialize(NetDataWriter writer)
        {
            writer.Put(WearerId);
            writer.Put(ShooterId);
            writer.Put(Center.x);
            writer.Put(Center.y);
            writer.Put(Center.z);
            writer.Put(SparesWearer);
        }

        public void Deserialize(NetDataReader reader)
        {
            WearerId = reader.GetInt();
            ShooterId = reader.GetInt();
            Center = new Vector3(reader.GetFloat(), reader.GetFloat(), reader.GetFloat());
            SparesWearer = reader.GetBool();
        }
    }

    public struct BurnPacket : INetSerializable
    {
        public int NetId;
        public int VictimId;
        public float Seconds;

        public readonly void Serialize(NetDataWriter writer)
        {
            writer.Put(NetId);
            writer.Put(VictimId);
            writer.Put(Seconds);
        }

        public void Deserialize(NetDataReader reader)
        {
            NetId = reader.GetInt();
            VictimId = reader.GetInt();
            Seconds = reader.GetFloat();
        }
    }
}
