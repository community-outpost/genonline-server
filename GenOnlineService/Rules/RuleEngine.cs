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

using System.Text;

namespace GenOnlineService.Rules
{
	public sealed class RuleSet
	{
		public static readonly RuleSet Empty = new RuleSet(String.Empty, []);

		private readonly Dictionary<string, IReadOnlyList<CompiledRule>> m_byTrigger;

		public RuleSet(string stamp, IEnumerable<CompiledRule> rules)
		{
			Stamp = stamp;
			Rules = rules.ToList();
			m_byTrigger = Rules.GroupBy(r => r.Trigger, StringComparer.Ordinal).ToDictionary(g => g.Key, g => (IReadOnlyList<CompiledRule>)g.ToList(), StringComparer.Ordinal);
		}

		public string Stamp { get; }

		public IReadOnlyList<CompiledRule> Rules { get; }

		public IReadOnlyList<CompiledRule> For(string trigger) => m_byTrigger.TryGetValue(trigger, out IReadOnlyList<CompiledRule>? rules) ? rules : [];

		public bool Has(string trigger) => m_byTrigger.ContainsKey(trigger);
	}

	// A staff change reloads this copy at once and the others through CatalogSignals; the reconcile tick catches a missed signal
	public sealed class RuleEngine(RuleRepository repository)
	{
		private static readonly ILogger s_log = AppLog.For(typeof(RuleEngine));

		private RuleSet m_current = RuleSet.Empty;

		public RuleSet Current => Volatile.Read(ref m_current);

		public async Task ReloadAsync(AppDbContext db)
		{
			List<(Int64 ID, int Version, string Mode)> rows = await repository.LiveAsync(db);
			var stamp = new StringBuilder();
			foreach ((Int64 ID, int Version, string Mode) row in rows)
			{
				stamp.Append(row.ID).Append(':').Append(row.Version).Append(':').Append(row.Mode).Append(';');
			}
			if (stamp.ToString() == Current.Stamp)
			{
				return;
			}

			Dictionary<long, string> documents = await repository.CurrentDocumentsOf(db, rows.Select(r => r.ID).ToList());

			var compiled = new List<CompiledRule>();
			foreach ((Int64 ID, int Version, string Mode) row in rows)
			{
				if (!documents.TryGetValue(row.ID, out string? json))
				{
					continue;
				}
				try
				{
					compiled.Add(CompiledRule.Compile(row.ID, row.Version, row.Mode, RuleDocuments.Deserialize(json)));
				}
				catch (Exception ex)
				{
					// one rule that cannot compile stays off, the others still run
					s_log.LogError(ex, "Automated rule {RuleId} version {Version} did not compile", row.ID, row.Version);
				}
			}
			Install(new RuleSet(stamp.ToString(), compiled));
		}

		private void Install(RuleSet set)
		{
			Volatile.Write(ref m_current, set);
			s_log.LogInformation("{Count} automated rules are live", set.Rules.Count);
		}
	}
}
