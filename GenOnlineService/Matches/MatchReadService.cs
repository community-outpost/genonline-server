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

using GenOnlineService.Identity;
using GenOnlineService.Investigation;
using GenOnlineService.Names;
using GenOnlineService.Rest;
using Microsoft.EntityFrameworkCore;

namespace GenOnlineService
{
	// One page of matches with the current tag of each player in it
	public sealed record MatchFeedResult(MatchFeedPage Page, IReadOnlyDictionary<long, int> Tags);

	// The match pages: lists of finished matches and one match, with the parts only staff may see when the caller asks for them
	public sealed class MatchReadService(IDbContextFactory<AppDbContext> dbFactory, AuditRepository audit, MatchRepository matches, UserRepository users, DisplayNameRepository names,
		AntiCheatRepository antiCheat, InspectionRepository inspection, StaffMatchRepository staffRows)
	{
		// null when the list is of a player who has no account
		public async Task<MatchFeedResult?> FeedAsync(MatchFeedQuery query, long? player, CancellationToken cancellationToken = default)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync(cancellationToken);
			if (player is long userID && !await users.Exists(db, userID))
			{
				return null;
			}

			MatchFeedPage page = await matches.GetMatchFeed(db, query, cancellationToken);
			return new MatchFeedResult(page, await TagsOf(db, page.Matches.SelectMany(MatchResponse.UserIdsOf)));
		}

		// null when there is no such match. The sessions are read only for an inspector, who the audit log then names
		public async Task<MatchResponse?> GetAsync(long matchID, Database.ModerationActor? inspector, bool withModules, StaffEnrichment enrichment, CancellationToken cancellationToken = default)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync(cancellationToken);
			MatchHistory_Entry? entry = await matches.LoadMatchHistoryEntryAsync(db, matchID, cancellationToken);
			if (entry == null)
			{
				return null;
			}

			MatchResponse response = WithAnticheat(MatchResponse.Of(entry, await TagsOf(db, MatchResponse.UserIdsOf(entry))),
				await matches.LoadAnticheatStateAsync(db, matchID, cancellationToken));
			if (inspector != null)
			{
				response = await WithSessions(db, response, inspector, enrichment, cancellationToken);
			}
			return withModules ? await WithModules(db, response, cancellationToken) : response;
		}

		// Running and finished matches for the staff pages, newest first
		public async Task<(Database.StaffMatchList List, StaffMatchListResponse Response)> SearchAsync(StaffMatchListArgs args, bool antiCheat, int skip, int take, CancellationToken cancellationToken = default)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync(cancellationToken);
			List<long>? playerIDs = args.Player == null ? null : await users.PlayersNamed(db, args.Player, cancellationToken);
			Database.StaffMatchList list = await staffRows.ListAsync(db, new Database.StaffMatchQuery
			{
				Type = args.Type,
				Map = args.Map,
				PlayerIDs = playerIDs,
				From = args.From,
				To = args.To,
				Flagged = args.Flagged,
				AntiCheat = antiCheat
			}, skip, take, cancellationToken: cancellationToken);

			return (list, new StaffMatchListResponse
			{
				Matches = list.Matches.Select(StaffMatchActions.SummaryOf).ToArray()
			});
		}

		// The slots of the response come from the stored slots in order, the registration is matched to them by user
		internal static MatchResponse WithAnticheat(MatchResponse response, MatchAnticheatState state)
		{
			Dictionary<long, MatchSlotBuild> builds = state.Slots.Where(b => b.UserId != null).ToDictionary(b => b.UserId!.Value);
			return response with
			{
				RequireAnticheat = state.RequireAnticheat,
				Slots = response.Slots.Select(slot => slot.UserId is long userID && builds.TryGetValue(userID, out MatchSlotBuild? build)
					? slot with { ClientId = build.ClientId, ExeCrc = build.ExeCrc, AnticheatId = build.AnticheatId }
					: slot).ToArray()
			};
		}

		// Every player of the match gets a list, an empty one when the scan reported nothing
		private async Task<MatchResponse> WithModules(AppDbContext db, MatchResponse response, CancellationToken cancellationToken)
		{
			HashSet<long> userIDs = response.Slots.Where(s => s.UserId != null).Select(s => s.UserId!.Value).ToHashSet();
			ILookup<long, Database.AntiCheatReviewRow> modules = (await antiCheat.ModulesOfMatch(db, response.Id, userIDs, cancellationToken)).ToLookup(r => r.UserID);
			return response with
			{
				Slots = response.Slots.Select(slot => slot.UserId is long userID
					? slot with
					{
						Modules = modules[userID].Select(r => new MatchSlotModule
						{
							ReportId = r.ReportID, Name = r.ModuleName ?? "", Path = r.ModulePath ?? "", Size = r.ModuleSize ?? 0, ReportedAt = r.ReportedAt, ReviewedAt = r.ReviewedAt, CaseId = r.CaseID
						}).ToList()
					}
					: slot).ToArray()
			};
		}

		// Reads personal data of the players, so each one is an inspection of that player in the audit log, as on the player page
		private async Task<MatchResponse> WithSessions(AppDbContext db, MatchResponse response, Database.ModerationActor actor, StaffEnrichment enrichment, CancellationToken cancellationToken)
		{
			Dictionary<long, Database.MatchSession> sessions = await inspection.GetMatchSessions(db, response.Id, cancellationToken);
			if (sessions.Count == 0)
			{
				return response;
			}

			foreach (long userID in sessions.Keys)
			{
				await audit.LogInspection(db, actor, userID, DateTime.UtcNow, StaffPlayerActions.InspectionAuditWindow);
			}

			return response with
			{
				Slots = response.Slots.Select(slot => slot.UserId is long userID && sessions.TryGetValue(userID, out Database.MatchSession? session)
					? slot with
					{
						Session = new MatchSlotSession
						{
							Devices = session.Devices.Select(d => new MatchSlotDevice { Kind = d.Kind, Fingerprint = d.Fingerprint, Key = d.Key }).ToList(),
							Ip = session.Ip,
							Country = session.Country ?? enrichment.Addresses.Lookup(session.Ip)?.Country
						}
					}
					: slot).ToArray()
			};
		}

		private async Task<IReadOnlyDictionary<long, int>> TagsOf(AppDbContext db, IEnumerable<long> userIDs)
		{
			Dictionary<long, (string Name, int Tag)> found = await names.GetBulk(db, userIDs.ToHashSet());
			return found.ToDictionary(pair => pair.Key, pair => pair.Value.Tag);
		}
	}
}
