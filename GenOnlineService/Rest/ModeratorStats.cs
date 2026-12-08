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
using GenOnlineService.OpenApi;
using GenOnlineService.Realtime;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GenOnlineService.Rest
{
	public sealed record ModeratorStatsRow
	{
		public Member Staff { get; init; } = new();
		public int CasesDecided { get; init; }
		public int CasesNoAction { get; init; }
		public IReadOnlyDictionary<string, int> Sanctions { get; init; } = new Dictionary<string, int>();
		public int Overturned { get; init; }
		public int EditedLater { get; init; }
		public int EscalatedLater { get; init; }
		public int ReportsDecided { get; init; }
		public long? MedianReportToDecisionS { get; init; }
	}

	public sealed record ModeratorStatsResponse
	{
		public DateTime From { get; init; }
		public DateTime To { get; init; }
		public IReadOnlyList<ModeratorStatsRow> Staff { get; init; } = [];
	}

	public sealed class ModeratorStatsController : ApiControllerBase
	{
		private readonly IDbContextFactory<AppDbContext> m_dbFactory;

		public ModeratorStatsController(IDbContextFactory<AppDbContext> dbFactory, IAuthorizationService authorization) : base(authorization)
		{
			m_dbFactory = dbFactory;
		}

		internal static (DateTime From, DateTime To, Failure? Failure) ReadPeriod(string? fromText, string? toText, DateTime now)
		{
			(DateTime? from, bool fromValid) = StaffMatchActions.ReadTime(fromText, endOfDay: false);
			(DateTime? to, bool toValid) = StaffMatchActions.ReadTime(toText, endOfDay: true);
			if (!fromValid)
			{
				return (default, default, Result.Invalid("from"));
			}
			if (!toValid)
			{
				return (default, default, Result.Invalid("to"));
			}
			DateTime end = to ?? now;
			DateTime start = from ?? end.AddDays(-30);
			if (start >= end || end - start > Database.ModeratorStatsQueries.MaximumPeriod)
			{
				return (default, default, Result.Invalid("from"));
			}
			return (start, end, null);
		}

		[AllowSignInCookie]
		[EndpointSummary("Counts the decisions of each staff member over a period.")]
		[EndpointDescription("from and to are dates or times, the last 30 days by default and at most 366 days. Sanctions count by the one who gave them, overturned means lifted or shortened on appeal, and an escalated mute is counted apart.")]
		[ProducesResponseType<ModeratorStatsResponse>(StatusCodes.Status200OK)]
		[ApiPermission(Permissions.ModerationStats)]
		[HttpGet("~/api/v1/admin/moderation/stats")]
		public async Task<IActionResult> Get([FromQuery] string? from, [FromQuery] string? to)
		{
			if (await RequirePermissionAsync(Permissions.ModerationStats) is Failure denied)
			{
				return ApiResults.Fail(denied);
			}
			(DateTime start, DateTime end, Failure? invalid) = ReadPeriod(from, to, DateTime.UtcNow);
			if (invalid != null)
			{
				return RestResults.Fail(invalid.Value);
			}

			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync(HttpContext.RequestAborted);
			List<Database.ModeratorStats> rows = await Database.ModeratorStatsQueries.For(db, start, end, HttpContext.RequestAborted);
			Dictionary<long, (string Name, int Tag)> names = await RealtimeHub.NamesAsync(db, rows.Select(r => r.StaffID));
			return RestResults.Ok(new ModeratorStatsResponse
			{
				From = start,
				To = end,
				Staff = rows.Select(r => new ModeratorStatsRow
				{
					Staff = RealtimeMembers.Of(r.StaffID, names),
					CasesDecided = r.CasesDecided,
					CasesNoAction = r.CasesNoAction,
					Sanctions = r.SanctionsByType,
					Overturned = r.Overturned,
					EditedLater = r.EditedLater,
					EscalatedLater = r.EscalatedLater,
					ReportsDecided = r.ReportsDecided,
					MedianReportToDecisionS = r.MedianReportToDecisionSeconds is double seconds ? (long)Math.Round(seconds) : null
				}).ToArray()
			});
		}
	}
}
