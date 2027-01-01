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

using Microsoft.EntityFrameworkCore;
using Xunit;

namespace GenOnlineService.Tests;

public class StaffPlayerWaitingTests
{
	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task WaitingSignalsCountWhatFlagsThePlayerInTheList(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		DateTime now = DateTime.UtcNow;
		await using AppDbContext db = probe.Open();
		User Add(string name, int tag) => new User { Username = name, UsernameNormalized = NameNormalizer.Normalize(name), NameTag = tag, CreatedAt = now, UpdatedAt = now };
		User suspect = Add("Suspect", 3101);
		User reporter = Add("Reporter", 3102);
		User clean = Add("Clean", 3103);
		db.Users.AddRange(suspect, reporter, clean);
		await db.SaveChangesAsync();
		foreach (string status in new[] { PlayerReportStatuses.Open, PlayerReportStatuses.Open, PlayerReportStatuses.Dismissed })
		{
			db.PlayerReports.Add(new PlayerReport
			{
				ReporterID = reporter.ID, ReportedUserID = suspect.ID, Category = PlayerReportCategories.Other,
				Evidence = "{\"messages\":[]}", Status = status, CreatedAt = now
			});
		}
		db.AnticheatModuleReports.Add(new AnticheatModuleReport { UserId = suspect.ID, MatchId = 0, ModuleName = "inject.dll", ModulePath = "C:\\tmp\\", ModuleSize = 4096, CreatedAt = now });
		db.AnticheatModuleReports.Add(new AnticheatModuleReport { UserId = suspect.ID, MatchId = 0, ModuleName = "seen.dll", ModulePath = "C:\\tmp\\", ModuleSize = 4096, CreatedAt = now, ReviewedAt = now });
		await db.SaveChangesAsync();

		Assert.Equal(3, await new StaffPlayerRepository(ProbeServices.StaffRoleMap).WaitingSignalsAsync(db, suspect.ID, antiCheat: true));
		Assert.Equal(2, await new StaffPlayerRepository(ProbeServices.StaffRoleMap).WaitingSignalsAsync(db, suspect.ID, antiCheat: false));
		Assert.Equal(0, await new StaffPlayerRepository(ProbeServices.StaffRoleMap).WaitingSignalsAsync(db, clean.ID, antiCheat: true));

		Database.StaffPlayerList list = await new StaffPlayerRepository(ProbeServices.StaffRoleMap).ListAsync(db, new Database.StaffPlayerQuery { OnlyIDs = [suspect.ID, clean.ID], AntiCheat = true }, now, 0, 10);
		Database.StaffPlayerFacts page = await new StaffPlayerRepository(ProbeServices.StaffRoleMap).FactsOfAsync(db, suspect.ID, antiCheat: true, now);
		Assert.True(page.Flagged);
		Assert.Equal(list.Facts[suspect.ID].Matches, page.Matches);
		Assert.True(list.Facts[suspect.ID].Flagged);
		Assert.False(list.Facts[clean.ID].Flagged);
	}
}
