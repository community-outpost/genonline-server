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
using StackExchange.Redis;
using System.Collections.Concurrent;
using System.Text.Json;
using GenOnlineService.Contracts;

namespace GenOnlineService.Catalog
{
	public static class CatalogResources
	{
		public const string Flags = "flags";
		public const string Playlists = "playlists";
		public const string Rules = "rules";
		public const string Motd = "motd";
		public const string Channels = "channels";
	}

	public sealed record CatalogChange(string Resource, long Version);

	// The reconcile tick catches Redis messages a copy missed.
	public sealed class CatalogSignals
	{
		private static readonly ILogger s_log = AppLog.For(typeof(CatalogSignals));
		private static readonly RedisChannel s_channel = RedisChannel.Literal("realtime.catalog");
		private static readonly JsonSerializerOptions s_json = RealtimeJson.Create();
		private readonly ConcurrentDictionary<string, Func<AppDbContext, Task>> m_reloaders = new(StringComparer.Ordinal);
		private readonly IDbContextFactory<AppDbContext> m_dbFactory;

		private ISubscriber? m_subscriber;

		public CatalogSignals(IDbContextFactory<AppDbContext> dbFactory)
		{
			m_dbFactory = dbFactory;
		}

		public void Register(string resource, Func<AppDbContext, Task> reload) => m_reloaders[resource] = reload;

		internal async Task StartAsync(ISubscriber subscriber)
		{
			ChannelMessageQueue queue = await subscriber.SubscribeAsync(s_channel);
			queue.OnMessage(message => HandleAsync(message.Message));
			Volatile.Write(ref m_subscriber, subscriber);
		}

		public async Task ChangedAsync(AppDbContext db, string resource, long version)
		{
			await ReloadAsync(db, resource);

			ISubscriber? subscriber = Volatile.Read(ref m_subscriber);
			if (subscriber == null)
			{
				return;
			}
			try
			{
				await subscriber.PublishAsync(s_channel, JsonSerializer.Serialize(new CatalogChange(resource, version), s_json));
			}
			catch (Exception ex)
			{
				s_log.LogWarning(ex, "Announcing a {Resource} change to the other copies failed", resource);
			}
		}

		public async Task ReloadAllAsync(AppDbContext db)
		{
			foreach (string resource in m_reloaders.Keys)
			{
				await ReloadAsync(db, resource);
			}
		}

		private async Task ReloadAsync(AppDbContext db, string resource)
		{
			if (m_reloaders.TryGetValue(resource, out Func<AppDbContext, Task>? reload))
			{
				await reload(db);
			}
		}

		private async Task HandleAsync(RedisValue payload)
		{
			try
			{
				CatalogChange? change = JsonSerializer.Deserialize<CatalogChange>(payload.ToString(), s_json);
				if (change == null)
				{
					return;
				}
				await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
				await ReloadAsync(db, change.Resource);
			}
			catch (Exception ex)
			{
				s_log.LogError(ex, "Reloading a catalog change from another copy failed");
			}
		}
	}
}
