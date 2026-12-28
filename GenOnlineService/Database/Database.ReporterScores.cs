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

using GenOnlineService;
using Microsoft.EntityFrameworkCore;

namespace Database
{
	public static class ReporterBands
	{
		public const string New = "new";
		public const string Reliable = "reliable";
		public const string Mixed = "mixed";
		public const string OftenDismissed = "often_dismissed";
	}

	// Context for reviewers only: it never reaches a player and never changes what is shown or done
	public readonly record struct ReporterScore(int Upheld, int Decided)
	{
		public const int MinimumDecided = 5;

		public double Score => (Upheld + 2.0) / (Decided + 4);

		// 75 percent and 30 percent compared in whole numbers so the boundaries are exact
		public string Band => Decided < MinimumDecided ? ReporterBands.New
			: 4 * (Upheld + 2) >= 3 * (Decided + 4) ? ReporterBands.Reliable
			: 10 * (Upheld + 2) < 3 * (Decided + 4) ? ReporterBands.OftenDismissed
			: ReporterBands.Mixed;
	}

	public static class ReporterScores
	{
		// A decision is upheld while its case still ends in a sanction, or while the reported player was sanctioned after the report and before the case was decided, and a report decided without a case counts by its own status.
		// A case closed as handled elsewhere is upheld by such a sanction too and otherwise no decision about the reporter at all, so it never scores worse than no action.
		// A sanction stands when it is no kick and no staff lifted it, a mute an escalation replaced stands, and one an appeal lifted does not.
		public static bool Standing(Sanction s) => s.Type != SanctionTypes.Kick && (s.LiftedAt == null || s.LiftReason == Moderation.EscalatedLiftReason);

		// shortcut: the queries live on ReporterRepository; these forward to one shared instance for the callers that do not take it by
		// constructor yet, delete a line when its last caller does
		private static readonly ReporterRepository s_reporters = new();

		public static Task<HashSet<long>> LiftedOnAppeal(AppDbContext db, IReadOnlyCollection<long> sanctionIDs, CancellationToken cancellationToken = default) => s_reporters.LiftedOnAppeal(db, sanctionIDs, cancellationToken);
		public static Task<Dictionary<long, ReporterScore>> For(AppDbContext db, IReadOnlyCollection<long> reporterIDs, CancellationToken cancellationToken = default) => s_reporters.For(db, reporterIDs, cancellationToken);
	}
}
