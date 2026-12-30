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

using GenOnlineService.Investigation;
using GenOnlineService.Portal.Client;
using Microsoft.EntityFrameworkCore;

namespace GenOnlineService.Rest
{
	// Finds the accounts behind a device, address or country; every search is written to the staff log
	public sealed class StaffInvestigationService(IDbContextFactory<AppDbContext> dbFactory, IdentifierRepository identifiers, InspectionRepository inspection, SanctionRepository sanctions, SessionRegistry sessions)
	{
		// The banned accounts of the page come first and keep the search order among themselves, as do the others
		public async Task<List<PortalInvestigationAccount>> AccountsOf(AppDbContext db, IReadOnlyList<Database.IdentifierAccount> accounts, Func<long, bool> online, DateTime now, CancellationToken cancellationToken = default)
		{
			long[] ids = accounts.Select(a => a.UserID).ToArray();
			HashSet<long> banned = await sanctions.ActiveAmong(db, SanctionTypes.Ban, ids, now, cancellationToken);
			HashSet<long> muted = await sanctions.ActiveAmong(db, SanctionTypes.Mute, ids, now, cancellationToken);
			return accounts.Select(a => new PortalInvestigationAccount
			{
				Id = a.UserID,
				Name = a.Name,
				Tag = PlayerTags.Of(a.NameTag),
				State = a.State,
				FirstSeenAt = a.FirstSeenAt,
				LastSeenAt = a.LastSeenAt,
				Events = a.Events,
				Banned = banned.Contains(a.UserID),
				Muted = muted.Contains(a.UserID),
				Online = online(a.UserID)
			}).OrderByDescending(a => a.Banned).ToList();
		}

		// Searches first and writes the audit row with the number of accounts found; a failed audit write shows nothing.
		// With raw (a device key search only) the answer also carries the value the client sent, after a device_reveal row
		public async Task<(Result<PortalInvestigation> Answer, bool HasNext)> SearchAsync(StaffEnrichment enrichment, Database.ModerationActor actor, IdentifierQuery query, OffsetPage page, CancellationToken cancellationToken = default, bool raw = false)
		{
			if (query.Kind == IdentifierKinds.Country && (long)page.Page * page.PerPage > IdentifierSearch.MaximumCountryAccounts)
			{
				return (Result.Fail(ErrorCodes.InvalidArgument, new { Field = "page", MaximumAccounts = IdentifierSearch.MaximumCountryAccounts }), false);
			}

			await using AppDbContext db = await dbFactory.CreateDbContextAsync(cancellationToken);
			string? fingerprint = null;
			if (query.Kind == IdentifierKinds.Fingerprint)
			{
				// the answer names the device kind and its whole key, as a key search of the player page does
				List<(string Kind, byte[] Hash)> devices = await identifiers.ByHashPrefix(db, query.HashPrefix!, cancellationToken);
				if (devices.Count > 1)
				{
					return (Result.Fail(ErrorCodes.InvalidArgument, new { Field = "value", Ambiguous = true }), false);
				}
				if (devices.Count == 0)
				{
					await Database.Moderation.AddAuditEntry(db, actor, ModerationActions.InvestigateSearch, AuditTargetKinds.Investigation, null, null,
						new { kind = query.Kind, value = query.Value, page = page.Page, results = 0 });
					return (Result.Success(new PortalInvestigation { Kind = query.Kind, Value = query.Value }), false);
				}
				fingerprint = query.Value;
				query = new IdentifierQuery { Kind = devices[0].Kind, Value = Database.StaffInspection.KeyOf(devices[0].Hash), Hashes = [devices[0].Hash] };
			}

			(List<Database.IdentifierAccount> Accounts, bool HasNext)? found = await identifiers.Find(db, query, page.Skip, page.PerPage, cancellationToken);
			if (found == null)
			{
				return (Result.Fail(ErrorCodes.InvalidArgument, new { Field = "value", MaximumRows = Database.IdentifierAccounts.MaximumRangeRows }), false);
			}

			await Database.Moderation.AddAuditEntry(db, actor, ModerationActions.InvestigateSearch, AuditTargetKinds.Investigation, null, null,
				fingerprint == null
					? new { kind = query.Kind, value = query.Value, page = page.Page, results = found.Value.Accounts.Count }
					: (object)new { kind = query.Kind, value = query.Value, fingerprint, page = page.Page, results = found.Value.Accounts.Count });

			List<Database.IdentifierMatch> matches = await identifiers.MatchesOf(db, query, cancellationToken);

			string? rawValue = null;
			if (raw)
			{
				byte[] hash = query.Hashes[0];
				rawValue = await inspection.RawValueOf(db, query.Kind, hash, cancellationToken);
				await Database.Moderation.AddAuditEntry(db, actor, ModerationActions.DeviceReveal, AuditTargetKinds.Investigation, null, null,
					new { kind = query.Kind, key = query.Value, found = rawValue != null });
			}

			return (Result.Success(new PortalInvestigation
			{
				Kind = query.Kind,
				Value = query.Value,
				Vendor = query.Kind == IdentifierKinds.Mac ? enrichment.Vendors.VendorOf(query.Value) : null,
				Network = query.Kind == IdentifierKinds.Ip ? StaffInvestigation.FactsOf(enrichment.Addresses.Lookup(query.Value)) : null,
				RawValue = rawValue,
				Accounts = await AccountsOf(db, found.Value.Accounts, userID => sessions.GetSharedDataForUser(userID) != null, DateTime.UtcNow, cancellationToken),
				Matches = matches.Select(m => new PortalInvestigationMatch { MatchId = m.MatchID, StartedAt = m.StartedAt, PlayerId = m.UserID, Name = m.Name, Tag = PlayerTags.Of(m.NameTag) }).ToList()
			}), found.Value.HasNext);
		}
	}
}
