/*
**    GeneralsOnline Game Services - Backend Services for Command & Conquer Generals Online: Zero Hour
**    Copyright (C) 2025  GeneralsOnline Development Team
**
**    This program is free software: you can redistribute it and/or modify
**    it under the terms of the GNU Affero General Public License as
**    published by the Free Software Foundation, either version 3 of the
**    License, or (at your option) any later version.
**
**    This program is distributed in the hope that it will be useful,
**    but WITHOUT ANY WARRANTY; without even the implied warranty of
**    MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
**    GNU Affero General Public License for more details.
**
**    You should have received a copy of the GNU Affero General Public License
**    along with this program.  If not, see <https://www.gnu.org/licenses/>.
*/

using Database;

namespace GenOnlineService
{
	// The rules on who won a match and where it is rated, decided from the stored slots and the reports of the players
	public static class MatchOutcomes
	{
		/// <summary>
		/// The slots allowed to win the timestamp fallback below. A player who reported won=false has
		/// conceded, so when they disconnected says nothing about the result - drop them and let the
		/// remaining player take it. Only a reported LOSS drops a player: a reported win that never
		/// reached the row is why we are in this fallback at all, and must not count against them.
		///
		/// 1v1 only. In teams or FFA a concession does not identify a winner, so those keep comparing
		/// every active slot as before. Same if every player conceded, or if none did - there is either
		/// nothing left to choose between or nothing to go on.
		/// </summary>
		public static List<int> BuildFallbackCandidates(
			IReadOnlyDictionary<int, MatchdataMemberModel> members,
			string strMatchRosterType,
			IReadOnlyDictionary<Int64, bool> reportedOutcomes)
		{
			// Observers and AI/placeholder slots (user_id <= 0) never quit the game and must not be
			// selected as "last to leave = winner" - the same filter the fallback loop applies.
			List<int> lstActiveSlots = new();
			List<int> lstCandidateSlots = new();

			foreach (var member in members)
			{
				if (member.Value.side == Constants.OBSERVER_SIDE_VALUE || member.Value.user_id <= 0)
					continue;

				lstActiveSlots.Add(member.Key);

				if (reportedOutcomes.TryGetValue(member.Value.user_id, out bool bReportedWon) && !bReportedWon)
					continue;

				lstCandidateSlots.Add(member.Key);
			}

			// Roster type was computed back at match start, so leaving early cannot change it. The slot
			// count is checked too, in case the stored value and the actual slots disagree.
			if (strMatchRosterType != "1v1" || lstActiveSlots.Count != 2)
				return lstActiveSlots;

			return lstCandidateSlots.Count > 0 ? lstCandidateSlots : lstActiveSlots;
		}

		// Every client compares CRCs, so a real desync is reported on both sides and one side alone cannot void a match
		public static bool IsConfirmedDesync(IReadOnlyDictionary<int, MatchdataMemberModel> members)
		{
			return members
				.Where(m => m.Value.desynced && m.Value.side != Constants.OBSERVER_SIDE_VALUE)
				.Select(m => m.Value.team != -1 ? m.Value.team : -1000 - m.Key)
				.Distinct()
				.Count() >= 2;
		}

		private static int GroupOf(int slot, MatchdataMemberModel member) => member.team != -1 ? member.team : -1000 - slot;

		/// <summary>
		/// Decides a match with AI that no human reported winning, where the abandon timestamps cannot: an AI never
		/// leaves, so "last human to leave" would hand a win to players who lost to it. Null when the rule does not apply
		/// and the timestamp fallback should run (no AI, or humans on opposing sides with a report still missing).
		///
		/// It applies when every active human reported a loss, or when the humans all share one side so there is no human
		/// opponent to compare them with. No human wins either way. The AI side takes the win only when every human
		/// reported a loss and exactly one side has no human on it; otherwise nobody is known to have won.
		/// </summary>
		public static IReadOnlySet<int>? WinnersAgainstAi(
			IReadOnlyDictionary<int, MatchdataMemberModel> members,
			IReadOnlyDictionary<Int64, bool> reportedOutcomes)
		{
			var active = members.Where(m => m.Value.side != Constants.OBSERVER_SIDE_VALUE).ToList();
			var ai = active.Where(m => MatchHistory.IsAi(m.Value.slot_state)).ToList();
			var humans = active.Where(m => m.Value.user_id > 0).ToList();
			if (ai.Count == 0 || humans.Count == 0)
				return null;

			HashSet<int> humanSides = humans.Select(m => GroupOf(m.Key, m.Value)).ToHashSet();
			bool everyHumanLost = humans.All(m => reportedOutcomes.TryGetValue(m.Value.user_id, out bool won) && !won);
			if (!everyHumanLost && humanSides.Count > 1)
				return null;

			var aiSides = ai.Where(m => !humanSides.Contains(GroupOf(m.Key, m.Value))).GroupBy(m => GroupOf(m.Key, m.Value)).ToList();
			return everyHumanLost && aiSides.Count == 1 ? aiSides[0].Select(m => m.Key).ToHashSet() : new HashSet<int>();
		}

		// A unique largest group of reported winners wins; ties or no winner groups fall back to abandon timestamps. (null, -1) when inconclusive
		internal static (int? Team, int Slot) ConclusiveWinner(IReadOnlyDictionary<int, MatchdataMemberModel> members)
		{
			Dictionary<int, List<int>> winGroups = new();
			foreach (var kv in members)
			{
				var model = kv.Value;
				if (model.side == Constants.OBSERVER_SIDE_VALUE || !model.won)
					continue;

				int groupKey = model.team != -1 ? model.team : -1000 - kv.Key;
				if (!winGroups.TryGetValue(groupKey, out var slotList))
				{
					slotList = new List<int>();
					winGroups[groupKey] = slotList;
				}
				slotList.Add(kv.Key);
			}

			if (winGroups.Count == 0)
				return (null, -1);

			int maxCount = winGroups.Values.Max(g => g.Count);
			var topGroups = winGroups.Where(g => g.Value.Count == maxCount).ToList();
			if (topGroups.Count != 1)
				return (null, -1);

			var winningGroup = topGroups[0];
			return winningGroup.Key > -1000 ? (winningGroup.Key, -1) : (null, winningGroup.Value[0]);
		}

		// A launch that fails at the match keys leaves within a second, so these seconds keep a real game out of the rule
		internal static readonly TimeSpan NeverStartedWindow = TimeSpan.FromSeconds(10);

		// No player saved a game duration and the match ended at once: the game never ran, so nobody won or lost
		internal static bool NeverStarted(IReadOnlyDictionary<int, MatchdataMemberModel> members, TimeSpan ran) =>
			ran < NeverStartedWindow && !members.Values.Any(m => m.side != Constants.OBSERVER_SIDE_VALUE && m.duration != null);

		// The saved reports alone decide the winner, so who leaves the lobby later cannot change it
		internal static bool IsDecidedByReports(IReadOnlyDictionary<int, MatchdataMemberModel> members) =>
			members.Count > 0 && (IsConfirmedDesync(members) || ConclusiveWinner(members) is not (null, -1));

		// A game goes to the external leaderboard once it has a rating address there; until then Generals is rated here. A match with an
		// AI goes to neither: it says nothing about how its players rank against each other
		public static bool PublishesExternally(string? game, bool hasAi) => !hasAi && game != null && (game == ClientGames.ZeroHour || ExternalLeaderboardsClient.Rates(game));

		public static bool RatesLocally(string game, bool hasAi) => !hasAi && game == ClientGames.Generals;
	}
}
