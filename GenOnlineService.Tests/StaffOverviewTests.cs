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

using GenOnlineService.Rest;
using Xunit;

namespace GenOnlineService.Tests;

public class StaffOverviewTests
{
	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task OpenAppealsCountOnlyOpenAppealsAndOnlyForAppealReviewers(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		DateTime now = DateTime.UtcNow;
		await using (AppDbContext db = probe.Open())
		{
			var user = new User { Username = "Appealer", UsernameNormalized = NameNormalizer.Normalize("Appealer"), NameTag = 3001, CreatedAt = now, UpdatedAt = now };
			db.Users.Add(user);
			await db.SaveChangesAsync();
			string[] statuses = [AppealStatuses.Open, AppealStatuses.Open, AppealStatuses.Upheld];
			foreach (string status in statuses)
			{
				var sanction = new Sanction { UserID = user.ID, Type = SanctionTypes.Mute, Reason = "toxic", CreatedByKind = AuditActorKinds.User, CreatedAt = now, ExpiresAt = now.AddDays(1) };
				db.Sanctions.Add(sanction);
				await db.SaveChangesAsync();
				db.Appeals.Add(new Appeal { SanctionID = sanction.ID, UserID = user.ID, Text = "sorry", Status = status, CreatedAt = now });
				await db.SaveChangesAsync();
			}
		}

		var factory = new ProbeFactory(probe);
		StaffOverviewResponse reviewer = await StaffOverview.GetAsync(factory, ProbeServices.Cases(factory), 0, 0, [CaseSignalKinds.Report], 0, now, appeals: true);
		StaffOverviewResponse other = await StaffOverview.GetAsync(factory, ProbeServices.Cases(factory), 0, 0, [CaseSignalKinds.Report], 0, now, appeals: false);

		Assert.Equal(2, reviewer.OpenAppeals);
		Assert.Equal(0, other.OpenAppeals);
	}
}
