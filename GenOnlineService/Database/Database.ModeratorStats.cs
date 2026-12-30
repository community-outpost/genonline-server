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

namespace Database
{
	public sealed record ModeratorStats(long StaffID)
	{
		public int CasesDecided { get; set; }
		public int CasesNoAction { get; set; }
		public SortedDictionary<string, int> SanctionsByType { get; } = new(StringComparer.Ordinal);
		public int Overturned { get; set; }
		public int EditedLater { get; set; }
		public int EscalatedLater { get; set; }
		public int ReportsDecided { get; set; }
		public double? MedianReportToDecisionSeconds { get; set; }
	}

	// Counted on read from the cases, sanctions, appeals and audit log, and only for human staff
	public static class ModeratorStatsQueries
	{
		public static readonly TimeSpan MaximumPeriod = TimeSpan.FromDays(366);

		internal static double? Median(List<double> values)
		{
			if (values.Count == 0)
			{
				return null;
			}
			values.Sort();
			int middle = values.Count / 2;
			return values.Count % 2 == 1 ? values[middle] : (values[middle - 1] + values[middle]) / 2;
		}
	}
}
