using System;
using System.Collections.Generic;
using Lidgren.Network;
using UnityEngine;

#if NET48
using SFS.World;
using SFS.WorldBase;
namespace MultiplayerSFS.Common
#else
namespace MultiplayerSFS.ServerCommon
#endif
{
    public enum PacketType
    {
        // * Player/server Info Packets
        /// <summary>
        /// Request sent by a connecting player to join the server.
        /// </summary>
        JoinRequest,
        /// <summary>
        /// Contains info about the multiplayer world (including its <c>WorldState</c>) for newly connected players.
        /// </summary>
        JoinResponse,
        /// <summary>
        /// Informs other players that a player has connected.
        /// </summary>
        PlayerConnected,
        /// <summary>
        /// Informs other players that a player has disconnected.
        /// </summary>
        PlayerDisconnected,
        /// <summary>
        /// Sent whenever a player has switched to controlling a different rocket (also includes launching a rocket).
        /// </summary>
        UpdatePlayerControl,
        /// <summary>
        /// Sent by the server to all players, allocating authority for the 'update cycle' of a set of rockets.
        /// </summary>
        UpdatePlayerAuthority,
        /// <summary>
        /// Sent by the server to keep the world time synchronised between players & the server, taking into account latency.
        /// </summary>
        UpdateWorldTime,
        /// <summary>
        /// Sent by players to update their map icon/chat color.
        /// </summary>
        UpdatePlayerColor,
        /// <summary>
        /// Sent by players or the server to send a message in the multiplayer chat.
        /// </summary>
        SendChatMessage,
        /// <summary>
        /// Sent by the server to display a toast message to players.
        /// </summary>
        ShowToastMessage,

        // * Rocket Packets
        /// <summary>
        /// Sent whenever a rocket is created (launching, seperating, undocking, etc). If the rocket already exists client-side, then this packet acts as a complete 'resync' of that rocket.
        /// </summary>
        CreateRocket,
        /// <summary>
        /// Sent whenever a rocket is destroyed (includes events such as docking, where two rockets are merged).
        /// </summary>
        DestroyRocket,
        /// <summary>
        /// Sent to update a rocket's position, velocity, rotation, and angular velocity.
        /// </summary>
        UpdateRocketPrimary,
        /// <summary>
        /// Sent to update a rocket's inputs, throttle status, and RCS.
        /// </summary>
        UpdateRocketSecondary,

        // * Part & Staging Packets
        /// <summary>
        /// Sent whenever a part is destroyed.
        /// </summary>
        DestroyPart,
        /// <summary>
        /// Sent whenever the staging of a rocket has been changed.
        /// </summary>
        UpdateStaging,
        // ? The effects of parts like docking ports and seperators are handled seperately in patches with `CreateRocket` and `DestroyRocket` packets.
        // TODO: However, a seperate packet may be needed for stuff like the particle effects of seperators (but that's a minor issue).
        /// <summary>
        /// Synchronises the toggling of rocket engines.
        /// </summary>
        UpdatePart_EngineModule,
        /// <summary>
        /// Synchronises the toggling of wheels.
        /// </summary>
        UpdatePart_WheelModule,
        /// <summary>
        /// Synchronises the toggling of booster modules.
        /// </summary>
        UpdatePart_BoosterModule,
        /// <summary>
        /// Synchronises the activation of parachutes.
        /// </summary>
        UpdatePart_ParachuteModule,
        /// <summary>
        /// Synchronises the state of move modules when used through `MoveModule.Toggle`.
        /// </summary>
        UpdatePart_MoveModule,
        /// <summary>
        /// Synchronises the state of resource modules e.g. fuel tanks. Changes are bunched into groups of connected resource modules to minimise network strain.
        /// </summary>
        UpdatePart_ResourceModule,
        /// <summary>
        /// Sent by the server to update cheat status for all players.
        /// </summary>
        UpdateCheatStatus,
        // * Time Warp Packets
        /// <summary>
        /// Sent by player to request time warp, includes the requested time scale.
        /// </summary>
        TimeWarpRequest,
        /// <summary>
        /// Sent by server to all players to vote on time warp request.
        /// </summary>
        TimeWarpVote,
        /// <summary>
        /// Sent by player to vote agree or reject on time warp.
        /// </summary>
        TimeWarpVoteResponse,
        /// <summary>
        /// Sent by server to notify all players of time warp result (start or stop).
        /// </summary>
        TimeWarpResult,
        /// <summary>
        /// Sent by client to request the server's planets pack.
        /// </summary>
        PlanetsPackRequest,
        PlanetsPackData,
        ClientReady,
        ResyncRequest,
        UpdatePartHeat,
        StructureCheck,
        WorldManifest,
    }

    public abstract class Packet : INetData
    {
        public abstract PacketType Type { get; }
        public abstract void Serialize(NetOutgoingMessage msg);
        public abstract void Deserialize(NetIncomingMessage msg);

        /// <summary>
        /// Array used to determine if certain packet type should or should not be printed for debugging.
        /// </summary>
        static readonly HashSet<PacketType> DoNotDebug = new HashSet<PacketType>
        {
            PacketType.UpdateRocketPrimary,
            PacketType.UpdateRocketSecondary,
            PacketType.UpdatePart_ResourceModule,
        };
        public static bool ShouldDebug(PacketType type) => !DoNotDebug.Contains(type);
    }

    // * Player/server Info Packets
    public class Packet_JoinRequest : Packet
    {
        public string Username { get; set; }
        public string Password { get; set; }
        public string SolarSystemName { get; set; } = "";
        public string GameVersion { get; set; } = "";
        public int ProtocolVersion { get; set; }
        /// <summary>
        /// 本机所有星球包的 SHA256
        /// </summary>
        public List<string> PlanetsPackHashes { get; set; } = new List<string>();

        /// <summary>
        /// 计算密码的 SHA256 哈希
        /// </summary>
        public static string GetPasswordHash(string password) => PlanetsPackTool.ComputeHash(System.Text.Encoding.UTF8.GetBytes(password));

        public override PacketType Type => PacketType.JoinRequest;
        public override void Serialize(NetOutgoingMessage msg)
        {
            msg.Write(Username);
            msg.Write(Password);
            msg.Write(SolarSystemName);
            msg.Write(GameVersion);
            msg.Write(ProtocolVersion);
            msg.WriteCollection(PlanetsPackHashes, msg.Write);
        }
        public override void Deserialize(NetIncomingMessage msg)
        {
            Username = msg.ReadString();
            Password = msg.ReadString();
            SolarSystemName = msg.ReadString();
            GameVersion = msg.ReadString();
            ProtocolVersion = msg.ReadInt32();
            PlanetsPackHashes = msg.ReadCollection(count => new List<string>(count), msg.ReadString);
        }
    }
    public class Packet_JoinResponse : Packet
    {
        public int PlayerId { get; set; } = -1;
        public double UpdateRocketsPeriod { get; set; }
        public double ChatMessageCooldown { get; set; }
        public double WorldTime { get; set; } = double.NaN;
        public double SendTime { get; set; }
#if NET48
        public Difficulty.DifficultyType Difficulty { get; set; }
#else
        public int Difficulty { get; set; }
#endif
        public string SolarSystemName { get; set; } = "";
        public string ServerName { get; set; } = "";
        public bool AllowLaunchOnOccupiedPad { get; set; }
        public string PlanetsPackName { get; set; } = "";
        public string PlanetsPackHash { get; set; } = "";

        public override PacketType Type => PacketType.JoinResponse;
        public override void Serialize(NetOutgoingMessage msg)
        {
            msg.Write(PlayerId);
            msg.Write(UpdateRocketsPeriod);
            msg.Write(ChatMessageCooldown);
            msg.Write(WorldTime);
            msg.Write(SendTime);
            msg.Write((byte) Difficulty);
            msg.Write(SolarSystemName);
            msg.Write(ServerName);
            msg.Write(AllowLaunchOnOccupiedPad);
            msg.Write(PlanetsPackName);
            msg.Write(PlanetsPackHash);
        }

        public override void Deserialize(NetIncomingMessage msg)
        {
            PlayerId = msg.ReadInt32();
            UpdateRocketsPeriod = msg.ReadDouble();
            ChatMessageCooldown = msg.ReadDouble();
            WorldTime = msg.ReadDouble();
            SendTime = msg.ReadDouble();
#if NET48
            Difficulty = (Difficulty.DifficultyType) msg.ReadByte();
#else
            Difficulty = msg.ReadByte();
#endif
            SolarSystemName = msg.ReadString();
            ServerName = msg.ReadString();
            AllowLaunchOnOccupiedPad = msg.ReadBoolean();
            PlanetsPackName = msg.ReadString();
            PlanetsPackHash = msg.ReadString();
        }
    }
    public class Packet_PlayerConnected : Packet
    {
        public int PlayerId { get; set; } = -1;
        public string Username { get; set; }
        public Color IconColor { get; set; }
        public bool PrintMessage { get; set; }

        public override PacketType Type => PacketType.PlayerConnected;
        public override void Serialize(NetOutgoingMessage msg)
        {
            msg.WriteCompressedInt(PlayerId);
            msg.WriteCompressedString(Username);
            msg.WriteCompressedColor(IconColor);
            msg.Write(PrintMessage);
        }
        public override void Deserialize(NetIncomingMessage msg)
        {
            PlayerId = msg.ReadCompressedInt();
            Username = msg.ReadCompressedString();
            IconColor = msg.ReadCompressedColor();
            PrintMessage = msg.ReadBoolean();
        }
    }
    public class Packet_PlayerDisconnected : Packet
    {
        public int PlayerId { get; set; } = -1;

        public override PacketType Type => PacketType.PlayerDisconnected;
        public override void Serialize(NetOutgoingMessage msg)
        {
            msg.Write(PlayerId);
        }
        public override void Deserialize(NetIncomingMessage msg)
        {
            PlayerId = msg.ReadInt32();
        }
    }
    public class Packet_UpdatePlayerControl : Packet
    {
        public int PlayerId { get; set; } = -1;
        public int RocketId { get; set; } = -1;
        
        public override PacketType Type => PacketType.UpdatePlayerControl;
        public override void Serialize(NetOutgoingMessage msg)
        {
            msg.Write(PlayerId);
            msg.Write(RocketId);
        }
        public override void Deserialize(NetIncomingMessage msg)
        {
            PlayerId = msg.ReadInt32();
            RocketId = msg.ReadInt32();
        }
    }
    public class Packet_UpdatePlayerAuthority : Packet
    {
        public HashSet<int> RocketIds { get; set; }
        
        public override PacketType Type => PacketType.UpdatePlayerAuthority;
        public override void Serialize(NetOutgoingMessage msg)
        {
            msg.WriteCollection(RocketIds, msg.Write);
        }
        public override void Deserialize(NetIncomingMessage msg)
        {
            RocketIds = msg.ReadCollection(count => new HashSet<int>(count), msg.ReadInt32);
        }
    }

    public class Packet_UpdateWorldTime : Packet
    {
        public double WorldTime { get; set; } = double.NaN;
        
        public override PacketType Type => PacketType.UpdateWorldTime;
        public override void Serialize(NetOutgoingMessage msg)
        {
            msg.Write(WorldTime);
        }
        public override void Deserialize(NetIncomingMessage msg)
        {
            WorldTime = msg.ReadDouble();
        }
    }

    public class Packet_UpdatePlayerColor : Packet
    {
        public int PlayerId { get; set; } = -1;
        public Color Color { get; set; }

        public override PacketType Type => PacketType.UpdatePlayerColor;
        public override void Serialize(NetOutgoingMessage msg)
        {
            msg.WriteCompressedInt(PlayerId);
            msg.WriteCompressedColor(Color);
        }
        public override void Deserialize(NetIncomingMessage msg)
        {
            PlayerId = msg.ReadCompressedInt();
            Color = msg.ReadCompressedColor();
        }
    }

    public class Packet_SendChatMessage : Packet
    {
        public int SenderId { get; set; } = -1;
        public string Message { get; set; }
        public Color Color { get; set; } = new Color(1, 1, 1, 1); // 默认白色

        public override PacketType Type => PacketType.SendChatMessage;
        public override void Serialize(NetOutgoingMessage msg)
        {
            msg.Write(SenderId);
            msg.Write(Message);
            msg.Write(Color.r);
            msg.Write(Color.g);
            msg.Write(Color.b);
            msg.Write(Color.a);
        }
        public override void Deserialize(NetIncomingMessage msg)
        {
            SenderId = msg.ReadInt32();
            Message = msg.ReadString();
            float r = msg.ReadFloat();
            float g = msg.ReadFloat();
            float b = msg.ReadFloat();
            float a = msg.ReadFloat();
            Color = new Color(r, g, b, a);
        }
    }

    public class Packet_ShowToastMessage : Packet
    {
        public string Message { get; set; }

        public override PacketType Type => PacketType.ShowToastMessage;
        public override void Serialize(NetOutgoingMessage msg)
        {
            msg.Write(Message);
        }
        public override void Deserialize(NetIncomingMessage msg)
        {
            Message = msg.ReadString();
        }
    }

    // * Rocket Packets
    public class Packet_CreateRocket : Packet
    {
        public double WorldTime { get; set; } = double.NaN;
        public int LocalId { get; set; } = -1;
        public int GlobalId { get; set; } = -1;
        public bool ForLaunch { get; set; } = false;
        public RocketState Rocket { get; set; }

        public override PacketType Type => PacketType.CreateRocket;
        public override void Serialize(NetOutgoingMessage msg)
        {
            msg.WriteCompressedDouble(WorldTime);
            msg.WriteCompressedInt(LocalId);
            msg.WriteCompressedInt(GlobalId);
            msg.Write(ForLaunch);
            msg.Write(Rocket);
        }
        public override void Deserialize(NetIncomingMessage msg)
        {
            WorldTime = msg.ReadCompressedDouble();
            LocalId = msg.ReadCompressedInt();
            GlobalId = msg.ReadCompressedInt();
            ForLaunch = msg.ReadBoolean();
            Rocket = msg.Read<RocketState>();
        }
    }
    public class Packet_DestroyRocket : Packet
    {
        public double WorldTime { get; set; } = double.NaN;
        public int RocketId { get; set; } = -1;
#if NET48
        public DestructionReason Reason { get; set; }
#else
        public int Reason { get; set; }
#endif

        public override PacketType Type => PacketType.DestroyRocket;
        public override void Serialize(NetOutgoingMessage msg)
        {
            msg.Write(WorldTime);
            msg.Write(RocketId);
            msg.Write((byte) Reason);
        }
        public override void Deserialize(NetIncomingMessage msg)
        {
            WorldTime = msg.ReadDouble();
            RocketId = msg.ReadInt32();
#if NET48
            Reason = (DestructionReason) msg.ReadByte();
#else
            Reason = msg.ReadByte();
#endif
        }
    }
    public class Packet_ResyncRequest : Packet
    {
        public int RocketId { get; set; } = -1;
        public string Reason { get; set; } = "";

        public override PacketType Type => PacketType.ResyncRequest;
        public override void Serialize(NetOutgoingMessage msg)
        {
            msg.Write(RocketId);
            msg.Write(Reason ?? "");
        }
        public override void Deserialize(NetIncomingMessage msg)
        {
            RocketId = msg.ReadInt32();
            Reason = msg.ReadString();
        }
    }

    public class Packet_WorldManifest : Packet
    {
        public List<int> RocketIds { get; set; } = new List<int>();

        public override PacketType Type => PacketType.WorldManifest;
        public override void Serialize(NetOutgoingMessage msg)
        {
            msg.Write((ushort) RocketIds.Count);
            foreach (int id in RocketIds) msg.Write(id);
        }
        public override void Deserialize(NetIncomingMessage msg)
        {
            int count = msg.ReadUInt16();
            RocketIds = new List<int>(count);
            for (int i = 0; i < count; i++) RocketIds.Add(msg.ReadInt32());
        }
    }

    public class Packet_StructureCheck : Packet
    {
        public int RocketId { get; set; } = -1;
        public uint Hash { get; set; }

        public override PacketType Type => PacketType.StructureCheck;
        public override void Serialize(NetOutgoingMessage msg)
        {
            msg.Write(RocketId);
            msg.Write(Hash);
        }
        public override void Deserialize(NetIncomingMessage msg)
        {
            RocketId = msg.ReadInt32();
            Hash = msg.ReadUInt32();
        }
    }

    public class Packet_UpdatePartHeat : Packet
    {
        public double WorldTime { get; set; } = double.NaN;
        public int RocketId { get; set; } = -1;
        public List<int> PartIds { get; set; } = new List<int>();
        public List<float> Temperatures { get; set; } = new List<float>();

        public override PacketType Type => PacketType.UpdatePartHeat;
        public override void Serialize(NetOutgoingMessage msg)
        {
            msg.Write(WorldTime);
            msg.Write(RocketId);
            int count = Math.Min(PartIds.Count, Temperatures.Count);
            msg.Write((ushort) count);
            for (int i = 0; i < count; i++)
            {
                msg.Write(PartIds[i]);
                msg.Write(Temperatures[i]);
            }
        }
        public override void Deserialize(NetIncomingMessage msg)
        {
            WorldTime = msg.ReadDouble();
            RocketId = msg.ReadInt32();
            int count = msg.ReadUInt16();
            PartIds = new List<int>(count);
            Temperatures = new List<float>(count);
            for (int i = 0; i < count; i++)
            {
                PartIds.Add(msg.ReadInt32());
                Temperatures.Add(msg.ReadFloat());
            }
        }
    }

    public class Packet_UpdateRocketPrimary : Packet
    {
        public double WorldTime { get; set; } = double.NaN;
        public int RocketId { get; set; } = -1;
        public NetLocation Location { get; set; }
        public float Rotation { get; set; }
        public float AngularVelocity { get; set; }

        public bool HasPrevious { get; set; }
        public double PreviousWorldTime { get; set; } = double.NaN;
        public NetLocation PreviousLocation { get; set; }
        public float PreviousRotation { get; set; }
        public float PreviousAngularVelocity { get; set; }

        public override PacketType Type => PacketType.UpdateRocketPrimary;
        public override void Serialize(NetOutgoingMessage msg)
        {
            SerializeCore(msg);
            msg.Write(HasPrevious);
            if (HasPrevious)
            {
                msg.Write(PreviousWorldTime);
                msg.Write(PreviousLocation);
                msg.Write(PreviousRotation);
                msg.Write(PreviousAngularVelocity);
            }
        }

        public void SerializeV4(NetOutgoingMessage msg)
        {
            SerializeCore(msg);
        }

        public override void Deserialize(NetIncomingMessage msg)
        {
            DeserializeCore(msg);
            HasPrevious = msg.ReadBoolean();
            if (HasPrevious)
            {
                PreviousWorldTime = msg.ReadDouble();
                PreviousLocation = msg.Read<NetLocation>();
                PreviousRotation = msg.ReadFloat();
                PreviousAngularVelocity = msg.ReadFloat();
            }
        }

        public void DeserializeV4(NetIncomingMessage msg)
        {
            DeserializeCore(msg);
            HasPrevious = false;
        }

        void SerializeCore(NetOutgoingMessage msg)
        {
            msg.Write(WorldTime);
            msg.Write(RocketId);
            msg.Write(Location);
            msg.Write(Rotation);
            msg.Write(AngularVelocity);
        }

        void DeserializeCore(NetIncomingMessage msg)
        {
            WorldTime = msg.ReadDouble();
            RocketId = msg.ReadInt32();
            Location = msg.Read<NetLocation>();
            Rotation = msg.ReadFloat();
            AngularVelocity = msg.ReadFloat();
        }
    }

    public class Packet_UpdateRocketSecondary : Packet
    {
        public double WorldTime { get; set; } = double.NaN;
        public int RocketId { get; set; } = -1;
        public float Input_Turn { get; set; }
        // * Since the directional axes differ from the raw input depending on the controlling player's camera rotation, it's easier to just send all three values.
        public Vector2 Input_Raw { get; set; }
        public Vector2 Input_Horizontal { get; set; }
        public Vector2 Input_Vertical { get; set; }
        public float ThrottlePercent { get; set; }
        public bool ThrottleOn { get; set; }
        public bool RCS { get; set; }

        public override PacketType Type => PacketType.UpdateRocketSecondary;
        public override void Serialize(NetOutgoingMessage msg)
        {
            msg.WriteCompressedDouble(WorldTime);
            msg.WriteCompressedInt(RocketId);
            msg.WriteCompressedFloat(Input_Turn);
            msg.WriteCompressedVector2(Input_Raw);
            msg.WriteCompressedVector2(Input_Horizontal);
            msg.WriteCompressedVector2(Input_Vertical);
            msg.WriteCompressedFloat(ThrottlePercent);
            msg.Write(ThrottleOn);
            msg.Write(RCS);
        }
        public override void Deserialize(NetIncomingMessage msg)
        {
            WorldTime = msg.ReadCompressedDouble();
            RocketId = msg.ReadCompressedInt();
            Input_Turn = msg.ReadCompressedFloat();
            Input_Raw = msg.ReadCompressedVector2();
            Input_Horizontal = msg.ReadCompressedVector2();
            Input_Vertical = msg.ReadCompressedVector2();
            ThrottlePercent = msg.ReadCompressedFloat();
            ThrottleOn = msg.ReadBoolean();
            RCS = msg.ReadBoolean();
        }
    }

    // * Part & Staging Packets
    public class Packet_DestroyPart : Packet
    {
        public double WorldTime { get; set; } = double.NaN;
        public int RocketId { get; set; } = -1;
        public int PartId { get; set; } = -1;
        public bool CreateExplosion { get; set; }
#if NET48
        public DestructionReason Reason { get; set; }
#else
        public int Reason { get; set; }
#endif

        public override PacketType Type => PacketType.DestroyPart;
        public override void Serialize(NetOutgoingMessage msg)
        {
            msg.Write(WorldTime);
            msg.Write(RocketId);
            msg.Write(PartId);
            msg.Write(CreateExplosion);
            msg.Write((byte) Reason);
        }
        public override void Deserialize(NetIncomingMessage msg)
        {
            WorldTime = msg.ReadDouble();
            RocketId = msg.ReadInt32();
            PartId = msg.ReadInt32();
            CreateExplosion = msg.ReadBoolean();
#if NET48
            Reason = (DestructionReason) msg.ReadByte();
#else
            Reason = msg.ReadByte();
#endif
        }
    }
    public class Packet_UpdateStaging : Packet
    {
        public double WorldTime { get; set; } = double.NaN;
        public int RocketId { get; set; } = -1;
        public List<StageState> Stages {get; set; }

        public override PacketType Type => PacketType.UpdateStaging;
        public override void Serialize(NetOutgoingMessage msg)
        {
            msg.Write(WorldTime);
            msg.Write(RocketId);
            msg.WriteCollection(Stages, msg.Write);
        }
        public override void Deserialize(NetIncomingMessage msg)
        {
            WorldTime = msg.ReadDouble();
            RocketId = msg.ReadInt32();
            Stages = msg.ReadCollection(count => new List<StageState>(count), () => msg.Read<StageState>());
        }
    }
    public class Packet_UpdatePart_EngineModule : Packet
    {
        public double WorldTime { get; set; } = double.NaN;
        public int RocketId { get; set; } = -1;
        public int PartId { get; set; } = -1;
        public bool EngineOn { get; set; }

        public override PacketType Type => PacketType.UpdatePart_EngineModule;
        public override void Serialize(NetOutgoingMessage msg)
        {
            msg.Write(WorldTime);
            msg.Write(RocketId);
            msg.Write(PartId);
            msg.Write(EngineOn);
        }
        public override void Deserialize(NetIncomingMessage msg)
        {
            WorldTime = msg.ReadDouble();
            RocketId = msg.ReadInt32();
            PartId = msg.ReadInt32();
            EngineOn = msg.ReadBoolean();
        }
    }
    public class Packet_UpdatePart_WheelModule : Packet
    {
        public double WorldTime { get; set; } = double.NaN;
        public int RocketId { get; set; } = -1;
        public int PartId { get; set; } = -1;
        public bool WheelOn { get; set; }

        public override PacketType Type => PacketType.UpdatePart_WheelModule;
        public override void Serialize(NetOutgoingMessage msg)
        {
            msg.Write(WorldTime);
            msg.Write(RocketId);
            msg.Write(PartId);
            msg.Write(WheelOn);
        }
        public override void Deserialize(NetIncomingMessage msg)
        {
            WorldTime = msg.ReadDouble();
            RocketId = msg.ReadInt32();
            PartId = msg.ReadInt32();
            WheelOn = msg.ReadBoolean();
        }
    }
    public class Packet_UpdatePart_BoosterModule : Packet
    {
        public double WorldTime { get; set; } = double.NaN;
        public int RocketId { get; set; } = -1;
        public int PartId { get; set; } = -1;
        public bool Primed { get; set; }
        public float Throttle { get; set; }
        public float FuelPercent { get; set; }

        public override PacketType Type => PacketType.UpdatePart_BoosterModule;
        public override void Serialize(NetOutgoingMessage msg)
        {
            msg.Write(WorldTime);
            msg.Write(RocketId);
            msg.Write(PartId);
            msg.Write(Primed);
            msg.Write(Throttle);
            msg.Write(FuelPercent);
        }
        public override void Deserialize(NetIncomingMessage msg)
        {
            WorldTime = msg.ReadDouble();
            RocketId = msg.ReadInt32();
            PartId = msg.ReadInt32();
            Primed = msg.ReadBoolean();
            Throttle = msg.ReadFloat();
            FuelPercent = msg.ReadFloat();
        }
    }
    public class Packet_UpdatePart_ParachuteModule : Packet
    {
        public double WorldTime { get; set; } = double.NaN;
        public int RocketId { get; set; } = -1;
        public int PartId { get; set; } = -1;
        public float State { get; set; }
        public float TargetState { get; set; }

        public override PacketType Type => PacketType.UpdatePart_ParachuteModule;
        public override void Serialize(NetOutgoingMessage msg)
        {
            msg.Write(WorldTime);
            msg.Write(RocketId);
            msg.Write(PartId);
            msg.Write(State);
            msg.Write(TargetState);
        }
        public override void Deserialize(NetIncomingMessage msg)
        {
            WorldTime = msg.ReadDouble();
            RocketId = msg.ReadInt32();
            PartId = msg.ReadInt32();
            State = msg.ReadFloat();
            TargetState = msg.ReadFloat();
        }
    }
    public class Packet_UpdatePart_MoveModule : Packet
    {
        public double WorldTime { get; set; } = double.NaN;
        public int RocketId { get; set; } = -1;
        public int PartId { get; set; } = -1;
        public float Time { get; set; }
        public float TargetTime { get; set; }

        public override PacketType Type => PacketType.UpdatePart_MoveModule;
        public override void Serialize(NetOutgoingMessage msg)
        {
            msg.Write(WorldTime);
            msg.Write(RocketId);
            msg.Write(PartId);
            msg.Write(Time);
            msg.Write(TargetTime);
        }
        public override void Deserialize(NetIncomingMessage msg)
        {
            WorldTime = msg.ReadDouble();
            RocketId = msg.ReadInt32();
            PartId = msg.ReadInt32();
            Time = msg.ReadFloat();
            TargetTime = msg.ReadFloat();
        }
    }

    public class Packet_UpdatePart_ResourceModule : Packet
    {
        public double WorldTime { get; set; } = double.NaN;
        public int RocketId { get; set; } = -1;
        public double ResourcePercent { get; set; }
        public HashSet<int> PartIds { get; set; }

        public override PacketType Type => PacketType.UpdatePart_ResourceModule;
        public override void Serialize(NetOutgoingMessage msg)
        {
            msg.Write(WorldTime);
            msg.Write(RocketId);
            msg.Write(ResourcePercent);
            msg.WriteCollection(PartIds, msg.Write);
        }
        public override void Deserialize(NetIncomingMessage msg)
        {
            WorldTime = msg.ReadDouble();
            RocketId = msg.ReadInt32();
            ResourcePercent = msg.ReadDouble();
            PartIds = msg.ReadCollection(count => new HashSet<int>(count), msg.ReadInt32);
        }
    }

    public class Packet_UpdateCheatStatus : Packet
    {
        public bool InfiniteFuel { get; set; }
        public bool NoAtmosphericDrag { get; set; }
        public bool UnbreakableParts { get; set; }
        public bool NoGravity { get; set; }
        public bool NoHeatDamage { get; set; }
        public bool NoBurnMarks { get; set; }
        public bool InfiniteBuildArea { get; set; }
        public bool PartClipping { get; set; }

        public override PacketType Type => PacketType.UpdateCheatStatus;
        public override void Serialize(NetOutgoingMessage msg)
        {
            msg.Write(InfiniteFuel);
            msg.Write(NoAtmosphericDrag);
            msg.Write(UnbreakableParts);
            msg.Write(NoGravity);
            msg.Write(NoHeatDamage);
            msg.Write(NoBurnMarks);
            msg.Write(InfiniteBuildArea);
            msg.Write(PartClipping);
        }
        public override void Deserialize(NetIncomingMessage msg)
        {
            InfiniteFuel = msg.ReadBoolean();
            NoAtmosphericDrag = msg.ReadBoolean();
            UnbreakableParts = msg.ReadBoolean();
            NoGravity = msg.ReadBoolean();
            NoHeatDamage = msg.ReadBoolean();
            NoBurnMarks = msg.ReadBoolean();
            InfiniteBuildArea = msg.ReadBoolean();
            PartClipping = msg.ReadBoolean();
        }
    }

    // * Time Warp Packets

    public class Packet_TimeWarpRequest : Packet
    {
        public float TimeScale { get; set; }
        public string RequesterName { get; set; }
        public bool PhysicsWarp { get; set; }

        public override PacketType Type => PacketType.TimeWarpRequest;
        public override void Serialize(NetOutgoingMessage msg)
        {
            msg.Write(TimeScale);
            msg.Write(RequesterName);
            msg.Write(PhysicsWarp);
        }
        public override void Deserialize(NetIncomingMessage msg)
        {
            TimeScale = msg.ReadFloat();
            RequesterName = msg.ReadString();
            PhysicsWarp = msg.ReadBoolean();
        }
    }

    public class Packet_TimeWarpVote : Packet
    {
        public float TimeScale { get; set; }
        public string RequesterName { get; set; }
        public int VoteId { get; set; }
        public bool PhysicsWarp { get; set; }

        public override PacketType Type => PacketType.TimeWarpVote;
        public override void Serialize(NetOutgoingMessage msg)
        {
            msg.Write(TimeScale);
            msg.Write(RequesterName);
            msg.Write(VoteId);
            msg.Write(PhysicsWarp);
        }
        public override void Deserialize(NetIncomingMessage msg)
        {
            TimeScale = msg.ReadFloat();
            RequesterName = msg.ReadString();
            VoteId = msg.ReadInt32();
            PhysicsWarp = msg.ReadBoolean();
        }
    }

    public class Packet_TimeWarpVoteResponse : Packet
    {
        public int VoteId { get; set; }
        public bool Agreed { get; set; }

        public override PacketType Type => PacketType.TimeWarpVoteResponse;
        public override void Serialize(NetOutgoingMessage msg)
        {
            msg.Write(VoteId);
            msg.Write(Agreed);
        }
        public override void Deserialize(NetIncomingMessage msg)
        {
            VoteId = msg.ReadInt32();
            Agreed = msg.ReadBoolean();
        }
    }

    public class Packet_TimeWarpResult : Packet
    {
        public int VoteId { get; set; }
        public bool Approved { get; set; }
        public float TimeScale { get; set; }
        public bool PhysicsWarp { get; set; }
        public string StopperName { get; set; } = "";
        // 拒绝者名字
        public string RejecterName { get; set; } = "";

        public override PacketType Type => PacketType.TimeWarpResult;
        public override void Serialize(NetOutgoingMessage msg)
        {
            msg.Write(VoteId);
            msg.Write(Approved);
            msg.Write(TimeScale);
            msg.Write(PhysicsWarp);
            msg.Write(StopperName);
            msg.Write(RejecterName);
        }
        public override void Deserialize(NetIncomingMessage msg)
        {
            VoteId = msg.ReadInt32();
            Approved = msg.ReadBoolean();
            TimeScale = msg.ReadFloat();
            PhysicsWarp = msg.ReadBoolean();
            StopperName = msg.ReadString();
            RejecterName = msg.ReadString();
        }
    }

    // * Planets Pack Packets
    public class Packet_PlanetsPackRequest : Packet
    {
        public string PackName { get; set; } = "";

        public override PacketType Type => PacketType.PlanetsPackRequest;
        public override void Serialize(NetOutgoingMessage msg)
        {
            msg.Write(PackName);
        }
        public override void Deserialize(NetIncomingMessage msg)
        {
            PackName = msg.ReadString();
        }
    }

    public class Packet_PlanetsPackData : Packet
    {
        public string PackName { get; set; } = "";
        public string Hash { get; set; } = "";
        public int ChunkIndex { get; set; }
        public int ChunkCount { get; set; }
        public byte[] Data { get; set; }

        public override PacketType Type => PacketType.PlanetsPackData;
        public override void Serialize(NetOutgoingMessage msg)
        {
            msg.Write(PackName);
            msg.Write(Hash);
            msg.Write(ChunkIndex);
            msg.Write(ChunkCount);
            msg.Write(Data);
        }
        public override void Deserialize(NetIncomingMessage msg)
        {
            PackName = msg.ReadString();
            Hash = msg.ReadString();
            ChunkIndex = msg.ReadInt32();
            ChunkCount = msg.ReadInt32();
            Data = msg.ReadBytes(msg.ReadInt32());
        }
    }

    public class Packet_ClientReady : Packet
    {
        public override PacketType Type => PacketType.ClientReady;
        public override void Serialize(NetOutgoingMessage msg) { }
        public override void Deserialize(NetIncomingMessage msg) { }
    }
}