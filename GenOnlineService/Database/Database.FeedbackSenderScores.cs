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
	public static class FeedbackSenderBands
	{
		public const string New = "new";
		public const string Reliable = "reliable";
		public const string Mixed = "mixed";
		public const string OftenSpam = "often_spam";
	}

	// How often staff kept the reviewed feedback of one sender, built like ReporterScore
	public readonly record struct FeedbackSenderScore(int Kept, int Decided)
	{
		public const int MinimumDecided = 5;

		public double Score => (Kept + 2.0) / (Decided + 4);

		// 75 percent and 30 percent compared in whole numbers so the boundaries are exact
		public string Band => Decided < MinimumDecided ? FeedbackSenderBands.New
			: 4 * (Kept + 2) >= 3 * (Decided + 4) ? FeedbackSenderBands.Reliable
			: 10 * (Kept + 2) < 3 * (Decided + 4) ? FeedbackSenderBands.OftenSpam
			: FeedbackSenderBands.Mixed;
	}
}
