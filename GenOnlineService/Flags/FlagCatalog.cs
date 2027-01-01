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

using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace GenOnlineService.Flags
{
	public sealed class FlagSnapshot
	{
		public static readonly FlagSnapshot Empty = new(0, new Dictionary<string, JsonObject>(StringComparer.Ordinal));

		public int Revision { get; }

		public IReadOnlyDictionary<string, JsonObject> Flags { get; }

		public FlagSnapshot(int revision, IReadOnlyDictionary<string, JsonObject> flags)
		{
			Revision = revision;
			Flags = flags;
		}

		public static FlagSnapshot Parse(int revision, string document)
		{
			var flags = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
			if (JsonNode.Parse(document)?["flags"] is JsonObject map)
			{
				foreach ((string key, JsonNode? node) in map)
				{
					if (node is JsonObject flag)
					{
						flags[key] = (JsonObject)flag.DeepClone();
					}
				}
			}
			return new FlagSnapshot(revision, flags);
		}

		public static string ScopeOf(JsonObject flag) => flag["metadata"]?["scope"]?.GetValueKind() == JsonValueKind.String ? flag["metadata"]!["scope"]!.GetValue<string>() : FlagScopes.Client;

		public static bool IsEnabled(JsonObject flag) => flag["state"]?.GetValueKind() != JsonValueKind.String || flag["state"]!.GetValue<string>() != "DISABLED";

		public IReadOnlyList<(string Key, FlagResult Result)> EvaluateClient(JsonObject context)
		{
			var results = new List<(string, FlagResult)>();
			foreach ((string key, JsonObject flag) in Flags.OrderBy(f => f.Key, StringComparer.Ordinal))
			{
				if (ScopeOf(flag) == FlagScopes.Client && IsEnabled(flag))
				{
					results.Add((key, FlagEvaluator.Evaluate(key, flag, context)));
				}
			}
			return results;
		}

		public JsonObject ServiceConfigFor(JsonObject context)
		{
			const string prefix = "client.";
			var root = new JsonObject();
			foreach ((string key, FlagResult result) in EvaluateClient(context))
			{
				if (!key.StartsWith(prefix, StringComparison.Ordinal))
				{
					continue;
				}

				string[] parts = key[prefix.Length..].Split('.');
				JsonObject? node = root;
				for (int i = 0; i < parts.Length - 1 && node != null; i++)
				{
					if (node[parts[i]] == null)
					{
						node[parts[i]] = new JsonObject();
					}
					node = node[parts[i]] as JsonObject;
				}
				if (node != null && !node.ContainsKey(parts[^1]))
				{
					node[parts[^1]] = result.Value?.DeepClone();
				}
			}
			return root;
		}

		public string ETagFor(JsonObject context)
		{
			byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(Revision.ToString(CultureInfo.InvariantCulture) + "\n" + context.ToJsonString()));
			return "\"" + Revision.ToString(CultureInfo.InvariantCulture) + "-" + Convert.ToHexString(hash, 0, 8).ToLowerInvariant() + "\"";
		}
	}

	// Reloaded at startup, on publish, on a backplane message and on the reconcile tick (safety net)
	public sealed class FlagCatalog
	{
		private static readonly ILogger s_log = AppLog.For(typeof(FlagCatalog));

		private readonly FlagRepository m_flags;
		private volatile FlagSnapshot m_current = FlagSnapshot.Empty;
		private readonly ConcurrentDictionary<string, bool> m_used = new(StringComparer.Ordinal);

		public FlagCatalog(FlagRepository flags)
		{
			m_flags = flags;
		}

		public FlagSnapshot Current => m_current;

		// Keys service code has read; staff cannot archive them
		public IEnumerable<string> Used => m_used.Keys;

		public bool IsUsed(string key) => m_used.ContainsKey(key);

		public async Task Reload(AppDbContext db)
		{
			int latest = await m_flags.LatestRevisionNumber(db);
			if (latest == m_current.Revision)
			{
				return;
			}

			FlagSnapshot next = FlagSnapshot.Empty;
			if (latest > 0)
			{
				string document = await m_flags.RevisionDocument(db, latest);
				next = FlagSnapshot.Parse(latest, document);
			}
			Install(next);
		}

		public void Install(FlagSnapshot snapshot)
		{
			m_current = snapshot;
			s_log.LogInformation("Flags revision {Revision} is live with {Count} flags", snapshot.Revision, snapshot.Flags.Count);
		}

		public T Get<T>(string key, T fallback) => Get(key, fallback, new JsonObject());

		// The context is the user's own, so role, client, country and percentage rules apply
		public T Get<T>(string key, T fallback, JsonObject context)
		{
			m_used.TryAdd(key, true);
			if (!m_current.Flags.TryGetValue(key, out JsonObject? flag) || !FlagSnapshot.IsEnabled(flag))
			{
				return fallback;
			}

			FlagResult result = FlagEvaluator.Evaluate(key, flag, context);
			try
			{
				return result.Value == null ? fallback : result.Value.GetValue<T>();
			}
			catch (Exception ex) when (ex is InvalidOperationException or FormatException)
			{
				return fallback;
			}
		}
	}
}
