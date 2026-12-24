using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading.Channels;
using Godot;
using Steamworks;
using MegaCrit.Sts2.Core.Multiplayer.Transport.Steam;
using MegaCrit.Sts2.Core.Platform.Steam;

namespace DirectPartySync.Infrastructure;

internal enum RateMode { Adaptive, Fixed, Range }

internal static partial class SteamParty
{
    // Applies to this one connection only; nothing global is changed, so the game's traffic is left alone.
    private static void Tune(HSteamNetConnection connection)
    {
        if (Mode == RateMode.Range)
        {
            // Leave the choice to Steam between a floor slow lines can take and a high ceiling.
            Set(ESteamNetworkingConfigValue.k_ESteamNetworkingConfig_SendRateMin, Slowest);
            Set(ESteamNetworkingConfigValue.k_ESteamNetworkingConfig_SendRateMax, Fastest);
        }
        else SetRate(connection, Rate);
        Set(ESteamNetworkingConfigValue.k_ESteamNetworkingConfig_SendBufferSize, SendBuffer);
        Set(ESteamNetworkingConfigValue.k_ESteamNetworkingConfig_NagleTime, 0);
        Set(ESteamNetworkingConfigValue.k_ESteamNetworkingConfig_RecvBufferSize, ReceiveBuffer);
        Set(ESteamNetworkingConfigValue.k_ESteamNetworkingConfig_RecvBufferMessages, ReceiveMessages);
        Set(ESteamNetworkingConfigValue.k_ESteamNetworkingConfig_P2P_Transport_SDR_Penalty, RelayPenalty);

        void Set(ESteamNetworkingConfigValue setting, int number) => Configure(connection, setting, number);
    }

    private static void SetRate(HSteamNetConnection connection, int bytesPerSecond)
    {
        Configure(connection, ESteamNetworkingConfigValue.k_ESteamNetworkingConfig_SendRateMin, bytesPerSecond);
        Configure(connection, ESteamNetworkingConfigValue.k_ESteamNetworkingConfig_SendRateMax, bytesPerSecond);
    }

    private static void Configure(HSteamNetConnection connection, ESteamNetworkingConfigValue setting, int number)
    {
            var value = GCHandle.Alloc(number, GCHandleType.Pinned);
            try
            {
                if (!SteamNetworkingUtils.SetConfigValue(setting, ESteamNetworkingConfigScope.k_ESteamNetworkingConfig_Connection,
                        (IntPtr)connection.m_HSteamNetConnection, ESteamNetworkingConfigDataType.k_ESteamNetworkingConfig_Int32,
                        value.AddrOfPinnedObject()))
                    GD.PushWarning($"[DPS Steam] {setting} = {number} was refused");
            }
            finally { value.Free(); }
    }

    // Once a second while sending. The rate is a cap set here, so it follows what actually gets through: kept above
    // it while probing, never cut far below it. Packet loss alone is no sign of a full line (a relayed connection
    // loses some all the time), and treating it as one pinned a fast line at about 1 MiB/s.
    private static void Adapt(Pipe pipe)
    {
        var status = new SteamNetConnectionRealTimeStatus_t();
        var lane = new SteamNetConnectionRealTimeLaneStatus_t();
        if (SteamNetworkingSockets.GetConnectionRealTimeStatus(pipe.Connection, ref status, 0, ref lane) != EResult.k_EResultOK)
            return;
        // What got through since the last look: everything queued so far less what still waits or is unanswered.
        long through = (long)pipe.Chunks * MaxPayload - status.m_cbPendingReliable - status.m_cbSentUnackedReliable;
        double delivered = Math.Max(0, through - pipe.Through) / Math.Max(0.5, pipe.AdaptSpan.TotalSeconds);
        pipe.Through = Math.Max(through, pipe.Through);
        int before = pipe.Speed;
        if (status.m_cbPendingReliable > pipe.Speed / 4)
        {
            double next = delivered > pipe.Speed * 0.6
                ? pipe.Speed * 1.5
                : Math.Max(pipe.Speed * 0.8, delivered * 1.5);
            pipe.Speed = (int)Math.Clamp(next, Floor, Fastest);
        }
        if (pipe.Speed != before) SetRate(pipe.Connection, pipe.Speed);
    }

    // What Steam really uses, read back from it.
    private static string Settings(HSteamNetConnection connection)
    {
        return string.Join(" ", new[]
        {
            ESteamNetworkingConfigValue.k_ESteamNetworkingConfig_SendRateMin,
            ESteamNetworkingConfigValue.k_ESteamNetworkingConfig_SendRateMax,
            ESteamNetworkingConfigValue.k_ESteamNetworkingConfig_SendBufferSize,
            ESteamNetworkingConfigValue.k_ESteamNetworkingConfig_NagleTime,
            ESteamNetworkingConfigValue.k_ESteamNetworkingConfig_RecvBufferSize,
            ESteamNetworkingConfigValue.k_ESteamNetworkingConfig_RecvBufferMessages,
            ESteamNetworkingConfigValue.k_ESteamNetworkingConfig_P2P_Transport_SDR_Penalty
        }.Select(setting => $"{setting.ToString().Replace("k_ESteamNetworkingConfig_", "")}={Read(setting)}"));

        string Read(ESteamNetworkingConfigValue setting)
        {
            var result = Marshal.AllocHGlobal(sizeof(int));
            try
            {
                ulong size = sizeof(int);
                var got = SteamNetworkingUtils.GetConfigValue(setting, ESteamNetworkingConfigScope.k_ESteamNetworkingConfig_Connection,
                    (IntPtr)connection.m_HSteamNetConnection, out _, result, ref size);
                return got > 0 ? Marshal.ReadInt32(result).ToString(System.Globalization.CultureInfo.InvariantCulture) : got.ToString();
            }
            finally { Marshal.FreeHGlobal(result); }
        }
    }

    private static void Measure(Pipe pipe)
    {
        var status = new SteamNetConnectionRealTimeStatus_t();
        var lane = new SteamNetConnectionRealTimeLaneStatus_t();
        if (SteamNetworkingSockets.GetConnectionRealTimeStatus(pipe.Connection, ref status, 0, ref lane) != EResult.k_EResultOK ||
            !SteamNetworkingSockets.GetConnectionInfo(pipe.Connection, out var info)) return;
        // k_nSteamNetworkConnectionInfoFlags_Relayed
        string route = (info.m_nFlags & 16) != 0 ? "relayed" : "direct";
        GD.Print($"[DPS Steam] {route} quality={status.m_flConnectionQualityLocal:N2}/{status.m_flConnectionQualityRemote:N2} ping={status.m_nPing}ms rate={status.m_nSendRateBytesPerSecond / 1048576.0:N2}MiB/s " +
            $"out={status.m_flOutBytesPerSec / 1048576.0:N2}MiB/s in={status.m_flInBytesPerSec / 1048576.0:N2}MiB/s " +
            $"pending={status.m_cbPendingReliable / 1024}KiB unacked={status.m_cbSentUnackedReliable / 1024}KiB " +
            $"queueWait={pipe.Waited.TotalSeconds:N1}s/{pipe.Waits} chunks={pipe.Chunks}");
    }
}
