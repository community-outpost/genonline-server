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

namespace GenOnlineService.Portal.Client
{
	// The words for offences and their ladder steps
	public static class PortalOffences
	{
		public static string DurationWords(long seconds)
		{
			(long count, string unit) = seconds % 86400 == 0 ? (seconds / 86400, "day")
				: seconds % 3600 == 0 ? (seconds / 3600, "hour")
				: (seconds / 60, "minute");
			return $"{count} {unit}{(count == 1 ? "" : "s")}";
		}

		// As "mute 7 days", "ban permanently", "kick" or "warn"
		public static string StepText(PortalOffenceStep step) => step.Type switch
		{
			"kick" => "kick",
			"ban" when step.Permanent == true => "ban permanently",
			_ => step.Type + (step.DurationS is long seconds ? " " + DurationWords(seconds) : "")
		};

		public static string Ordinal(int n) => n + ((n % 100) is 11 or 12 or 13 ? "th" : (n % 10) switch { 1 => "st", 2 => "nd", 3 => "rd", _ => "th" });

		// As "3rd chat abuse in 180 days, suggested mute 7 days", counting the offence about to be given
		public static string SuggestionLine(string title, PortalOffenceSuggestion suggestion) =>
			$"{Ordinal(suggestion.Count + 1)} {title.ToLowerInvariant()} in {suggestion.LookbackDays} days, suggested {StepText(suggestion.Suggested)}";

		public static bool CanGive(PortalSessionInfo session, string type) =>
			session.Can(type switch { "kick" => PortalPermissions.Kick, "warn" => PortalPermissions.Warn, "mute" => PortalPermissions.Mute, _ => PortalPermissions.Ban });

		// The duration field of SanctionDecision holds seconds, and an empty value is a ban without an end
		public static string DurationField(PortalOffenceStep step) => step.Type is "kick" or "warn" || step.Permanent == true ? "" : step.DurationS?.ToString() ?? "";
	}
}
