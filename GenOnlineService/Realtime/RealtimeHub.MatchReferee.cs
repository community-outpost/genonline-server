using System.Linq;
using System.Threading.Tasks;

namespace GenOnlineService.Realtime;

public sealed partial class RealtimeHub
{
    public async Task ReportMatchHealth(ReportMatchHealthRequest request)
    {
        if (RequireAccess(ESessionAccessType.Gameplay) != null || CurrentLobby() is not Lobby lobby)
        {
            return;
        }

        MatchRefereeDelivery? delivery = await lobby.ReportMatchHealthAsync(Session, Connection, request);
        if (delivery != null)
        {
            await Task.WhenAll(delivery.Recipients.Select(session => RealtimeOut.Session(session).MatchReferee(delivery.Event)));
        }
    }
}
