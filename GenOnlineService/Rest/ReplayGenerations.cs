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
using GenOnlineService.Identity;
using GenOnlineService.Contracts;
using System.Globalization;

namespace GenOnlineService.Rest
{
	[ApiFixture("get-replay_generations.response")]
	public sealed record ReplayGenerationsResponse
	{
		public string Client { get; init; } = "";
		public IReadOnlyList<ReplayGeneration> Entries { get; init; } = [];
	}

	public sealed record ReplayGeneration
	{
		public string Release { get; init; } = "";
		public uint ExeCrc { get; init; }
		public uint IniCrc { get; init; }
		public int Generation { get; init; }
	}

	// Releases with no logic change share a generation, so a replay plays on every release of its generation.
	// ReplayGenerations lists the entries of each client, with each checksum as 8 hex digits.
	public sealed class ReplayGenerations
	{
		public const string SettingsSection = "ReplayGenerations";

		private static readonly ILogger s_log = AppLog.For(typeof(ReplayGenerations));

		private readonly IConfiguration m_config;
		private readonly Func<string, RegisteredClient?> m_findEnabled;
		private readonly object m_cacheLock = new object();
		private readonly Dictionary<string, (string Source, IReadOnlyList<ReplayGeneration> Entries)> m_cache = new(StringComparer.Ordinal);

		public ReplayGenerations(IConfiguration config, ClientRegistry clients) : this(config, clients.FindEnabled)
		{
		}

		internal ReplayGenerations(IConfiguration config, Func<string, RegisteredClient?> findEnabled)
		{
			m_config = config;
			m_findEnabled = findEnabled;
		}

		public Result<ReplayGenerationsResponse> Get(string? clientID)
		{
			if (String.IsNullOrEmpty(clientID))
			{
				return Result.Invalid("client");
			}

			RegisteredClient? client = m_findEnabled(clientID);
			if (client == null || client.Kind != ClientKinds.Game)
			{
				return Result.NotFound("client");
			}

			return Result.Success(new ReplayGenerationsResponse
			{
				Client = client.ClientID,
				Entries = EntriesOf(client.ClientID)
			});
		}

		// The settings are parsed again only when they change, so a bad entry logs once and not on every request
		private IReadOnlyList<ReplayGeneration> EntriesOf(string clientID)
		{
			List<IConfigurationSection> sections = m_config.GetSection(SettingsSection + ":" + clientID).GetChildren().ToList();
			string source = String.Join("\n", sections.Select(section => String.Join("\t", section.Key, section["release"], section["exe_crc"], section["ini_crc"], section["generation"])));
			lock (m_cacheLock)
			{
				if (m_cache.TryGetValue(clientID, out (string Source, IReadOnlyList<ReplayGeneration> Entries) cached) && cached.Source == source)
				{
					return cached.Entries;
				}

				IReadOnlyList<ReplayGeneration> entries = Parse(clientID, sections);
				m_cache[clientID] = (source, entries);
				return entries;
			}
		}

		private static IReadOnlyList<ReplayGeneration> Parse(string clientID, List<IConfigurationSection> sections)
		{
			List<ReplayGeneration> entries = [];
			foreach (IConfigurationSection section in sections)
			{
				string? release = section["release"]?.Trim();
				if (String.IsNullOrEmpty(release) || !TryParseCrc(section["exe_crc"], out uint exeCrc) || !TryParseCrc(section["ini_crc"], out uint iniCrc)
					|| !Int32.TryParse(section["generation"], NumberStyles.None, CultureInfo.InvariantCulture, out int generation))
				{
					s_log.LogWarning("Replay generation {Index} of {ClientID} is malformed and is skipped", section.Key, clientID);
					continue;
				}
				entries.Add(new ReplayGeneration { Release = release, ExeCrc = exeCrc, IniCrc = iniCrc, Generation = generation });
			}

			// A build with two generations has no generation
			List<ReplayGeneration> kept = [];
			foreach (IGrouping<(uint, uint), ReplayGeneration> build in entries.GroupBy(entry => (entry.ExeCrc, entry.IniCrc)))
			{
				if (build.Select(entry => entry.Generation).Distinct().Count() > 1)
				{
					s_log.LogWarning("The build with exe CRC {ExeCrc:X8} and INI CRC {IniCrc:X8} of {ClientID} has more than one replay generation, so its entries are dropped", build.Key.Item1, build.Key.Item2, clientID);
					continue;
				}
				kept.AddRange(build);
			}
			return entries.Where(kept.Contains).ToList();
		}

		internal static bool TryParseCrc(string? value, out uint crc)
		{
			crc = 0;
			string? text = value?.Trim();
			return text != null && text.Length == 8 && UInt32.TryParse(text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out crc);
		}
	}
}
