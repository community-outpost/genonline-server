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

namespace GenOnlineService
{
	// What a finished match adds to the stats of its players
	internal static class MatchStatRules
	{
		// The side of a match player is the player template index that keys every per general block, as in the retail score screen
		private const int FirstPlayableSide = 2;

		// Observers keep -2 until they report and then report the observer template
		private static List<MatchPlayer> ActivePlayers(IReadOnlyCollection<MatchPlayer> players) =>
			players.Where(p => p.Side != -2 && p.Side != Constants.OBSERVER_SIDE_VALUE).ToList();

		// Only a player report stores the duration, so a player without one never finished the match on their side
		internal static MatchOutcome OutcomeOf(MatchPlayer player, MatchPlayerDetails details)
		{
			if (details.desynced)
			{
				return MatchOutcome.Desync;
			}
			bool won = player.Result == MatchResults.Win;
			if (details.duration == null && !won)
			{
				return MatchOutcome.Disconnect;
			}
			return won ? MatchOutcome.Win : MatchOutcome.Loss;
		}

		// The outcome of each human player of a finished match that tracks stats, keyed by user
		internal static Dictionary<long, MatchOutcome> MatchOutcomes(Match match, IReadOnlyCollection<MatchPlayer> players)
		{
			Dictionary<long, MatchOutcome> result = new();
			if (!match.TrackStats)
			{
				return result;
			}
			foreach (MatchPlayer player in ActivePlayers(players))
			{
				if (player.UserId is long userId && userId > 0)
				{
					result[userId] = OutcomeOf(player, Database.MatchHistory.ReadDetails(player.Details));
				}
			}
			return result;
		}

		// The stat increments a finished match gives each human player, keyed by user and stat index
		internal static Dictionary<long, Dictionary<int, int>> MatchStatDeltas(Match match, IReadOnlyCollection<MatchPlayer> players)
		{
			Dictionary<long, Dictionary<int, int>> result = new();
			if (!match.TrackStats)
			{
				return result;
			}

			List<MatchPlayer> active = ActivePlayers(players);
			EStatIndex? sizeBlock = active.Count switch
			{
				2 => EStatIndex.GAMESOF2P_PER_GENERAL_0,
				3 => EStatIndex.GAMESOF3P_PER_GENERAL_0,
				4 => EStatIndex.GAMESOF4P_PER_GENERAL_0,
				5 => EStatIndex.GAMESOF5P_PER_GENERAL_0,
				6 => EStatIndex.GAMESOF6P_PER_GENERAL_0,
				7 => EStatIndex.GAMESOF7P_PER_GENERAL_0,
				8 => EStatIndex.GAMESOF8P_PER_GENERAL_0,
				_ => null
			};

			foreach (MatchPlayer player in active)
			{
				if (player.UserId is not long userId || userId <= 0)
				{
					continue;
				}

				MatchPlayerDetails details = Database.MatchHistory.ReadDetails(player.Details);
				bool knownGeneral = player.Side >= FirstPlayableSide && player.Side < PlayerStatColumns.GeneralsPerBlock;
				int general = knownGeneral ? player.Side!.Value : 0;
				Dictionary<int, int> deltas = new();
				void Add(EStatIndex block, int amount)
				{
					if (amount > 0)
					{
						int key = (int)block + general;
						deltas[key] = deltas.GetValueOrDefault(key) + amount;
					}
				}

				Add(OutcomeOf(player, details) switch
				{
					MatchOutcome.Desync => EStatIndex.DESYNCS_PER_GENERAL_0,
					MatchOutcome.Disconnect => EStatIndex.DISCONS_PER_GENERAL_0,
					MatchOutcome.Win => EStatIndex.WINS_PER_GENERAL_0,
					_ => EStatIndex.LOSSES_PER_GENERAL_0
				}, 1);

				// A random player who never reported has no general, so the result lands on index 0 and no general gains the game
				if (knownGeneral)
				{
					Add(EStatIndex.GAMES_PER_GENERAL_0, 1);
					Add(EStatIndex.DURATION_PER_GENERAL_0, (int)((details.duration ?? 0) / 60));
					Add(EStatIndex.UNITSBUILT_PER_GENERAL_0, details.units_built);
					Add(EStatIndex.UNITSKILLED_PER_GENERAL_0, details.units_killed);
					Add(EStatIndex.UNITSLOST_PER_GENERAL_0, details.units_lost);
					Add(EStatIndex.BUILDINGSBUILT_PER_GENERAL_0, details.buildings_built);
					Add(EStatIndex.BUILDINGSKILLED_PER_GENERAL_0, details.buildings_killed);
					Add(EStatIndex.BUILDINGSLOST_PER_GENERAL_0, details.buildings_lost);
					Add(EStatIndex.EARNINGS_PER_GENERAL_0, details.total_money);
					Add(match.LobbyType == ELobbyType.QuickMatch ? EStatIndex.QUICKMATCHES_PER_GENERAL_0 : EStatIndex.CUSTOMGAMES_PER_GENERAL_0, 1);
					if (sizeBlock != null)
					{
						Add(sizeBlock.Value, 1);
					}
				}

				result[userId] = deltas;
			}

			return result;
		}
	}
}
