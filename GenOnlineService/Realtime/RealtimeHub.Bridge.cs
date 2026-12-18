using System.Threading.Tasks;

namespace GenOnlineService.Realtime;

public sealed partial class RealtimeHub
{
    public Task BridgePacket(BridgePacketRequest request)
    {
        if (request == null || RequireAccess(ESessionAccessType.Gameplay) != null || CurrentLobby() is not Lobby lobby)
            return Task.CompletedTask;

        return lobby.EnqueueBridgePacketAsync(Connection, request);
    }
}
