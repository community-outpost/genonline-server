using System.Threading.Tasks;
using GenOnlineService.Contracts;

namespace GenOnlineService.Realtime;

public sealed partial class RealtimeHub
{
    public Task BridgePacket(BridgePacketRequest request)
    {
        if (request == null || RequireAccess(ESessionAccessType.Gameplay) != null || MatchLobby(request.MatchId) is not Lobby lobby)
            return Task.CompletedTask;

        return lobby.EnqueueBridgePacketAsync(Connection, request);
    }
}
