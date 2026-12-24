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

using GenOnlineService.Api;
using GenOnlineService.Realtime;
using System.Text.Json.Serialization;

namespace GenOnlineService.Rest
{
	public enum MyMatchResult { Win, Loss }

	// One player or AI of the match. user_id is left out for an AI and a removed account, whose name is empty.
	// name is the one the player had in the match, tag is the account's current tag
	public sealed record MyMatchPlayer
	{
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public long? UserId { get; init; }
		public string Name { get; init; } = "";
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? Tag { get; init; }

		// 1 and -2 are observers
		public int Side { get; init; }
		public int Color { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public int? Team { get; init; }
		public bool Ai { get; init; }

		// Left out for an observer and a match without a stored result
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public MyMatchResult? Result { get; init; }
	}

	// What a player may see of a match they were in: never files, client builds, anti-cheat data, sessions or the lobby owner.
	// side, result, duration_s and desynced are those of the caller
	public sealed record MyMatchResponse
	{
		public long Id { get; init; }
		public LobbyType Type { get; init; }

		// zerohour or generals, left out for a match stored before the game was recorded
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? Game { get; init; }
		public string RosterType { get; init; } = "";
		public MapRef Map { get; init; } = new MapRef();
		public DateTime StartedAt { get; init; }
		public DateTime FinishedAt { get; init; }

		// Left out when the game of the caller never reported the match
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public uint? DurationS { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public int? Side { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public MyMatchResult? Result { get; init; }
		public bool Desynced { get; init; }
		public IReadOnlyList<MyMatchPlayer> Players { get; init; } = [];

		// The entry is a finished match, tags maps a user id to its stored name_tag
		public static MyMatchResponse Of(MatchHistory_Entry entry, IReadOnlyDictionary<long, int> tags, long me)
		{
			List<MatchdataMemberModel> members = entry.members.Where(member => member != null).Select(member => member!.Value).ToList();
			MatchdataMemberModel? mine = members.Where(member => member.user_id == me).Select(member => (MatchdataMemberModel?)member).FirstOrDefault();
			return new MyMatchResponse
			{
				Id = entry.match_id,
				Type = entry.lobby_type == ELobbyType.QuickMatch ? LobbyType.QuickMatch : LobbyType.Custom,
				Game = entry.game,
				RosterType = entry.match_roster_type,
				Map = new MapRef { Name = entry.map_name, Path = entry.map_path, Official = entry.is_official_map },
				StartedAt = MatchResponse.ParseTime(entry.time_started),
				FinishedAt = MatchResponse.ParseTime(entry.time_finished),
				DurationS = mine?.duration,
				Side = mine?.side,
				Result = mine == null ? null : ResultOf(mine.Value),
				Desynced = mine?.desynced ?? false,
				Players = members.Where(member => member.user_id > 0 || member.slot_state is not (EPlayerType.SLOT_OPEN or EPlayerType.SLOT_CLOSED)).Select(member => new MyMatchPlayer
				{
					UserId = member.user_id > 0 ? member.user_id : null,
					Name = member.display_name,
					Tag = member.user_id > 0 && tags.TryGetValue(member.user_id, out int tag) ? PlayerTags.Of(tag) : null,
					Side = member.side,
					Color = member.color,
					Team = member.team < 0 ? null : member.team,
					Ai = member.slot_state is EPlayerType.SLOT_EASY_AI or EPlayerType.SLOT_MED_AI or EPlayerType.SLOT_BRUTAL_AI,
					Result = ResultOf(member)
				}).ToArray()
			};
		}

		// The report of an observer stores a loss, which says nothing about them
		private static MyMatchResult? ResultOf(MatchdataMemberModel member) =>
			member.side is ClientFeatures.ObserverSide or Constants.OBSERVER_SIDE_VALUE ? null : member.result switch
			{
				MatchResults.Win => MyMatchResult.Win,
				MatchResults.Loss => MyMatchResult.Loss,
				_ => null
			};
	}
}
