using System.Linq;
using System.Threading.Tasks;
using GenOnlineService.Contracts;

namespace GenOnlineService.Realtime;

public sealed partial class RealtimeHub
{
    public async Task ReportMatchHealth(ReportMatchHealthRequest request)
    {
        if (request == null || RequireAccess(ESessionAccessType.Gameplay) != null || MatchLobby(request.MatchId) is not Lobby lobby)
        {
            return;
        }

        MatchRefereeDelivery? delivery = await lobby.ReportMatchHealthAsync(Session, Connection, request);
        if (delivery != null)
        {
            foreach (MatchRefereeNotice notice in delivery.Notices)
                RealtimeOut.Fire(RealtimeOut.Session(m_sessions, notice.Session).MatchReferee(notice.Event));
        }
    }

    // A player whose seat the lobby dropped still plays the match of its lobby.
    private Lobby? MatchLobby(long matchId) =>
        CurrentLobby() is Lobby lobby && (long)lobby.MatchID == matchId ? lobby : m_lobbyManager.GetLobbyOfMatch(matchId);
}
