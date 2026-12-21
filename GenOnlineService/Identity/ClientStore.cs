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
using OpenIddict.EntityFrameworkCore.Models;

namespace GenOnlineService.Identity
{
	// The queries of the clients and client builds tables, which the identity module owns
	public static class ClientStore
	{
		public static Task<List<Client>> All(AppDbContext db) => db.Clients.AsNoTracking().ToListAsync();

		public static Task<List<ClientBuild>> AllBuilds(AppDbContext db) => db.ClientBuilds.AsNoTracking().ToListAsync();

		public static Task<bool> Exists(AppDbContext db, string clientID) => db.Clients.AnyAsync(c => c.ClientID == clientID);

		// The id belongs to an integration's sign-in app
		public static Task<bool> HeldByIntegration(AppDbContext db, string clientID) => db.Clients.AnyAsync(c => c.ClientID == clientID && c.IntegrationID != null);

		public static Task<bool> IsEnabled(AppDbContext db, string clientID) => db.Clients.AnyAsync(c => c.ClientID == clientID && c.Enabled);

		public static void Add(AppDbContext db, Client client) => db.Clients.Add(client);

		public static Task<List<Client>> OfIntegration(AppDbContext db, long integrationID) =>
			db.Clients.AsNoTracking().Where(c => c.IntegrationID == integrationID).OrderBy(c => c.ClientID).ToListAsync();

		public static Task<List<Client>> TrackedOfIntegration(AppDbContext db, long integrationID) =>
			db.Clients.AsTracking().Where(c => c.IntegrationID == integrationID).ToListAsync();

		public static Task<Client?> GetTrackedOfIntegration(AppDbContext db, string clientID, long integrationID) =>
			db.Clients.AsTracking().FirstOrDefaultAsync(c => c.ClientID == clientID && c.IntegrationID == integrationID);

		public static Task<int> CountOfIntegration(AppDbContext db, long integrationID) => db.Clients.CountAsync(c => c.IntegrationID == integrationID);

		public static Task<bool> IsFirstPartyOfIntegration(AppDbContext db, string clientID, long integrationID) =>
			db.Clients.AsNoTracking().AnyAsync(c => c.ClientID == clientID && c.IntegrationID == integrationID && c.FirstParty);

		// The switched-off clients of the integration among the client ids, as row id and client id
		public static async Task<List<(long ID, string ClientID)>> DisabledOfIntegration(AppDbContext db, long integrationID, IReadOnlyCollection<string> clientIDs) =>
			(await db.Clients.AsNoTracking().Where(c => c.IntegrationID == integrationID && !c.Enabled && clientIDs.Contains(c.ClientID)).Select(c => new { c.ID, c.ClientID }).ToListAsync())
				.Select(c => (c.ID, c.ClientID)).ToList();

		public static void RemoveRange(AppDbContext db, List<Client> clients) => db.Clients.RemoveRange(clients);

		// The integration whose app the client is, null for the service's own clients
		public static Task<string?> IntegrationNameOf(AppDbContext db, string clientID) =>
			(from c in db.Clients.AsNoTracking()
				join a in db.ServiceAccounts.AsNoTracking() on c.IntegrationID equals a.ID
				where c.ClientID == clientID
				select a.Name).FirstOrDefaultAsync();

		// The disabled clients that still hold an authorization in the given status
		public static Task<List<string>> DisabledWithValidAuthorizations(AppDbContext db, string valid) =>
			db.Clients.AsNoTracking()
				.Where(c => !c.Enabled && db.Set<OpenIddictEntityFrameworkCoreAuthorization>().Any(a => a.Status == valid && a.Application != null && a.Application.ClientId == c.ClientID))
				.Select(c => c.ClientID)
				.ToListAsync();
	}
}
