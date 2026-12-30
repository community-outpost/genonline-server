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
using System.Text.Json;

namespace GenOnlineService.Identity
{
	// A document is owed while its current version has no row for the account; an older version's row does not count.
	public sealed class AgreementService
	{
		public const string AcceptedAction = "agreement_accepted";

		// Ids are stable so sanction work can name a section; the words are AccountsText keys Rules.<id>.Title, .Intro, .1..n
		public static readonly IReadOnlyList<(string Id, int Items)> RuleCards =
		[
			("respect", 5),
			("chat", 3),
			("fair_play", 4),
			("match", 3),
			("accounts", 3),
			("service", 2)
		];

		private readonly AuditRepository m_audit;
		private readonly IDbContextFactory<AppDbContext> m_dbFactory;
		private readonly AgreementsSettings m_settings;
		private readonly UserRepository m_accounts;

		public AgreementService(IDbContextFactory<AppDbContext> dbFactory, AuditRepository audit, AccountsSettings settings, UserRepository accounts)
		{
			m_audit = audit;
			m_dbFactory = dbFactory;
			m_settings = settings.Agreements;
			m_accounts = accounts;
		}

		public AgreementsSettings Settings => m_settings;

		public async Task<IReadOnlyList<AgreementDocument>> OwedAsync(AppDbContext db, Int64 userID, CancellationToken cancellationToken = default)
		{
			List<AgreementDocument> required = m_settings.Required.ToList();
			if (required.Count == 0)
			{
				return [];
			}
			List<(string Document, string Version)> agreed = await m_accounts.AgreedVersionsOf(db, userID, cancellationToken);
			return required.Where(d => !agreed.Contains((d.Name, d.Version!))).ToList();
		}

		public async Task<IReadOnlyList<AgreementDocument>> OwedAsync(Int64 userID, CancellationToken cancellationToken = default)
		{
			if (!m_settings.Any)
			{
				return [];
			}
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync(cancellationToken);
			return await OwedAsync(db, userID, cancellationToken);
		}

		// The newest row of each document the account agreed to, and what it still owes
		public async Task<(Dictionary<string, UserAgreement> Latest, IReadOnlyList<AgreementDocument> Owed)> StateAsync(Int64 userID, CancellationToken cancellationToken = default)
		{
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync(cancellationToken);
			return (await LatestAsync(db, userID, cancellationToken), await OwedAsync(db, userID, cancellationToken));
		}

		public async Task<bool> HasAgreedToAnyVersionAsync(Int64 userID, string document, CancellationToken cancellationToken = default)
		{
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync(cancellationToken);
			return (await LatestAsync(db, userID, cancellationToken)).ContainsKey(document);
		}

		public async Task<Dictionary<string, UserAgreement>> LatestAsync(AppDbContext db, Int64 userID, CancellationToken cancellationToken = default)
		{
			List<UserAgreement> rows = await m_accounts.AgreementsOf(db, userID, cancellationToken);
			return rows.GroupBy(a => a.Document, StringComparer.Ordinal)
				.ToDictionary(g => g.Key, g => g.OrderByDescending(a => a.AgreedAt).First(), StringComparer.Ordinal);
		}

		// False for another document or version; agreeing again writes nothing.
		public async Task<bool> AcceptAsync(Int64 userID, string document, string version, string source)
		{
			AgreementDocument? current = m_settings.Find(document);
			if (current == null || !current.Required || current.Version != version)
			{
				return false;
			}

			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
			if (await m_accounts.HasAgreed(db, userID, document, version))
			{
				return true;
			}

			DateTime now = DateTime.UtcNow;
			m_accounts.AddAgreement(db, new UserAgreement { UserID = userID, Document = document, Version = version, AgreedAt = now });
			m_audit.AddAuditRow(db, new AuditLogEntry
			{
				CreatedAt = now,
				ActorKind = AuditActorKinds.User,
				ActorID = userID,
				Actor = $"user:{userID}",
				Action = AcceptedAction,
				TargetKind = AuditTargetKinds.User,
				TargetID = userID,
				Source = source,
				Details = JsonSerializer.Serialize(new { document, version })
			});
			try
			{
				await db.SaveChangesAsync();
			}
			catch (DbUpdateException)
			{
				// the same agreement from two requests at once: the other one recorded it (and its audit row)
				await using AppDbContext again = await m_dbFactory.CreateDbContextAsync();
				if (!await m_accounts.HasAgreed(again, userID, document, version))
				{
					throw;
				}
			}
			return true;
		}
	}
}
